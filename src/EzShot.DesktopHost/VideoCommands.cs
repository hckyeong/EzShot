using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.Settings;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly SemaphoreSlim _videoLifetimeGate = new(1, 1);
    private DesktopVideoWorkspace? _videoWorkspace;
    private readonly object _videoLibraryGate = new();
    private VideoLibraryStore? _videoLibrary;

    // 녹화와 편집창에 같은 사용자 보관소와 사용권 목록을 제공합니다.
    private VideoLibraryStore VideoLibrary
    {
        get { lock (_videoLibraryGate) return _videoLibrary ??= new(Path.Combine(WorkspaceRoot, "Video", "MediaLibrary")); }
    }

    // 영상 요청에 작업공간을 연결하고 창 닫기에서 임대와 렌더러를 반환합니다.
    private async Task<HostResponse> HandleVideoAsync(string method, JsonElement args, CancellationToken token)
    {
        DesktopVideoWorkspace? workspace;
        if (method == "video.close")
        {
            await _videoLifetimeGate.WaitAsync(token);
            try
            {
                workspace = _videoWorkspace;
                _videoWorkspace = null;
                if (workspace is not null) await workspace.CloseAsync();
            }
            finally { _videoLifetimeGate.Release(); }
            return new HostResponse(null);
        }
        await _videoLifetimeGate.WaitAsync(token);
        try { workspace = _videoWorkspace ??= new(Path.Combine(WorkspaceRoot, "Video"), VideoLibrary, CurrentSettings, Preferences,
            ChangeSettingsAsync, ChangePreferencesAsync); }
        finally { _videoLifetimeGate.Release(); }
        return await workspace.ExecuteAsync(method, args, token);
    }

    // 호스트 종료 시 영상 편집창이 보유한 원본과 프레임 메모리를 반환합니다.
    private void DisposeVideo()
    {
        _videoLifetimeGate.Wait();
        try
        {
            _videoWorkspace?.CloseAsync().GetAwaiter().GetResult();
            _videoWorkspace = null;
        }
        finally { _videoLifetimeGate.Release(); }
    }
}

internal sealed partial class DesktopVideoWorkspace
{
    private readonly string _root;
    private readonly VideoLibraryStore _library;
    private readonly VideoProjectStore _store;
    private readonly VideoTimelineMediaService _media;
    private readonly Func<Func<AppSettings, AppSettings>, CancellationToken, Task> _saveSettings;
    private readonly Func<Func<EditorPreferences, EditorPreferences>, CancellationToken, Task> _savePreferences;
    private EditorPreferences _preferences;
    private readonly VideoPreviewMemoryController _memory = VideoPreviewMemoryController.Shared;
    private readonly VideoPreviewFrameCache _cache = new();
    private readonly IDisposable _memoryWindow;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TimelineSelectionState _selection = new();
    private readonly Dictionary<long, TimelineSelectionSnapshot> _selectionHistory = [];
    private VideoTimelineEditor? _editor;
    private VideoTimelineSelection? _clipboard;
    private VideoTimelineProject? _source;
    private Guid? _sourceAsset;
    private bool _sourceMode, _interacting;
    private TimeSpan _sourceTime;
    private int _divisor, _fps;
    private long _revision;
    private bool _dirty;
    private volatile bool _closing;
    private VideoTimelineEditor Editor => _editor ?? throw new InvalidOperationException("영상 작업공간이 준비되지 않았습니다.");
    private VideoTimelineProject DisplayProject => _sourceMode && _source is not null ? _source : Editor.Project;

    // 기존 저장소와 미디어 연결을 별도 데스크톱 작업공간에서 구성합니다.
    internal DesktopVideoWorkspace(string root, VideoLibraryStore library, AppSettings settings, EditorPreferences preferences,
        Func<Func<AppSettings, AppSettings>, CancellationToken, Task> saveSettings,
        Func<Func<EditorPreferences, EditorPreferences>, CancellationToken, Task> savePreferences)
    {
        _root = root;
        _library = library;
        _preferences = preferences;
        _saveSettings = saveSettings;
        _savePreferences = savePreferences;
        _divisor = VideoPreviewQuality.Normalize(settings.VideoPreviewDivisor);
        _fps = VideoPreviewFrameRate.Normalize(settings.VideoPreviewFrameRateLimit);
        _memory.InitializePercent(settings.VideoPreviewRamPercent);
        _store = new VideoProjectStore(Path.Combine(root, "current-project.json"));
        _media = new VideoTimelineMediaService(Path.Combine(root, "Cache"), ShareXSceneRenderer.WriteVideoEffectPng,
            ShareXSceneRenderer.RenderVideoEffectPixels, _memory.Managed.ReserveAsync);
        _memoryWindow = _memory.RegisterWindow();
    }

    // 저장·선택은 직렬화하고 프레임·파형·내보내기는 각자의 취소 경계에서 실행합니다.
    internal async Task<HostResponse> ExecuteAsync(string method, JsonElement args, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        token = linked.Token;
        switch (method)
        {
            case "video.frame": return await FrameAsync(args, token);
            case "video.draftTiles": return await DraftTilesAsync(args, token);
            case "video.trimFrame": return await TrimFrameAsync(args, token);
            case "video.cache": return CacheSnapshot(args);
            case "video.thumbnail": return await ThumbnailAsync(Id(args, "assetId"), token);
            case "video.waveform": return await WaveformAsync(args, token);
            case "video.prepareAudio": return await PrepareAudioAsync(token);
            case "video.audio": return await ReadAudioAsync(args, token);
            case "video.export": return await ExportAsync(args, token);
            case "video.cancelExport": return CancelExport();
            case "video.exportStatus": return new HostResponse(new { percent = Volatile.Read(ref _exportProgress), exporting = _exportCancellation is not null });
        }
        await _gate.WaitAsync(token);
        try
        {
            await InitializeAsync(token);
            string? message = null;
            switch (method)
            {
                case "video.open":
                    if (args.TryGetProperty("paths", out var paths) && paths.GetArrayLength() > 0)
                        message = await ImportAsync(args, !Editor.Project.HasContent, token);
                    else if (Id(args, "assetId") is { } asset && asset != Guid.Empty && !Editor.Project.HasContent)
                    {
                        if (Flag(args, "insertIntoEmptyTimeline")) await InsertAsync([FindAsset(asset)], args, token);
                        else await SelectSourceAsync(asset, token);
                    }
                    break;
                case "video.state": break;
                case "video.import": message = await ImportAsync(args, Flag(args, "insert"), token); break;
                case "video.insert": await InsertAsync([FindAsset(Id(args, "assetId"))], args, token); break;
                case "video.source": await SelectSourceAsync(Id(args, "assetId"), token); break;
                case "video.program": _sourceMode = false; break;
                case "video.new": await NewProjectAsync(token); break;
                case "video.deleteAssets": message = await DeleteAssetsAsync(args, token); break;
                case "video.preferences": await ApplyPreferencesAsync(args, token); break;
                case "video.interaction": await SetInteractionAsync(Flag(args, "active"), args); break;
                case "video.placeDraft": return await PlacementDraftAsync(args, token);
                case "video.changeRecordingDirectory":
                    await _library.ChangeRecordingDirectoryAsync(String(args, "path"), token);
                    break;
                case "video.openStorage":
                    using (Process.Start(new ProcessStartInfo(_library.CurrentRecordingDirectory) { UseShellExecute = true })) { }
                    break;
                case "video.storage": return new HostResponse(new { path = _library.CurrentRecordingDirectory, bytes = _library.ManagedStorageBytes });
                case "video.command": await EditAsync(args, token); break;
                default: throw new ArgumentException($"알 수 없는 영상 명령입니다. {method}");
            }
            return new HostResponse(Snapshot(message));
        }
        finally { _gate.Release(); }
    }

    // 저장본을 복원하고 목록 제거 정책을 이전 편집에도 적용합니다.
    private async Task InitializeAsync(CancellationToken token)
    {
        if (_editor is not null) return;
        await _library.LoadAsync(token);
        var snapshot = await _store.LoadAsync(token) ?? VideoTimelineProject.Create();
        var cleaned = VideoTimelineEditor.WithoutAssets(snapshot, _library.RemovedTimelineSourceIds);
        if (!ReferenceEquals(snapshot, cleaned)) await _store.SaveAsync(cleaned, token);
        _editor = new VideoTimelineEditor(cleaned);
        _selectionHistory[_editor.CurrentHistoryId] = _selection.Capture();
    }

    // 원본 파일 전체 길이와 영상·오디오 정보를 기존 Rust 탐색기로 조회합니다.
    private static async Task<VideoAsset> ProbeAssetAsync(string path, CancellationToken token)
    {
        var info = await NativeVideoReader.ReadMetadataAsync(path, token);
        return new VideoAsset
        {
            VideoPath = Path.GetFullPath(path), Duration = TimeSpan.FromTicks(info.DurationTicks),
            Width = checked((int)info.Width), Height = checked((int)info.Height),
            FrameRateNumerator = checked((int)info.FrameRateNumerator),
            FrameRateDenominator = checked((int)info.FrameRateDenominator),
            Name = Path.GetFileNameWithoutExtension(path), Ownership = VideoAssetOwnership.External,
            AudioKind = info.HasAudio == 0 ? VideoAudioKind.None : VideoAudioKind.Embedded
        };
    }

    // 등록 결과를 목록 또는 단일 편집 트랜잭션에 반영합니다.
    private async Task<string> ImportAsync(JsonElement args, bool insert, CancellationToken token)
    {
        var paths = args.GetProperty("paths").EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
        var importer = new VideoImportCoordinator(_library, path => ProbeAssetAsync(path, token));
        var result = await importer.ImportAsync(paths, token);
        if (insert && result.Assets.Count > 0) await InsertAsync(result.Assets, args, token);
        else if (Flag(args, "showSource") && result.Assets.LastOrDefault() is { } last) await SelectSourceAsync(last.Id, token);
        return $"영상 {result.Assets.Count}개 {(insert ? "추가" : "목록 등록")}" +
            (result.Failures.Count == 0 ? "" : "\n" + string.Join("\n", result.Failures));
    }

    // 여러 원본의 삽입을 기존 Rust 빈 구간·트랙 규칙과 단일 이력 항목으로 확정합니다.
    private async Task InsertAsync(IReadOnlyList<VideoAsset> assets, JsonElement args, CancellationToken token)
    {
        var original = Editor.Project;
        using var candidate = new VideoTimelineEditor(original);
        Guid track = Id(args, "trackId");
        int? layer = args.TryGetProperty("layerIndex", out var layerIndex) ? layerIndex.GetInt32() : null;
        var time = original.HasContent ? Time(args, "at", original.Playhead) : TimeSpan.Zero;
        foreach (var asset in assets)
        {
            if (!VideoLibraryStore.IsAvailable(asset)) throw new FileNotFoundException("영상 원본을 찾을 수 없습니다.", asset.VideoPath);
            using var lease = _library.AcquireLease(asset.Id);
            var size = await DisplaySizeAsync(asset, token);
            if (!candidate.Project.HasContent && !Editor.CanUndo && !Editor.CanRedo)
                candidate.SetSettings(new(size.Width, size.Height, asset.FrameRateNumerator, asset.FrameRateDenominator));
            if (track != Guid.Empty)
                candidate.InsertIntoTrack(asset.Id, asset.Duration, time, track, size.Width, size.Height);
            else if (layer is { } index)
                candidate.InsertAtLayer(asset.Id, asset.Duration, time, size.Width, size.Height, index, name: asset.Name);
            else
                candidate.Insert(asset.Id, asset.Duration, time, size.Width, size.Height,
                    original.HasContent ? NullableNumber(args, "x") : 0, original.HasContent ? NullableNumber(args, "y") : 0, name: asset.Name);
            var clip = candidate.Project.Clips[^1];
            if (track != Guid.Empty || layer is not null) { track = clip.TrackId; time = candidate.GetClipEnd(clip.Id); }
            VideoTimelineMediaService.ValidateCanvasSize(candidate.Project.CanvasBounds.Width, candidate.Project.CanvasBounds.Height);
        }
        RecordSelection();
        var changed = Editor.CommitImport(original, candidate.Project);
        _sourceMode = false;
        _selection.Replace([Editor.Project.Clips[^1].Id], []);
        await CommitAsync(changed, token);
    }

    // 원본 회전과 픽셀 표시 비율을 기존 미디어 정보에서 계산합니다.
    private static async Task<(int Width, int Height)> DisplaySizeAsync(VideoAsset asset, CancellationToken token)
    {
        var info = await NativeVideoReader.ProbeAsync(asset.VideoPath, token);
        var aspect = info.PixelAspectNumerator == 0 || info.PixelAspectDenominator == 0
            ? 1d : (double)info.PixelAspectNumerator / info.PixelAspectDenominator;
        var width = Math.Max(1, checked((int)Math.Round(info.Width * aspect)));
        var height = checked((int)info.Height);
        return info.Rotation is 90 or 270 ? (height, width) : (width, height);
    }

    // 원본 표시용 프로젝트를 별도 준비하여 편집 이력과 재생 위치를 보존합니다.
    private async Task SelectSourceAsync(Guid id, CancellationToken token)
    {
        var asset = FindAsset(id);
        using var lease = _library.AcquireLease(id);
        _source = await CreateSourceProjectAsync(asset, token);
        _sourceAsset = id;
        _sourceTime = TimeSpan.Zero;
        _sourceMode = true;
    }

    // 원본 탭과 트림 화면에 같은 배속 없는 단일 영상 프로젝트를 준비합니다.
    private static async Task<VideoTimelineProject> CreateSourceProjectAsync(VideoAsset asset, CancellationToken token)
    {
        var size = await DisplaySizeAsync(asset, token);
        using var viewer = new VideoTimelineEditor(VideoTimelineProject.Create(new(size.Width, size.Height,
            asset.FrameRateNumerator, asset.FrameRateDenominator)));
        viewer.Insert(asset.Id, asset.Duration, TimeSpan.Zero, size.Width, size.Height, 0, 0, name: asset.Name);
        return viewer.Project;
    }

    // 현재 프로젝트를 보관하고 빈 편집기의 새 이력을 시작합니다.
    private async Task NewProjectAsync(CancellationToken token)
    {
        if (Editor.Project.HasContent)
            await new VideoProjectStore(Path.Combine(_root, "Projects", Editor.Project.ProjectId.ToString("D") + ".json")).SaveAsync(Editor.Project, token);
        var previous = Editor;
        _editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        previous.Dispose();
        _selection.Clear();
        _selectionHistory.Clear();
        _sourceMode = false;
        _source = null;
        await CommitAsync(true, token);
    }

    // 확인된 관리 원본과 외부 목록의 소유권 규칙을 기존 파일 계약으로 처리합니다.
    private async Task<string> DeleteAssetsAsync(JsonElement args, CancellationToken token)
    {
        if (_exportCancellation is not null) throw new InvalidOperationException("내보내기를 마친 뒤 원본을 삭제해 주세요.");
        var assets = args.GetProperty("ids").EnumerateArray().Select(item => FindAsset(item.GetGuid())).ToArray();
        if (assets.Any(asset => asset.Ownership == VideoAssetOwnership.Managed && VideoLibraryStore.IsAvailable(asset)) && !Flag(args, "confirmed"))
            throw new InvalidOperationException("캡처 원본 삭제를 확인해 주세요.");
        await ReleaseMediaAsync();
        var removed = 0;
        foreach (var asset in assets)
        {
            var changed = !VideoLibraryStore.IsAvailable(asset)
                ? await _library.RemoveMissingFromLibraryAsync(asset.Id, token)
                : asset.Ownership == VideoAssetOwnership.Managed
                    ? await _library.DeleteCapturedSourceAsync(asset.Id, token)
                    : await _library.RemoveExternalFromLibraryAsync(asset.Id, token);
            if (changed) { removed++; _cache.InvalidateSource(asset.Id); }
        }
        var ids = _library.RemovedTimelineSourceIds;
        if (_sourceAsset is { } active && ids.Contains(active)) { _source = null; _sourceMode = false; _sourceAsset = null; }
        var edited = Editor.ForgetAssets(ids);
        _selectionHistory.Clear();
        await CommitAsync(edited, token);
        var archive = Path.Combine(_root, "Projects");
        if (Directory.Exists(archive))
            foreach (var file in Directory.EnumerateFiles(archive, "*.json"))
            {
                var store = new VideoProjectStore(file);
                if (await store.LoadAsync(token) is not { } before) continue;
                var after = VideoTimelineEditor.WithoutAssets(before, ids);
                if (!ReferenceEquals(before, after)) await store.SaveAsync(after, token);
            }
        return $"영상 {removed}개 정리";
    }

    // 모델 변경과 선택 이력을 기록하고 같은 프로젝트의 자동 저장을 수행합니다.
    private async Task CommitAsync(bool changed, CancellationToken token)
    {
        if (!changed && !_dirty) return;
        if (changed) _revision++;
        _dirty = true;
        _selection.Prune(Editor.Project.Clips.Select(c => c.Id), Editor.Project.Effects.Select(e => e.Id));
        RecordSelection();
        await _store.SaveAsync(Editor.Project, token);
        _dirty = false;
    }

    // 선택 상태를 편집기의 현재 실행 취소 기준점에 연결합니다.
    private void RecordSelection()
    {
        _selectionHistory[Editor.CurrentHistoryId] = _selection.Capture();
        var retained = Editor.RetainedHistoryIds;
        foreach (var id in _selectionHistory.Keys.Where(id => !retained.Contains(id) && id != Editor.CurrentHistoryId).ToArray())
            _selectionHistory.Remove(id);
    }

    // 행과 시간, 활성 요소는 기존 Rust 연결 모델에서 계산한 값으로 반환합니다.
    private object Snapshot(string? message)
    {
        var project = Editor.Project;
        var display = DisplayProject;
        var position = _sourceMode ? _sourceTime : project.Playhead;
        var displaying = _sourceMode && _source is not null;
        return new
        {
            revision = _revision, message, canUndo = Editor.CanUndo, canRedo = Editor.CanRedo,
            sourceMode = displaying, sourceAsset = _sourceAsset, position = position.TotalSeconds,
            duration = Editor.Duration.TotalSeconds, displayDuration = VideoTimelineLayout.GetDuration(display).TotalSeconds,
            projectId = project.ProjectId, canvas = display.CanvasBounds, settings = project.Settings,
            backgroundColor = project.BackgroundColor, pixelsPerSecond = project.PixelsPerSecond, view = project.CompositionView,
            divisor = _divisor, fps = _fps, ramPercent = _memory.State.Percent,
            _preferences.Snap, _preferences.PreserveAspect, _preferences.TimelineHeight, effectStyle = _preferences.VideoStyle,
            selection = _selection.Capture(), activeClips = VideoTimelineLayout.GetActiveClips(project, project.Playhead).Select(c => c.Id),
            activeEffects = VideoTimelineLayout.GetActiveEffects(project, project.Playhead).Select(e => e.Id),
            assets = _library.Assets.Where(asset => !asset.RemovedFromLibrary).OrderByDescending(asset => asset.CreatedAt).Select(asset => new
            {
                asset.Id, asset.Name, duration = asset.Duration.TotalSeconds, asset.Width, asset.Height, asset.CreatedAt,
                asset.FrameRateNumerator, asset.FrameRateDenominator, managed = asset.Ownership == VideoAssetOwnership.Managed,
                hasAudio = asset.AudioKind != VideoAudioKind.None, available = VideoLibraryStore.IsAvailable(asset)
            }).ToArray(),
            clips = project.Clips.Select(clip => new
            {
                clip.Id, clip.AssetId, clip.TrackId, clip.PlacementId, clip.PlaybackSpeed,
                start = VideoTimelineLayout.GetClipStart(project, clip).TotalSeconds,
                end = VideoTimelineLayout.GetClipEnd(project, clip).TotalSeconds,
                sourceIn = clip.SourceIn.TotalSeconds, sourceOut = clip.SourceOut.TotalSeconds,
                speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip)
            }).ToArray(),
            project.Tracks, project.Placements, project.EffectTracks, project.LayerOrder,
            effects = project.Effects.Select(effect => new
            {
                effect.Id, effect.TrackId, effect.Kind, effect.X, effect.Y, effect.Width, effect.Height, effect.Style,
                effect.IsVisible, effect.FlipX, effect.FlipY,
                start = effect.Start.TotalSeconds,
                end = effect.End.TotalSeconds
            }).ToArray()
        };
    }

    // 미리보기 품질·메모리와 편집 도구의 선호를 공통 JSON 설정에 저장합니다.
    private async Task ApplyPreferencesAsync(JsonElement args, CancellationToken token)
    {
        bool media = false;
        if (args.TryGetProperty("divisor", out var divisor)) { _divisor = VideoPreviewQuality.Normalize(divisor.GetInt32()); media = true; }
        if (args.TryGetProperty("fps", out var fps)) { _fps = VideoPreviewFrameRate.Normalize(fps.GetInt32()); media = true; }
        if (args.TryGetProperty("ramPercent", out var ram)) { await _memory.SetPercentAsync(ram.GetInt32(), token); media = true; }
        if (media) await _saveSettings(settings => settings with
        {
            VideoPreviewDivisor = _divisor, VideoPreviewFrameRateLimit = _fps, VideoPreviewRamPercent = _memory.State.Percent
        }, token);
        var updated = _preferences with
        {
            Snap = args.TryGetProperty("snap", out var snap) ? snap.GetBoolean() : _preferences.Snap,
            PreserveAspect = args.TryGetProperty("preserveAspect", out var aspect) ? aspect.GetBoolean() : _preferences.PreserveAspect,
            TimelineHeight = Math.Clamp(Number(args, "timelineHeight", _preferences.TimelineHeight), 168, 1600),
            VideoStyle = args.TryGetProperty("effectStyle", out var style) ? style.Deserialize<VideoEffectStyle>(HostProtocol.Json) ?? _preferences.VideoStyle : _preferences.VideoStyle
        };
        if (updated != _preferences)
        {
            await _savePreferences(previous => previous with
            {
                Snap = updated.Snap, PreserveAspect = updated.PreserveAspect, TimelineHeight = updated.TimelineHeight, VideoStyle = updated.VideoStyle
            }, token);
            _preferences = updated;
        }
    }

    // 현재 목록에서 명령에 전달된 원본 식별자를 검증합니다.
    private VideoAsset FindAsset(Guid id) => _library.Assets.FirstOrDefault(asset => asset.Id == id && !asset.RemovedFromLibrary)
        ?? throw new InvalidOperationException("선택한 원본을 찾을 수 없습니다.");

    // 요청의 식별자 필드를 읽습니다.
    private static Guid Id(JsonElement args, string name) => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetGuid() : Guid.Empty;
    // 요청의 불리언 필드를 읽습니다.
    private static bool Flag(JsonElement args, string name) => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    // 필수 텍스트의 존재를 검증합니다.
    private static string String(JsonElement args, string name) => args.GetProperty(name).GetString() ?? throw new ArgumentException("필수 문자열이 비어 있습니다.");
    // 선택적인 수치 입력을 읽습니다.
    private static double? NullableNumber(JsonElement args, string name) => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
    // 수치 입력의 기본값을 적용합니다.
    private static double Number(JsonElement args, string name, double fallback = 0) => NullableNumber(args, name) ?? fallback;
    // HTML이 전달한 초 표시를 기존 모델의 틱으로 변환합니다.
    private static TimeSpan Time(JsonElement args, string name, TimeSpan fallback = default) => NullableNumber(args, name) is { } seconds ? TimeSpan.FromSeconds(seconds) : fallback;
}
