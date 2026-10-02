using System.Text.Json;
using EzShot.Core.VideoEditing;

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

    // 임시 파일을 완전히 기록한 뒤 원자적으로 교체하여 이전 저장을 보존한다.
    public async Task SaveAsync(VideoTimelineProject project, CancellationToken cancellationToken = default)
    {
        VideoTimelineEditor.Validate(project);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, project, Options, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                // 손상된 현재 파일이 정상 백업을 덮지 않도록 교체 전에 검증한다.
                var validCurrent = true;
                try { await ReadAsync(path, cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException) { validCurrent = false; }
                cancellationToken.ThrowIfCancellationRequested();
                File.Replace(temporary, path, validCurrent ? path + ".bak" : null);
            }
            else File.Move(temporary, path);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    // 이전 형식의 배속과 효과를 보존하고 기존 합성 순서를 공통 레이어로 이관한다.
    private static async Task<VideoTimelineProject> ReadAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous);
        var project = await JsonSerializer.DeserializeAsync<VideoTimelineProject>(stream, Options, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("영상 프로젝트가 비어 있습니다.");
        if (project.SchemaVersion is 1 or 2)
        {
            if (project.Clips.Any(clip => clip is null)) throw new InvalidDataException("빈 클립 항목은 사용할 수 없습니다.");
            var track = new VideoTimelineTrack(Guid.NewGuid(), "영상 1");
            var clips = new List<VideoTimelineClip>();
            var placements = new List<VideoPlacement>();
            decimal end = 0;
            foreach (var clip in project.Clips)
            {
                if (clip.GapBefore < TimeSpan.Zero || clip.SourceIn < TimeSpan.Zero || clip.SourceOut <= clip.SourceIn)
                    throw new InvalidDataException("이전 프로젝트의 클립 구간이 유효하지 않습니다.");
                var start = end + (project.SchemaVersion == 1 ? 0 : clip.GapBefore.Ticks);
                end = start + (clip.SourceOut - clip.SourceIn).Ticks;
                if (start > long.MaxValue || end > long.MaxValue) throw new InvalidDataException("이전 프로젝트의 길이가 시간 범위를 벗어납니다.");
                var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, project.Settings.Width, project.Settings.Height, Stretch: false);
                placements.Add(placement);
                clips.Add(clip with { PlaybackSpeed = 1, GapBefore = TimeSpan.Zero, Start = TimeSpan.FromTicks((long)start), TrackId = track.Id, PlacementId = placement.Id });
            }
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings,
                clips, project.Playhead, project.PixelsPerSecond, clips.Count == 0 ? [] : [track], placements);
        }
        if (project.SchemaVersion is 3 or 4 or 5)
        {
            if (project.Clips.Any(clip => clip is null)) throw new InvalidDataException("빈 클립 항목은 사용할 수 없습니다.");
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings,
                project.Clips.Select(clip => project.SchemaVersion == 3 ? clip with { PlaybackSpeed = 1 } : clip).ToArray(), project.Playhead,
                project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView);
        }
        if (project.SchemaVersion == 6)
            project = new(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings, project.Clips,
                project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
                project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds);
        VideoTimelineEditor.Validate(project);
        return project;
    }
}
