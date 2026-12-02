using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.Infrastructure.Recording;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

internal static class Program
{
    internal static readonly List<object> Results = [];
    internal static string Report = "", Workspace = "", Samples = "", Stage = "초기화";
    internal static bool Failed;
    internal static bool LifetimeOnly;
    internal static bool CropOnly;
    internal static bool EmptyWorkspaceOnly;
    internal static bool ExportEnhancementsOnly;
    internal static bool RecordingOwnerOnly;
    internal static bool CanvasResolutionOnly;
    internal static bool TimelineFitOnly;
    internal static bool CpuPreviewOnly;
    internal static bool AssetInsertOnly;
    internal static bool SettingsImportOnly;
    internal static bool SettingsRestoreOnly;
    internal static bool LibrarySelectionOnly;
    internal static bool TimelineSnappingOnly;
    internal static bool CpuPreviewEndOnly;
    internal static bool CpuPreviewBenchmarkOnly;
    internal static bool SeekPreviewOnly;
    internal static bool SeekPreviewBenchmarkOnly;
    internal static bool SeekPreviewSteadyBenchmarkOnly;

    // 별도 작업 폴더에서 실제 제품의 숨김 WinUI 검사를 시작합니다.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length is < 3 or > 4) return 2;
        LifetimeOnly = args.Contains("--lifetime-only");
        CropOnly = args.Contains("--crop-only");
        EmptyWorkspaceOnly = args.Contains("--empty-workspace-only");
        ExportEnhancementsOnly = args.Contains("--export-enhancements-only");
        RecordingOwnerOnly = args.Contains("--recording-owner-only");
        CanvasResolutionOnly = args.Contains("--canvas-resolution-only");
        TimelineFitOnly = args.Contains("--timeline-fit-only");
        CpuPreviewOnly = args.Contains("--cpu-preview-only");
        AssetInsertOnly = args.Contains("--asset-insert-only");
        SettingsImportOnly = args.Contains("--settings-import-only");
        SettingsRestoreOnly = args.Contains("--settings-restore-only");
        LibrarySelectionOnly = args.Contains("--library-selection-only");
        TimelineSnappingOnly = args.Contains("--timeline-snapping-only");
        CpuPreviewEndOnly = args.Contains("--cpu-preview-end-only");
        CpuPreviewBenchmarkOnly = args.Contains("--cpu-preview-benchmark-only");
        SeekPreviewOnly = args.Contains("--seek-preview-only");
        SeekPreviewBenchmarkOnly = args.Contains("--seek-preview-benchmark-only");
        SeekPreviewSteadyBenchmarkOnly = args.Contains("--seek-preview-steady-benchmark-only");
        Report = Path.GetFullPath(args[0]); Workspace = Path.GetFullPath(args[1]); Samples = Path.GetFullPath(args[2]);
        try
        {
            Save(false);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(parameters =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new VideoSmokeApplication();
            });
        }
        catch (Exception error) { Failure(error); }
        return Failed ? 1 : Environment.ExitCode;
    }

    // 검사 진행과 한계를 임시 파일을 거쳐 원자적으로 기록합니다.
    internal static void Save(bool completed)
    {
        var json = JsonSerializer.Serialize(new { completed, passed = completed && !Failed,
            limitations = new[] { "전경 표시·물리 마우스 드래그·키보드 입력 미검수", "재생은 무음이며 실제 청감 미검수", "GPU 메모리·개별 프레임 PTS 미측정" }, results = Results }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Report + ".tmp", json);
        File.Move(Report + ".tmp", Report, true);
    }

    // 실패한 단계와 예외를 보존하고 비정상 종료 상태로 표시합니다.
    internal static void Failure(Exception error)
    {
        Failed = true; Environment.ExitCode = 1;
        Results.Add(new { stage = Stage, pass = false, error = (error.InnerException ?? error).ToString() });
        Save(false);
    }
}

internal sealed partial class VideoSmokeApplication : EzShot.App.App
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static int _opened, _seeks, _ended;
    private static readonly List<string> MediaErrors = [];
    private static readonly List<WeakReference<Window>> WindowReferences = [];

    // 제품 자원을 그대로 사용하며 미처리 예외를 검사 실패로 기록합니다.
    public VideoSmokeApplication() => UnhandledException += (_, args) => Program.Failure(args.Exception);

    // 별도 보관소에서 목록 삭제·첫 캡처·편집 흐름·반복 창 수명을 검사합니다.
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var lifetime = new Window();
        lifetime.AppWindow.Hide();
        PreventTestWindowActivation(lifetime);
        try
        {
            if (Program.LibrarySelectionOnly)
            {
                var assets = await SeedAsync();
                await VideoLibraryDeleteAsync(assets);
                await LibrarySelectionChecksAsync(assets);
                return;
            }
            if (Program.SettingsRestoreOnly)
            {
                await RestoreSettingsInNewProcessAsync();
                return;
            }
            if (Program.SettingsImportOnly)
            {
                await SettingsImportChecksAsync();
                return;
            }
            if (Program.CropOnly)
            {
                await CropOnlyAsync(await SeedAsync());
                return;
            }
            if (Program.SeekPreviewOnly)
            {
                await SeekPreviewChecksAsync(await SeedAsync());
                return;
            }
            if (Program.SeekPreviewBenchmarkOnly || Program.SeekPreviewSteadyBenchmarkOnly)
            {
                await SeekPreviewBenchmarkAsync();
                return;
            }
            if (Program.TimelineSnappingOnly)
            {
                await TimelineSnappingOnlyAsync(await SeedAsync());
                return;
            }
            if (Program.AssetInsertOnly)
            {
                await AssetInsertOnlyAsync(await SeedAsync());
                return;
            }
            if (Program.CpuPreviewBenchmarkOnly)
            {
                await CpuPreviewBenchmarkAsync();
                return;
            }
            if (Program.CpuPreviewEndOnly)
            {
                await CpuPreviewEndAsync(await SeedAsync());
                return;
            }
            if (Program.CpuPreviewOnly)
            {
                await CpuPreviewAsync(await SeedAsync());
                return;
            }
            if (Program.TimelineFitOnly)
            {
                await TimelineFitAsync(await SeedAsync());
                return;
            }
            if (Program.CanvasResolutionOnly)
            {
                await CanvasResolutionAsync(await SeedAsync());
                return;
            }
            if (Program.RecordingOwnerOnly)
            {
                await RecordingOwnerLifetimeAsync();
                return;
            }
            if (Program.ExportEnhancementsOnly)
            {
                await ExportEnhancementsAsync(await SeedAsync());
                return;
            }
            if (Program.EmptyWorkspaceOnly)
            {
                await EmptyWorkspaceAsync();
                return;
            }
            if (!Program.LifetimeOnly)
            {
                var assets = await SeedAsync();
                await VideoLibraryDeleteAsync(assets);
                await FirstCaptureAsync(assets);
                await MultitrackAsync(assets);
                await BusyWorkspaceAsync(assets);
            }
            for (var index = 0; index < 20; index++)
            {
                await LifetimeAsync(index);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                await DispatcherTurnAsync();
                Record("닫기 후 자원", new { iteration = index + 1, resource = ProcessResources() });
            }
            // 종료 완료와 별개로 10초의 유휴 구간 뒤 지연 회수량을 측정합니다.
            await Task.Delay(TimeSpan.FromSeconds(10));
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            await DispatcherTurnAsync();
            Record("마지막 닫기 10초 후 자원", new { resource = ProcessResources() });
            Check(WindowReferences.All(reference => !reference.TryGetTarget(out _)), "닫힌 편집창이 마지막 닫기 10초 후에도 회수되지 않았습니다.");
            Record("이벤트 합계", new { opened = _opened, seekCompleted = _seeks, ended = _ended, errors = MediaErrors.ToArray() });
            Check(MediaErrors.Count == 0, "미디어 오류 이벤트가 발생했습니다.");
            if (!Program.LifetimeOnly) await WindowsSessionAsync();
        }
        catch (Exception error) { Program.Failure(error); }
        finally { Program.Save(true); lifetime.Close(); Exit(); }
    }

    // 기존 합성 표본을 시험 전용 라이브러리로 복사 등록합니다.
    private static async Task<VideoAsset[]> SeedAsync()
    {
        Program.Stage = "검사 보관소 생성";
        var library = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
        await library.LoadAsync();
        var sources = new[]
        {
            new VideoAsset { Name = "지연 별도 오디오", VideoPath = Path.Combine(Program.Samples,"capture.mkv"), Duration = TimeSpan.FromSeconds(5), Width = 640, Height = 360, FrameRateNumerator = 30, AudioKind = VideoAudioKind.Sidecar, AudioPath = Path.Combine(Program.Samples,"capture.system.wav"), AudioOffset = TimeSpan.FromSeconds(.75) },
            new VideoAsset { Name = "내장 오디오", VideoPath = Path.Combine(Program.Samples,"embedded.mp4"), Duration = TimeSpan.FromSeconds(5), Width = 854, Height = 480, FrameRateNumerator = 24, AudioKind = VideoAudioKind.Embedded },
            new VideoAsset { Name = "무음", VideoPath = Path.Combine(Program.Samples,"silent.mp4"), Duration = TimeSpan.FromSeconds(5), Width = 320, Height = 240, FrameRateNumerator = 60, AudioKind = VideoAudioKind.None }
        };
        var assets = new List<VideoAsset>();
        foreach (var asset in sources) assets.Add(await library.ImportRecordingAsync(asset));
        Record("세 원본 등록", new { assets = assets.Select(a => a.Id).ToArray() });
        return assets.ToArray();
    }

    // 활성화 없이 편집창을 구성하고 실제 플레이어 이벤트를 수집합니다.
    private static async Task<VideoEditorWindow> OpenAsync()
    {
        var window = new VideoEditorWindow(Program.Workspace);
        WindowReferences.Add(new WeakReference<Window>(window));
        window.AppWindow.Hide();
        PreventTestWindowActivation(window);
        var player = Get<MediaPlayer>(window, "_player");
        player.IsMuted = true;
        // 네이티브 이벤트를 계수하고 빈 오류 메시지도 단계·오류 코드로 식별하며 UI 상태는 변경하지 않습니다.
        player.MediaOpened += (_, _) => Interlocked.Increment(ref _opened);
        player.PlaybackSession.SeekCompleted += (_, _) => Interlocked.Increment(ref _seeks);
        player.MediaEnded += (_, _) => Interlocked.Increment(ref _ended);
        player.MediaFailed += (_, error) =>
        {
            lock (MediaErrors) MediaErrors.Add($"{Program.Stage} · {error.Error} · 0x{error.ExtendedErrorCode?.HResult:X8} · {error.ErrorMessage}");
        };
        await window.InitializeAsync().WaitAsync(Timeout);
        var root = (FrameworkElement)window.Content;
        // 빈 보관소는 파일 읽기가 즉시 끝나므로 XAML 루트가 연결된 뒤 측정합니다.
        await UntilAsync(() => root.XamlRoot is not null, window);
        root.Measure(new Windows.Foundation.Size(1200, 800));
        root.Arrange(new Windows.Foundation.Rect(0, 0, 1200, 800));
        root.UpdateLayout();
        Check(Get<bool>(window, "_ready"), "작업 보관소 로드에 실패했습니다: " + Get<TextBlock>(window, "StatusText").Text);
        Check(!window.AppWindow.IsVisible, "검사 창이 표시됐습니다.");
        Check(!player.IsVideoFrameServerEnabled, "실제 MediaPlayerElement 표시 경로가 아닙니다.");
        CheckFocus();
        return window;
    }

    // 삽입·분할·순서·트림·삭제·이력과 원본 미리보기의 연결을 검증합니다.
    private static async Task EditingAsync(VideoAsset[] assets)
    {
        Program.Stage = "편집창 초기 로드";
        var window = await OpenAsync();
        try
        {
            Check(Get<ListView>(window, "VideoList").Items.Count == 3, "영상 목록 개수가 다릅니다.");
            var sourceOpened = _opened;
            await InvokeTask(window, "ShowSourceAsync", assets[0].Id);
            await UntilAsync(() => _opened > sourceOpened && Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).Project.Clips.Count == 0, "원본 미리보기가 편집본을 변경했습니다.");
            Record("원본 미리보기", new { duration = Player(window).PlaybackSession.NaturalDuration.TotalSeconds });
            foreach (var asset in assets) await RequestAsync(window, "insert", asset.Id, Editor(window).Duration, Editor(window).Project.Clips.Count + 1);
            Check(Editor(window).Project.Clips.Select(c => c.AssetId).SequenceEqual(assets.Select(a => a.Id)), "삽입 순서가 다릅니다.");
            await RequestAsync(window, "insert", assets[0].Id, Editor(window).Duration, 4);
            var earlierClone = Editor(window).Project.Clips[^1].Id;
            Check(Get<Guid?>(window, "_selectedClip") == earlierClone, "동일 원본의 새 삽입 클립이 선택되지 않았습니다.");
            await RequestAsync(window, "insert", assets[0].Id, Editor(window).Duration, 5);
            var newestClone = Editor(window).Project.Clips[^1].Id;
            Check(Get<Guid?>(window, "_selectedClip") == newestClone, "반복 삽입 후 최신 클립이 선택되지 않았습니다.");
            await ButtonEditAsync(window, "DeleteClip_Click", 4);
            Check(Editor(window).Project.Clips.Any(c => c.Id == earlierClone) && Editor(window).Project.Clips.All(c => c.Id != newestClone), "직후 삭제가 최신 삽입 클립 대신 이전 클립을 삭제했습니다.");
            await ButtonEditAsync(window, "Undo_Click", 5);
            await ButtonEditAsync(window, "Undo_Click", 4);
            await ButtonEditAsync(window, "Undo_Click", 3);
            await RequestAsync(window, "insert", assets[0].Id, TimeSpan.FromSeconds(2), 5);
            Check(Editor(window).Project.Clips.Count(c => c.AssetId == assets[0].Id) == 3, "중간 삽입이 기존 클립을 분할하지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", 3);
            await RequestAsync(window, "split", Guid.Empty, TimeSpan.FromSeconds(2), 4);
            var clips = Editor(window).Project.Clips;
            Check(clips[0].SourceOut == TimeSpan.FromSeconds(2) && clips[1].SourceIn == TimeSpan.FromSeconds(2), "분할 원본 경계가 다릅니다.");
            await RequestAsync(window, "trim-start", clips[0].Id, TimeSpan.FromSeconds(.5), 4);
            await RequestAsync(window, "trim-end", clips[0].Id, TimeSpan.FromSeconds(1.5), 4);
            await RequestAsync(window, "move", Editor(window).Project.Clips[^1].Id, TimeSpan.Zero, 4);
            var timeline = Get<VideoTimelineControl>(window, "Timeline");
            Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("select", Editor(window).Project.Clips[0].Id, TimeSpan.Zero));
            Check(Get<Guid?>(window, "_selectedClip") == Editor(window).Project.Clips[0].Id, "선택 클립이 일치하지 않습니다.");
            await ButtonEditAsync(window, "DeleteClip_Click", 3);
            await ButtonEditAsync(window, "Undo_Click", 4);
            await ButtonEditAsync(window, "Redo_Click", 3);
            await ButtonEditAsync(window, "Undo_Click", 4);
            Check(Get<VideoTimelineProject>(timeline, "_project").Clips.SequenceEqual(Editor(window).Project.Clips), "타임라인 표시와 편집본이 다릅니다.");
            // 전체 배속 UI 없이 기존 프로젝트에 저장된 배속의 재생 호환성을 확인합니다.
            await InvokeTask(window, "CommitChangeAsync", Editor(window).SetSettings(Editor(window).Project.Settings with { PlaybackSpeed = 1.37 }));
            await UntilAsync(() => Get<bool>(window, "_previewReady") && Math.Abs(Player(window).PlaybackSession.PlaybackRate - 1.37) < .00001, window);
            foreach (var seconds in new[] { .25, 2.1, 4.1 }) await SeekAsync(window, TimeSpan.FromSeconds(seconds));
            var ended = _ended;
            await SeekAsync(window, Editor(window).Duration - TimeSpan.FromSeconds(.35));
            Invoke(window, "Play_Click", window, new RoutedEventArgs());
            await UntilAsync(() => _ended > ended, window);
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Clips.SequenceEqual(Editor(window).Project.Clips), "자동 저장된 클립이 다릅니다.");
            Check(assets.All(a => File.Exists(a.VideoPath)), "편집 도중 원본이 삭제됐습니다.");
            await TrimPreviewAsync(window, assets);
            await GapEditingAsync(window);
            await ProtectUnusedOriginalAsync(window, assets[1]);
            await SaveFailureAsync(window);
            await CaptureLayoutAsync(window);
            Record("편집 흐름 완료", new { clips = saved!.Clips.Count, speed = saved.Settings.PlaybackSpeed, opened = _opened, seeks = _seeks });
        }
        finally { await CloseAsync(window); }
    }

    // 실제 편집·저장·미리보기·출력 경로에서 떨어진 클립 사이의 빈 구간을 확인합니다.
    private static async Task GapEditingAsync(VideoEditorWindow window)
    {
        Program.Stage = "빈 구간 배치";
        var editor = Editor(window);
        var moving = editor.Project.Clips[^1];
        var previousStarts = editor.Project.Clips.ToDictionary(clip => clip.Id, clip => editor.GetClipStart(clip.Id));
        await RequestAsync(window, "move", moving.Id, editor.Duration + TimeSpan.FromSeconds(2), 4);
        moving = editor.Project.Clips.Single(clip => clip.Id == moving.Id);
        Check(moving.GapBefore > TimeSpan.Zero, "끝을 넘겨 배치한 클립 앞에 빈 구간이 없습니다.");
        Check(editor.Project.Clips.Where(clip => clip.Id != moving.Id).All(clip => editor.GetClipStart(clip.Id) == previousStarts[clip.Id]),
            "빈 공간으로 이동하면서 다른 클립의 위치가 변경됐습니다.");
        var speed = editor.Project.Settings.PlaybackSpeed;
        var start = editor.GetClipStart(moving.Id).TotalSeconds;
        var middle = TimeSpan.FromSeconds(start - moving.GapBefore.TotalSeconds / speed / 2);
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var hit = ((VideoTimelineClip? Clip, double Start))Invoke(timeline, "HitClip", middle.TotalSeconds)!;
        Check(hit.Clip is null, "빈 구간에서 클립이 선택됐습니다.");
        var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
        Check(saved is not null && saved.Clips.SequenceEqual(editor.Project.Clips), "빈 구간이 저장되지 않았습니다.");
        CheckGapSnapping(timeline, editor, moving);

        Program.Stage = "빈 구간 실제 미리보기";
        var composition = Get<MediaComposition>(window, "_composition");
        var expectedRawSeconds = editor.Project.Clips.Sum(clip => clip.GapBefore.TotalSeconds + (clip.SourceOut - clip.SourceIn).TotalSeconds);
        Check(Math.Abs(composition.Duration.TotalSeconds - expectedRawSeconds) < .002, "미리보기 합성 길이에서 빈 구간이 빠졌습니다.");
        using (var thumbnail = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(middle.TotalSeconds * speed), 64, 36,
            VideoFramePrecision.NearestFrame).AsTask().WaitAsync(Timeout))
        {
            var decoder = await BitmapDecoder.CreateAsync(thumbnail);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var bytes = data.DetachPixelData();
            Check(bytes.Length > 0 && Enumerable.Range(0, bytes.Length / 4).All(index =>
                bytes[index * 4] < 5 && bytes[index * 4 + 1] < 5 && bytes[index * 4 + 2] < 5), "빈 구간 미리보기가 검은색이 아닙니다.");
        }
        await SeekAsync(window, middle);
        Record("빈 구간 저장·검은 미리보기", new { middle = middle.TotalSeconds, gapSeconds = moving.GapBefore.TotalSeconds / speed });

        foreach (var format in new[] { VideoTimelineExportFormat.Mp4, VideoTimelineExportFormat.Gif })
        {
            Program.Stage = "빈 구간 실제 출력 " + format;
            var output = Path.Combine(Path.GetDirectoryName(Program.Report)!, format == VideoTimelineExportFormat.Mp4 ? "gap-output.mp4" : "gap-output.gif");
            await ((Task)Invoke(window, "ExportSnapshotAsync", output,
                new VideoTimelineExportOptions { Format = format, Scale = .5, FrameRate = 15 })!).WaitAsync(TimeSpan.FromMinutes(2));
            Check(File.Exists(output) && Get<TextBlock>(window, "StatusText").Text.StartsWith("내보내기 완료:", StringComparison.Ordinal),
                "빈 구간 출력 실패: " + Get<TextBlock>(window, "StatusText").Text);
            var black = await DecodeSampleAsync(output, middle.TotalSeconds, false);
            var content = await DecodeSampleAsync(output, start + .3, false);
            Check(black.Length == 3 && black.All(value => value < 5), "출력 파일의 빈 구간이 검은색이 아닙니다.");
            Check(content.Length == 3 && content.Any(value => value > 30), "빈 구간 뒤 영상이 복원되지 않았습니다.");
            if (format == VideoTimelineExportFormat.Mp4)
            {
                var audio = await DecodeSampleAsync(output, middle.TotalSeconds, true);
                Check(audio.Length > 0 && audio.Length % 4 == 0 && Enumerable.Range(0, audio.Length / 4)
                    .All(index => Math.Abs(BitConverter.ToSingle(audio, index * 4)) < .001), "빈 구간 출력 오디오가 무음이 아닙니다.");
                var metadata = await new FfmpegMediaMetadataProbe(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe"))
                    .ReadAsync(output, CancellationToken.None);
                Check(Math.Abs(metadata.Duration.TotalSeconds - editor.Duration.TotalSeconds) < .1, "출력 영상 길이에 빈 구간이 반영되지 않았습니다.");
            }
            Record("빈 구간 출력 픽셀·길이·무음", new { format = format.ToString(), output, bytes = new FileInfo(output).Length });
        }
        timeline.SetZoom(Math.Max(.05, (timeline.VisibleWidth - 120) / editor.Duration.TotalSeconds), 0);
    }

    // 포인터 좌표 상태를 입력해 양끝 스냅과 기존 끝을 넘는 배치를 실제 컨트롤에서 확인합니다.
    private static void CheckGapSnapping(VideoTimelineControl timeline, VideoTimelineEditor editor, VideoTimelineClip moving)
    {
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        var duration = (moving.SourceOut - moving.SourceIn).TotalSeconds / editor.Project.Settings.PlaybackSpeed;
        var boundary = editor.GetClipStart(moving.Id).TotalSeconds;
        // 검사 좌표만 바꾸고 실제 드래그 위치 판정기를 호출합니다.
        double Target(double seconds)
        {
            timeline.GetType().GetField("_pointerPoint", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline,
                new Windows.Foundation.Point(seconds * timeline.PixelsPerSecond - scroll.HorizontalOffset, 60));
            Invoke(timeline, "UpdateDragTarget");
            return Get<double>(timeline, "_target");
        }
        var originalSnap = timeline.SnapEnabled;
        try
        {
            timeline.GetType().GetField("_assetDrag", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline, moving.AssetId);
            timeline.GetType().GetField("_assetDuration", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline, moving.SourceOut - moving.SourceIn);
            timeline.GetType().GetField("_dragging", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline, true);
            timeline.SnapEnabled = true;
            var offset = 2 / timeline.PixelsPerSecond;
            Check(Math.Abs(Target(boundary + offset) - boundary) < .00001, "클립 시작 경계 스냅이 적용되지 않았습니다.");
            Check(Math.Abs(Target(boundary - duration + offset) - (boundary - duration)) < .00001, "클립 끝 경계 스냅이 적용되지 않았습니다.");
            timeline.SnapEnabled = false;
            var beyond = editor.Duration.TotalSeconds + 5;
            Check(Math.Abs(Target(beyond) - beyond) < .00001, "기존 타임라인 끝에서 드래그 위치가 잘렸습니다.");
            Check(Get<Canvas>(timeline, "_canvas").Width >= (beyond + duration) * timeline.PixelsPerSecond,
                "끝을 넘긴 드래그 구간까지 스크롤 영역이 확장되지 않았습니다.");
            Record("양끝 스냅·끝 이후 자유 배치", new { boundary, duration, beyond });
        }
        finally { timeline.SnapEnabled = originalSnap; timeline.CancelInteraction(); }
    }

    // 숨김 FFmpeg 자식 프로세스로 제한된 영상 픽셀 또는 오디오 표본만 디코딩합니다.
    private static async Task<byte[]> DecodeSampleAsync(string path, double seconds, bool audio)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss",
            seconds.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture), "-i", path }) start.ArgumentList.Add(value);
        foreach (var value in audio ? new[] { "-t", "0.1", "-vn", "-ac", "1", "-ar", "48000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1" }
            : new[] { "-frames:v", "1", "-vf", "scale=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1" }) start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("표본 디코더를 시작하지 못했습니다.");
        try
        {
            using var stream = new MemoryStream();
            var output = process.StandardOutput.BaseStream.CopyToAsync(stream);
            var error = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(process.WaitForExitAsync(), output, error).WaitAsync(Timeout);
            Check(process.ExitCode == 0, "표본 디코딩 실패: " + await error);
            return stream.ToArray();
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    // 시작·끝 경계 요청과 취소가 편집 상태를 보존하고 확정만 한 번 저장하는지 확인합니다.
    private static async Task TrimPreviewAsync(VideoEditorWindow window, VideoAsset[] assets)
    {
        Program.Stage = "트림 경계 미리보기";
        TrimBoundaryPositions();
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var project = Editor(window).Project;
        var clip = project.Clips.First(item => item.SourceOut - item.SourceIn > TimeSpan.FromSeconds(1));
        var revision = Get<long>(window, "_revision");
        var sourceAsset = Get<Guid?>(window, "_sourceAsset");
        var selected = Get<Guid?>(window, "_selectedClip");
        var playerSource = Player(window).Source;
        var position = Player(window).PlaybackSession.Position;
        var previewVersion = Get<int>(window, "_previewVersion");
        var start = new VideoTimelineRequest("trim-start", clip.Id, clip.SourceIn + TimeSpan.FromSeconds(.2));
        await TrimFrameAsync(window, start);
        var startImage = Get<Image>(window, "TrimPreviewImage").Source;
        var end = new VideoTimelineRequest("trim-end", clip.Id, clip.SourceOut - TimeSpan.FromSeconds(.2));
        await TrimFrameAsync(window, end);
        Check(!ReferenceEquals(startImage, Get<Image>(window, "TrimPreviewImage").Source), "끝 경계 프레임이 갱신되지 않았습니다.");
        var previousImage = Get<Image>(window, "TrimPreviewImage").Source;
        var latest = start;
        for (var index = 1; index <= 12; index++)
        {
            latest = start with { Time = clip.SourceIn + TimeSpan.FromSeconds(.2 + index * .02) };
            SendTrimPreview(window, latest);
        }
        await UntilAsync(() => Get<VideoTimelineRequest?>(window, "_trimPreviewWanted") == latest &&
            !ReferenceEquals(previousImage, Get<Image>(window, "TrimPreviewImage").Source), window);
        Check(Editor(window).Project.Clips.SequenceEqual(project.Clips) && Get<long>(window, "_revision") == revision,
            "임시 트림이 확정 전에 편집본 또는 저장 이력을 변경했습니다.");
        Check(Get<int>(window, "_previewVersion") == previewVersion && ReferenceEquals(Player(window).Source, playerSource),
            "트림 프레임 요청이 편집본 미리보기를 다시 구성했습니다.");
        Record("시작·끝 경계 및 최신 요청 합치기", new { latest = latest.Time.TotalSeconds, requests = 14, revision });
        for (var round = 0; round < 3; round++)
        {
            previousImage = Get<Image>(window, "TrimPreviewImage").Source;
            VideoAsset expected = assets[0];
            for (var index = 0; index < 3; index++)
            {
                expected = assets[(round + index) % 3];
                var colorClip = project.Clips.First(item => item.AssetId == expected.Id);
                SendTrimPreview(window, new VideoTimelineRequest("trim-start", colorClip.Id, colorClip.SourceIn));
            }
            await UntilAsync(() => Get<Image>(window, "TrimPreviewImage").Source is { } image &&
                !ReferenceEquals(previousImage, image), window);
            await CheckTrimPixelsAsync(window, Array.IndexOf(assets, expected));
        }

        // 포인터 취소 경로의 임시 동작 상태만 구성하고 실제 CancelInteraction을 호출합니다.
        timeline.GetType().GetField("_operation", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline, "trim-start");
        timeline.CancelInteraction();
        await UntilAsync(() => !Get<bool>(window, "_trimPreviewLoading"), window);
        Check(Get<FrameworkElement>(window, "TrimPreviewOverlay").Visibility == Visibility.Collapsed &&
            Get<Image>(window, "TrimPreviewImage").Source is null, "취소한 트림 이미지가 남았습니다.");
        Check(Editor(window).Project.Clips.SequenceEqual(project.Clips) && Editor(window).Project.Playhead == project.Playhead &&
            Get<long>(window, "_revision") == revision && Get<Guid?>(window, "_sourceAsset") == sourceAsset &&
            Get<Guid?>(window, "_selectedClip") == selected && Player(window).PlaybackSession.Position == position,
            "트림 취소가 편집본·재생 헤드·원본 또는 클립 선택을 변경했습니다.");
        Record("트림 포인터 취소 상태 보존", new { revision, sourceAsset, selected });

        await TrimFrameAsync(window, start);
        SendTrimPreview(window, null);
        await RequestAsync(window, start.Action, start.Id, start.Time, project.Clips.Count);
        Check(Get<long>(window, "_revision") == revision + 1, "트림 확정이 한 번을 넘겨 기록됐습니다.");
        Check(Get<FrameworkElement>(window, "TrimPreviewOverlay").Visibility == Visibility.Collapsed,
            "트림 확정 뒤 임시 영상이 남았습니다.");
        await ButtonEditAsync(window, "Undo_Click", project.Clips.Count);
        Check(Editor(window).Project.Clips.SequenceEqual(project.Clips), "한 번의 실행 취소로 트림 전 구간이 복원되지 않았습니다.");
        Record("트림 한 번 확정·실행 취소", new { clips = project.Clips.Count });

        SendTrimPreview(window, end);
        await InvokeTask(window, "ShowSourceAsync", clip.AssetId);
        await UntilAsync(() => Get<bool>(window, "_previewReady") && !Get<bool>(window, "_trimPreviewLoading"), window);
        Check(Get<VideoTimelineRequest?>(window, "_trimPreviewWanted") is null &&
            Get<Image>(window, "TrimPreviewImage").Source is null &&
            Get<FrameworkElement>(window, "TrimPreviewOverlay").Visibility == Visibility.Collapsed,
            "소스 교체 뒤 이전 트림 요청이 남았습니다.");
        await InvokeTask(window, "RebuildProgramAsync");
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        Record("원본 소스 교체 시 트림 취소", new { source = clip.AssetId });
        await TrimInteractionTransitionsAsync(window, clip);

    }

    // 원본 화면에서 시작한 타임라인 동작은 유지하고 명시적인 탭 전환만 취소하는지 확인합니다.
    private static async Task TrimInteractionTransitionsAsync(VideoEditorWindow window, VideoTimelineClip clip)
    {
        Program.Stage = "원본·편집본 전환 중 포인터 상태";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var operation = timeline.GetType().GetField("_operation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await InvokeTask(window, "ShowSourceAsync", clip.AssetId);
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        operation.SetValue(timeline, "seek");
        Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("seek", Guid.Empty, TimeSpan.FromSeconds(.35)));
        await UntilAsync(() => !Get<bool>(window, "_showingSource") && Get<bool>(window, "_previewReady"), window);
        Check(Get<string?>(timeline, "_operation") == "seek", "원본에서 시작한 재생 헤드 드래그가 취소됐습니다.");
        timeline.CancelInteraction();

        await InvokeTask(window, "ShowSourceAsync", clip.AssetId);
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        operation.SetValue(timeline, "trim-start");
        Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("select", clip.Id, TimeSpan.Zero));
        await UntilAsync(() => !Get<bool>(window, "_showingSource") && Get<bool>(window, "_previewReady"), window);
        Check(Get<string?>(timeline, "_operation") == "trim-start" && Get<Guid?>(window, "_selectedClip") == clip.Id,
            "원본에서 클립을 선택할 때 트림 동작 또는 선택이 보존되지 않았습니다.");
        await TrimFrameAsync(window, new VideoTimelineRequest("trim-start", clip.Id, clip.SourceIn));
        Invoke(window, "Program_Click", window, new RoutedEventArgs());
        Check(!timeline.IsInteracting && Get<VideoTimelineRequest?>(window, "_trimPreviewWanted") is null,
            "명시적인 편집본 탭 전환이 트림 동작을 취소하지 않았습니다.");
        await UntilAsync(() => !Get<bool>(window, "_trimPreviewLoading") && Get<bool>(window, "_previewReady"), window);
        Check(Get<Image>(window, "TrimPreviewImage").Source is null, "명시적 탭 전환 뒤 트림 이미지가 남았습니다.");
        Record("자동 편집본 전환의 동작 보존·명시 전환 취소", new { seekPreserved = true, trimPreserved = true });
    }

    // 끝 제외 경계의 직전 프레임을 정수·비정수 시각과 여러 원본 FPS에서 확인합니다.
    private static void TrimBoundaryPositions()
    {
        var method = typeof(VideoEditorWindow).GetMethod("TrimPreviewPosition", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var sample in new[]
        {
            (fps: 25, denominator: 1, ticks: 800000L, start: 800000L, end: 400000L),
            (fps: 25, denominator: 1, ticks: 810000L, start: 800000L, end: 800000L),
            (fps: 30, denominator: 1, ticks: 1000000L, start: 1000000L, end: 666667L),
            (fps: 24, denominator: 1, ticks: 1250000L, start: 1250000L, end: 833333L),
            (fps: 60, denominator: 1, ticks: 1000000L, start: 1000000L, end: 833333L),
            (fps: 30000, denominator: 1001, ticks: 1001000L, start: 1001000L, end: 667333L)
        })
        {
            var asset = new VideoAsset { FrameRateNumerator = sample.fps, FrameRateDenominator = sample.denominator };
            foreach (var action in new[] { "trim-start", "trim-end" })
            {
                var result = (TimeSpan)method.Invoke(null, [new VideoTimelineRequest(action, Guid.Empty, TimeSpan.FromTicks(sample.ticks)), asset, TimeSpan.FromSeconds(5)])!;
                Check(Math.Abs(result.Ticks - (action == "trim-start" ? sample.start : sample.end)) <= 1,
                    $"{sample.fps}/{sample.denominator} FPS {action} 경계가 예상 프레임과 다릅니다.");
            }
        }
        Record("트림 끝 제외 경계 프레임 계산", new { cases = 12 });
    }

    // 숨김 이미지 자체의 실제 픽셀을 읽어 최신 원본의 색과 제한된 이미지 크기를 검증합니다.
    private static async Task CheckTrimPixelsAsync(VideoEditorWindow window, int colorIndex)
    {
        var image = Get<Image>(window, "TrimPreviewImage");
        ((FrameworkElement)window.Content).UpdateLayout();
        var source = image.Source as BitmapImage;
        Check(source is not null && source.PixelWidth > 0 && source.PixelHeight > 0 &&
            Math.Max(source.PixelWidth, source.PixelHeight) <= 640, "트림 이미지 크기가 유효하지 않거나 640픽셀 제한을 넘습니다.");
        var rendered = new RenderTargetBitmap();
        await rendered.RenderAsync(image);
        Check(rendered.PixelWidth > 0 && rendered.PixelHeight > 0, "트림 이미지 픽셀을 읽지 못했습니다.");
        var buffer = await rendered.GetPixelsAsync();
        var bytes = new byte[buffer.Length];
        using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
        var offset = ((rendered.PixelHeight / 2) * rendered.PixelWidth + rendered.PixelWidth / 2) * 4;
        var channels = new[] { bytes[offset + 2], bytes[offset + 1], bytes[offset] };
        Check(channels[colorIndex] > 80 && channels.Where((value, index) => index != colorIndex).All(value => value < 35),
            $"최신 트림 원본의 색이 다릅니다: RGB {channels[0]}/{channels[1]}/{channels[2]}");
        Record("최신 트림 원본 실제 픽셀", new { colorIndex, rgb = channels, source!.PixelWidth, source.PixelHeight });
    }

    // 실제 컨트롤의 구독 경로에 임시 트림 요청 또는 취소를 전달합니다.
    private static void SendTrimPreview(VideoEditorWindow window, VideoTimelineRequest? request)
    {
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var handler = Get<EventHandler<VideoTimelineRequest?>>(timeline, "TrimPreviewRequested");
        Check(handler is not null, "트림 미리보기 이벤트가 제품에 연결되지 않았습니다.");
        handler!(timeline, request);
    }

    // 기존 이미지와 다른 실제 경계 이미지가 표시될 때까지 기다립니다.
    private static async Task TrimFrameAsync(VideoEditorWindow window, VideoTimelineRequest request)
    {
        var previous = Get<Image>(window, "TrimPreviewImage").Source;
        SendTrimPreview(window, request);
        await UntilAsync(() => Get<FrameworkElement>(window, "TrimPreviewOverlay").Visibility == Visibility.Visible &&
            Get<Image>(window, "TrimPreviewImage").Source is { } image && !ReferenceEquals(previous, image), window);
    }

    // 타임라인에서 제외된 목록 원본도 출력 대상 덮어쓰기로부터 보호되는지 확인합니다.
    private static async Task ProtectUnusedOriginalAsync(VideoEditorWindow window, VideoAsset asset)
    {
        Program.Stage = "미사용 목록 원본 출력 보호";
        var clip = Editor(window).Project.Clips.Single(item => item.AssetId == asset.Id);
        Invoke(window, "Timeline_Requested", Get<VideoTimelineControl>(window, "Timeline"), new VideoTimelineRequest("select", clip.Id, TimeSpan.Zero));
        await ButtonEditAsync(window, "DeleteClip_Click", 3);
        Check(Editor(window).Project.Clips.All(item => item.AssetId != asset.Id), "출력 보호 표본이 아직 타임라인에서 사용 중입니다.");
        var original = await File.ReadAllBytesAsync(asset.VideoPath);
        await InvokeTask(window, "ExportSnapshotAsync", asset.VideoPath, new VideoTimelineExportOptions());
        Check((await File.ReadAllBytesAsync(asset.VideoPath)).SequenceEqual(original), "미사용 목록 원본을 내보내기가 덮어썼습니다.");
        Check(Get<TextBlock>(window, "StatusText").Text.StartsWith("작업을 완료하지 못했습니다", StringComparison.Ordinal), "원본 경로 내보내기가 오류로 보고되지 않았습니다.");
        Record("미사용 목록 원본 출력 보호", new { bytesPreserved = original.Length });
        await ButtonEditAsync(window, "Undo_Click", 4);
    }

    // 보관 중 실제 저장 대기를 유지하여 경합 입력 차단과 이전 이벤트 무효화를 확인합니다.
    private static async Task BusyWorkspaceAsync(VideoAsset[] assets)
    {
        Program.Stage = "보관 중 입력 경합";
        var window = await OpenAsync();
        var original = Editor(window).Project;
        try
        {
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var version = Get<int>(window, "_previewVersion");
            var source = Player(window).Source;
            Check((bool)Invoke(window, "IsCurrentPlaybackEvent", version, source)!, "현재 미리보기 이벤트가 무효로 처리됐습니다.");
            Invoke(window, "Player_MediaOpened", Player(window), new object());
            Invoke(window, "BeginPreview", "검사 중 소스 교체");
            await DispatcherTurnAsync();
            Check(!Get<bool>(window, "_previewReady"), "이전 미리보기 완료 이벤트가 새 준비 상태를 덮었습니다.");
            Check(!(bool)Invoke(window, "IsCurrentPlaybackEvent", version, source)!, "과거 미리보기 소스가 현재 상태로 인정됐습니다.");
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Record("과거 미리보기 이벤트 무효", new { staleVersion = version, currentVersion = Get<int>(window, "_previewVersion") });

            var list = Get<ListView>(window, "VideoList");
            var opened = _opened;
            list.SelectedIndex = 0;
            await InvokeTask(window, "ShowSourceAsync", ((VideoAsset)list.SelectedItem.GetType().GetProperty("Asset")!.GetValue(list.SelectedItem)!).Id);
            await UntilAsync(() => _opened > opened && Get<bool>(window, "_previewReady"), window);
            var gate = Get<SemaphoreSlim>(window, "_saveGate");
            await gate.WaitAsync();
            try
            {
                Invoke(window, "NewProject_Click", window, new RoutedEventArgs());
                Check(Get<bool>(window, "_workspaceBusy"), "프로젝트 보관 중 바쁨 상태가 설정되지 않았습니다.");
                var revision = Get<long>(window, "_revision");
                Invoke(window, "NewProject_Click", window, new RoutedEventArgs());
                Invoke(window, "DeleteAsset_Click", window, new RoutedEventArgs());
                Invoke(window, "ProjectSettings_Click", window, new RoutedEventArgs());
                Invoke(window, "Undo_Click", window, new RoutedEventArgs());
                Invoke(window, "Timeline_Requested", Get<VideoTimelineControl>(window, "Timeline"), new VideoTimelineRequest("insert", assets[0].Id, TimeSpan.Zero));
                window.Close();
                Check(Get<long>(window, "_revision") == revision && Editor(window).Project.Clips.SequenceEqual(original.Clips), "보관 대기 중 편집 입력이 적용됐습니다.");
                Check(!Get<bool>(window, "_dialogOpen") && !Get<bool>(window, "_closed"), "보관 대기 중 대화상자가 열리거나 창이 닫혔습니다.");
                Check(Get<VideoLibraryStore>(window, "_library").Assets.Count == 3, "보관 대기 중 원본이 삭제됐습니다.");
            }
            finally { gate.Release(); }
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy") && Editor(window).Project.Clips.Count == 0, window);
            var archive = await new VideoProjectStore(Path.Combine(Program.Workspace, "Projects", $"{original.ProjectId:N}.json")).LoadAsync();
            Check(archive is not null && archive.Clips.SequenceEqual(original.Clips), "보관한 프로젝트가 경합 입력으로 변경됐습니다.");
            Record("보관 중 신규·삭제·설정·편집·닫기 차단", new { archivedClips = archive!.Clips.Count });
        }
        finally { await CloseAsync(window); }
        // 후속 반복 수명 검사의 동일한 입력 조건을 복원합니다.
        await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).SaveAsync(original);
    }

    // 창을 표시하지 않고 XAML 루트의 정적 배치를 PNG로 저장합니다.
    private static async Task CaptureLayoutAsync(VideoEditorWindow window)
    {
        Program.Stage = "숨김 XAML 배치 캡처";
        var root = Get<FrameworkElement>(window, "EditorRoot");
        try
        {
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root).AsTask().WaitAsync(Timeout);
            if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
            {
                Record("숨김 XAML 캡처 제한", new { reason = "숨김 루트가 렌더링 픽셀을 제공하지 않았습니다.", root.ActualWidth, root.ActualHeight });
                return;
            }
            var pixels = await bitmap.GetPixelsAsync();
            var bytes = new byte[pixels.Length];
            using (var reader = DataReader.FromBuffer(pixels)) reader.ReadBytes(bytes);
            var path = Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png");
            await File.WriteAllBytesAsync(path, []);
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
            await encoder.FlushAsync();
            CheckFocus();
            Record("숨김 XAML 배치 캡처", new { path, bitmap.PixelWidth, bitmap.PixelHeight, root.ActualWidth, root.ActualHeight, limitation = "DirectComposition 영상 표면은 검수 범위에서 제외합니다." });
        }
        catch (Exception error)
        {
            Record("숨김 XAML 캡처 제한", new { reason = error.Message, root.ActualWidth, root.ActualHeight });
        }
        finally { CheckFocus(); }
    }

    // 자동 저장 실패 시 원본을 보존하고 재시도는 저장·미리보기 완료로 확인합니다.
    private static async Task SaveFailureAsync(VideoEditorWindow window)
    {
        Program.Stage = "자동 저장 실패와 재시도";
        var path = Path.Combine(Program.Workspace, "current-project.json");
        var original = await File.ReadAllBytesAsync(path);
        var revision = Get<long>(window, "_revision");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Invoke(window, "Undo_Click", window, new RoutedEventArgs());
            await UntilAsync(() => Get<long>(window, "_revision") > revision && Get<TextBlock>(window, "StatusText").Text.StartsWith("작업을 완료하지 못했습니다", StringComparison.Ordinal), window);
            Check(Get<long>(window, "_savedRevision") < Get<long>(window, "_revision"), "저장 실패가 저장 완료로 처리됐습니다.");
            Check((await File.ReadAllBytesAsync(path)).SequenceEqual(original), "저장 실패 후 기존 프로젝트가 변경됐습니다.");
            window.Close();
            await UntilAsync(() => !Get<bool>(window, "_closing"), window);
            Check(!Get<bool>(window, "_closed"), "자동 저장 실패에도 편집창이 닫혔습니다.");
            Check((await File.ReadAllBytesAsync(path)).SequenceEqual(original), "닫기 저장 실패 후 기존 프로젝트가 변경됐습니다.");
        }
        var retryRevision = Get<long>(window, "_revision");
        Invoke(window, "Redo_Click", window, new RoutedEventArgs());
        await UntilAsync(() => IsEditorCommitComplete(window, retryRevision), window);
        Record("자동 저장 실패 복구", new { preserved = true, closePrevented = true, retried = true });
    }

    // 실제 시간축 편집의 저장·미리보기 완료를 기다리며 동등한 재생 소스 재사용을 허용합니다.
    private static async Task RequestAsync(VideoEditorWindow window, string action, Guid id, TimeSpan time, int count)
    {
        Program.Stage = "타임라인 " + action;
        var revision = Get<long>(window, "_revision");
        Invoke(window, "Timeline_Requested", Get<VideoTimelineControl>(window, "Timeline"), new VideoTimelineRequest(action, id, time));
        await UntilAsync(() => IsEditorCommitComplete(window, revision), window);
        Check(Editor(window).Project.Clips.Count == count, "편집 후 클립 개수가 다릅니다.");
        Record(Program.Stage, new { count, revision = Get<long>(window, "_revision") });
    }

    // 버튼 편집은 내용 개수·새 저장 버전·미리보기 완료로 검증하고 재개방을 강제하지 않습니다.
    private static async Task ButtonEditAsync(VideoEditorWindow window, string handler, int count)
    {
        Program.Stage = handler;
        var revision = Get<long>(window, "_revision");
        Invoke(window, handler, window, new RoutedEventArgs());
        await UntilAsync(() => Editor(window).Project.Clips.Count == count && IsEditorCommitComplete(window, revision), window);
        Record(handler, new { count });
    }

    // 저장된 새 편집과 미리보기 작업 완료를 확인하고 빈 프로젝트는 빈 화면 완료 신호를 사용합니다.
    private static bool IsEditorCommitComplete(VideoEditorWindow window, long previousRevision)
    {
        var revision = Get<long>(window, "_revision");
        if (revision <= previousRevision || Get<long>(window, "_savedRevision") != revision ||
            !Get<Task>(window, "_programPreviewTask").IsCompletedSuccessfully) return false;
        return Editor(window).Project.HasContent ? Get<bool>(window, "_previewReady")
            : Get<TaskCompletionSource<bool>?>(window, "_previewCompletion")?.Task.IsCompletedSuccessfully == true;
    }

    // 정지 탐색은 재생기 이동 없이 논리 시각과 제출 프레임의 매핑으로 확인합니다.
    private static async Task SeekAsync(VideoEditorWindow window, TimeSpan position)
    {
        Program.Stage = "편집본 탐색";
        var watch = Stopwatch.StartNew();
        await InvokeTask(window, "SeekProgramAsync", position);
        var plan = Get<VideoPreviewRenderPlan>(Get<object>(window, "_frameCoordinator"), "_plan");
        var expected = position.TotalSeconds;
        var actual = Editor(window).Project.Playhead.TotalSeconds;
        Check(Math.Abs(actual - expected) <= .05 && Get<long>(window, "_stillPresentedFrame") ==
            Math.Clamp(plan.FrameIndex(position), 0, plan.TotalFrames - 1), "정지 프레임의 탐색 위치 매핑이 다릅니다.");
        Record("탐색 완료", new { requested = position.TotalSeconds, expected, actual, milliseconds = watch.Elapsed.TotalMilliseconds });
    }

    // 저장된 동일 프로젝트를 반복해서 열고 닫으며 자원 회수를 측정합니다.
    private static async Task LifetimeAsync(int index)
    {
        Program.Stage = $"반복 수명 {index + 1}";
        var window = await OpenAsync();
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        Check(Editor(window).Project.Clips.Count == 4, "재개한 프로젝트의 클립 개수가 다릅니다.");
        await SeekAsync(window, TimeSpan.FromSeconds(.35 + index % 3));
        var clip = Editor(window).Project.Clips[0];
        await TrimFrameAsync(window, new VideoTimelineRequest("trim-start", clip.Id, clip.SourceIn));
        SendTrimPreview(window, new VideoTimelineRequest("trim-end", clip.Id, clip.SourceOut));
        Check(Get<bool>(window, "_trimPreviewLoading"), "닫기 전 트림 작업자가 실행 중이 아닙니다.");
        Record("닫기 전 자원", new { iteration = index + 1, resource = ProcessResources() });
        await CloseAsync(window);
        await UntilAsync(() => !Get<bool>(window, "_trimPreviewLoading"), window);
        Check(Get<VideoTimelineRequest?>(window, "_trimPreviewWanted") is null &&
            Get<Image>(window, "TrimPreviewImage").Source is null, "종료한 창에 트림 작업 또는 이미지가 남았습니다.");
    }

    // 네이티브 닫기 이벤트와 제품 자원 해제 상태를 확인합니다.
    private static async Task CloseAsync(VideoEditorWindow window)
    {
        if (Get<bool>(window, "_closed")) return;
        Program.Stage = "자동 저장 후 창 닫기";
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = Editor(window).Project;
        // 실제 창 닫힘을 대기 작업으로 전달합니다.
        void OnClosed(object sender, WindowEventArgs args) => closed.TrySetResult();
        window.Closed += OnClosed;
        try
        {
            window.Close();
            await closed.Task.WaitAsync(Timeout);
        }
        finally { window.Closed -= OnClosed; }
        Check(Get<bool>(window, "_closed"), "창 종료 상태가 갱신되지 않았습니다.");
        var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
        Check(saved is not null && saved.Clips.SequenceEqual(expected.Clips) && saved.Playhead == expected.Playhead && saved.Settings == expected.Settings, "닫기 전에 최신 편집 상태가 저장되지 않았습니다.");
        CheckFocus();
    }

    // 고정 완료 지연 대신 관측 조건이 충족될 때까지 UI 큐를 처리합니다.
    private static async Task UntilAsync(Func<bool> predicate, VideoEditorWindow window)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            CheckFocus();
            if (watch.Elapsed > Timeout) throw new TimeoutException($"{Program.Stage}: {Get<TextBlock>(window, "StatusText").Text} / {Get<TextBlock>(window, "PreviewNotice").Text} / 준비={Get<bool>(window, "_previewReady")}, 편집={Get<long>(window, "_revision")}, 저장={Get<long>(window, "_savedRevision")}");
            await Task.Delay(25);
        }
        CheckFocus();
    }

    // 해제 후 UI 큐에 남은 콜백이 한 차례 처리되도록 합니다.
    private static Task DispatcherTurnAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.GetForCurrentThread().TryEnqueue(() => completion.TrySetResult());
        return completion.Task;
    }

    // 현재 프로세스의 네이티브 메모리·핸들 수를 읽습니다.
    private static object ProcessResources()
    {
        using var process = Process.GetCurrentProcess(); process.Refresh();
        return new { privateMiB = process.PrivateMemorySize64 / 1048576d, workingMiB = process.WorkingSet64 / 1048576d, handles = process.HandleCount,
            gdiObjects = GetGuiResources(process.Handle, 0), userObjects = GetGuiResources(process.Handle, 1), threads = process.Threads.Count,
            liveWindowWrappers = WindowReferences.Count(reference => reference.TryGetTarget(out _)) };
    }

    // 제품의 실제 편집 상태를 읽습니다.
    private static VideoTimelineEditor Editor(VideoEditorWindow window) => Get<VideoTimelineEditor>(window, "_editor");
    // 제품의 실제 미디어 재생기를 읽습니다.
    private static MediaPlayer Player(VideoEditorWindow window) => Get<MediaPlayer>(window, "_player");
    // 검사 대상의 비공개 필드를 읽어 완료 상태를 관측합니다.
    private static T Get<T>(object target, string name) => (T)(target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target) ?? (object?)default(T))!;
    // 제품 이벤트 처리기를 수정 없이 호출합니다.
    private static object? Invoke(object target, string name, params object?[] args) => (target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new MissingMethodException(name)).Invoke(target, args);
    // 제품의 비동기 작업을 실제 완료까지 기다립니다.
    private static Task InvokeTask(object target, string name, params object?[] args) => ((Task)Invoke(target, name, args)!).WaitAsync(Timeout);
    // 검사 조건 위반을 조용히 통과시키지 않습니다.
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    // 완료 단계와 측정 근거를 결과 파일에 즉시 남깁니다.
    private static void Record(string stage, object evidence) { Program.Results.Add(new { stage, pass = true, evidence }); Program.Save(false); }
    // 검사 프로세스가 사용자의 전경 포커스를 가져오지 않았는지 읽기 전용으로 확인합니다.
    private static void CheckFocus() { GetWindowThreadProcessId(GetForegroundWindow(), out var process); Check(process != Environment.ProcessId, "검사 창이 사용자 전경 포커스를 가져왔습니다."); }
    // 숨김 검사 창의 네이티브 입력을 막아 제품의 텍스트 포커스 요청도 전경을 활성화하지 못하게 합니다.
    private static void PreventTestWindowActivation(Window window)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        EnableWindow(handle, false);
        Check(!IsWindowEnabled(handle), "숨김 검사 창의 네이티브 입력을 차단하지 못했습니다.");
    }
    // 검사 프로세스 소유 창의 네이티브 입력만 비활성화합니다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enabled);
    // 네이티브 입력 차단 적용 여부를 확인합니다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);
    // 현재 전경 창 핸들을 읽습니다.
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    // 창을 소유한 프로세스 식별자를 읽습니다.
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    // 현재 프로세스의 USER·GDI 객체 개수를 읽습니다.
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
}
