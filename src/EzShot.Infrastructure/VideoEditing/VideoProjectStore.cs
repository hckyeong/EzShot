using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public sealed class VideoProjectStore
{
    private readonly string path;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // 주입된 프로젝트 경로에서만 저장과 복구를 수행한다.
    public VideoProjectStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
    }

    // 정상 프로젝트를 읽고 손상된 현재 파일은 직전 정상 백업으로 복구한다.
    public async Task<VideoTimelineProject?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
                return File.Exists(path + ".bak") ? await ReadAsync(path + ".bak", cancellationToken).ConfigureAwait(false) : null;
            try { return await ReadAsync(path, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException)
            {
                if (!File.Exists(path + ".bak")) throw;
                return await ReadAsync(path + ".bak", cancellationToken).ConfigureAwait(false);
            }
        }
        finally { gate.Release(); }
    }

    // Rust의 디스크 동기화·교체를 사용하고 손상된 이전 파일의 백업 방지 규칙을 유지합니다.
    public async Task SaveAsync(VideoTimelineProject project, CancellationToken cancellationToken = default)
    {
        VideoTimelineEditor.Validate(project);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var pending = await NativeAtomicFile.PrepareAsync(path, (stream, token) => JsonSerializer.SerializeAsync(stream, project, Options, token),
                createDirectory: true, writeThrough: true, token: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                // 손상된 현재 파일이 정상 백업을 덮지 않도록 교체 전에 검증한다.
                var validCurrent = true;
                try { await ReadAsync(path, cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException) { validCurrent = false; }
                cancellationToken.ThrowIfCancellationRequested();
                await pending.CommitAsync(validCurrent ? NativeFileCommitMode.ReplaceWithBackup : NativeFileCommitMode.Replace, cancellationToken).ConfigureAwait(false);
            }
            else await pending.CommitAsync(NativeFileCommitMode.MoveNew, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    // Rust의 읽기·이전 스키마 계획을 기존 모델에 연결해 배속·효과·합성 순서를 보존합니다.
    private static async Task<VideoTimelineProject> ReadAsync(string filePath, CancellationToken cancellationToken)
    {
        var project = await NativeFileReader.ReadAsync(filePath, (stream, token) => JsonSerializer.DeserializeAsync<VideoTimelineProject>(stream, Options, token), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("영상 프로젝트가 비어 있습니다.");
        if (project.SchemaVersion == VideoTimelineProject.CurrentSchemaVersion)
        {
            VideoTimelineEditor.Validate(project);
            return project;
        }
        var plan = NativeTimelineMigration.Plan(project.SchemaVersion, project.Clips.Select(clip => clip is null
            ? default : new NativeLegacyClip(clip.SourceIn.Ticks, clip.SourceOut.Ticks, clip.GapBefore.Ticks)).ToArray());
        if (plan.Mode == 1)
        {
            var track = new VideoTimelineTrack(Guid.NewGuid(), "영상 1");
            var clips = new List<VideoTimelineClip>();
            var placements = new List<VideoPlacement>();
            for (var index = 0; index < project.Clips.Count; index++)
            {
                var clip = project.Clips[index];
                var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, project.Settings.Width, project.Settings.Height, Stretch: false);
                placements.Add(placement);
                clips.Add(clip with { PlaybackSpeed = 1, GapBefore = TimeSpan.Zero, Start = TimeSpan.FromTicks(plan.Starts[index]), TrackId = track.Id, PlacementId = placement.Id });
            }
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings,
                clips, project.Playhead, project.PixelsPerSecond, clips.Count == 0 ? [] : [track], placements);
        }
        if (plan.Mode is 2 or 3)
        {
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings,
                project.Clips.Select(clip => plan.Mode == 2 ? clip with { PlaybackSpeed = 1 } : clip).ToArray(), project.Playhead,
                project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView);
        }
        if (plan.Mode == 4)
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings, project.Clips,
                project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
                project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds);
        VideoTimelineEditor.Validate(project);
        return project;
    }
}
