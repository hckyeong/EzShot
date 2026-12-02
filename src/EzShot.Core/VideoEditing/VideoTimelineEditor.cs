using System.Runtime.InteropServices;
using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor : IDisposable
{
    private VideoTimelineProject project;
    private readonly NativeTimelineHistory history;
    // Rust가 발급한 편집 이력 식별자를 반환합니다.
    public long CurrentHistoryId => history.CurrentId;
    // 네이티브 이력에 남은 식별자를 독립 집합으로 반환합니다.
    public IReadOnlySet<long> RetainedHistoryIds => MemoryMarshal.Cast<byte, long>(history.Read(2)).ToArray().ToHashSet();
    public VideoTimelineProject Project => project;
    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public TimeSpan Duration => VideoTimelineLayout.GetDuration(project);
    // 현재·실행 취소·다시 실행의 원본 참조를 Rust에서 집계합니다.
    public IReadOnlySet<Guid> UsedAssetIds => MemoryMarshal.Cast<byte, Guid>(history.Read(1)).ToArray().ToHashSet();

    // 복구 상태를 검증하고 실제 이력 소유권을 Rust에 전달합니다.
    public VideoTimelineEditor(VideoTimelineProject project)
    {
        using var bytes = EncodeValidated(project);
        this.project = project;
        history = new(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
    }

    // 편집기 교체·종료 시 네이티브 현재 상태와 양쪽 이력을 즉시 해제합니다.
    public void Dispose() => history.Dispose();

    // 공개 모델의 전달만 담당하고 프로젝트 규칙 검증은 Rust에서 수행합니다.
    public static void Validate(VideoTimelineProject project)
    {
        using var bytes = EncodeValidated(project);
    }
    // 검증한 전달 버퍼를 생성·확정 경로에서 재사용하고 실패하면 즉시 반환합니다.
    private static MemoryStream EncodeValidated(VideoTimelineProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var bytes = VideoNativeProjectCodec.Encode(project);
        try
        {
            NativeTimelineValidation.Validate(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
            return bytes;
        }
        catch { bytes.Dispose(); throw; }
    }

    // 출력 한 프레임의 최소 길이를 기존 반올림 계약의 Rust 판정으로 확인합니다.
    private static bool HasFrame(long ticks, VideoProjectSettings settings, double? effectiveSpeed = null)
    {
        return EzShot.NativeBridge.NativeTimelineEdit.HasFrame(ticks, VideoNativeTimeline.Settings(settings), effectiveSpeed ?? settings.PlaybackSpeed);
    }

    // 식별자에 해당하는 클립의 출력 시작을 반환한다.
    public TimeSpan GetClipStart(Guid id) => VideoTimelineLayout.GetClipStart(project, FindClip(id));
    // 식별자에 해당하는 클립의 출력 끝을 반환한다.
    public TimeSpan GetClipEnd(Guid id) => VideoTimelineLayout.GetClipEnd(project, FindClip(id));
    // 필수 클립 참조가 존재하는지 확인한다.
    private VideoTimelineClip FindClip(Guid id) => project.Clips.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentException("클립을 찾을 수 없습니다.", nameof(id));
    // 타임라인 위치를 클립 내부의 원본 시간으로 변환한다.
    public TimeSpan GetSourceTime(Guid id, TimeSpan timelineTime)
    {
        return VideoTimelineLayout.GetSourceTime(project, FindClip(id), timelineTime);
    }

    // 현재 출력 크기의 새 객체와 독립 트랙을 추가한다.
    public bool Insert(Guid assetId, TimeSpan duration, TimeSpan at) => Insert(assetId, duration, at, project.Settings.Width, project.Settings.Height);
    // 원본을 복사하지 않고 지정한 화면 객체와 독립 트랙을 생성한다.
    public bool Insert(Guid assetId, TimeSpan duration, TimeSpan at, double width, double height,
        double? x = null, double? y = null, int? trackIndex = null, string? name = null)
    {
        var bounds = project.CanvasBounds;
        var placement = new VideoPlacement(Guid.NewGuid(), x ?? (project.Placements.Count == 0 ? 0 : bounds.X + (bounds.Width - width) / 2),
            y ?? (project.Placements.Count == 0 ? 0 : bounds.Y + (bounds.Height - height) / 2), width, height);
        var track = new VideoTimelineTrack(Guid.NewGuid(), name ?? $"영상 {project.Tracks.Count + 1}");
        var tracks = project.Tracks.ToList();
        var index = trackIndex ?? tracks.Count;
        if (index < 0 || index > tracks.Count) throw new ArgumentOutOfRangeException(nameof(trackIndex));
        tracks.Insert(index, track);
        var clip = new VideoTimelineClip(Guid.NewGuid(), assetId, TimeSpan.Zero, duration, TrackId: track.Id, PlacementId: placement.Id, Start: Position(at));
        return Commit(Copy(clips: project.Clips.Append(clip).ToArray(), tracks: tracks, placements: project.Placements.Append(placement).ToArray()));
    }

    // 기존 트랙의 빈 구간에 독립 화면 객체를 추가하고 이웃 클립·레이어 순서를 보존합니다.
    public bool InsertIntoTrack(Guid assetId, TimeSpan duration, TimeSpan at, Guid trackId, double width, double height,
        double? x = null, double? y = null)
    {
        var start = VideoTimelineInsertion.FindStart(project, trackId, duration, at);
        var bounds = project.CanvasBounds;
        var placement = new VideoPlacement(Guid.NewGuid(), x ?? bounds.X + (bounds.Width - width) / 2,
            y ?? bounds.Y + (bounds.Height - height) / 2, width, height);
        var clip = new VideoTimelineClip(Guid.NewGuid(), assetId, TimeSpan.Zero, duration,
            TrackId: trackId, PlacementId: placement.Id, Start: start);
        return Commit(Copy(clips: project.Clips.Append(clip).ToArray(), placements: project.Placements.Append(placement).ToArray()));
    }

    // 선택이 없는 호환 호출은 해당 시간의 첫 활성 클립을 분할한다.
    public bool Split(TimeSpan time) => Split(time, null);
    // 선택 클립만 분할하고 두 조각에서 같은 화면 객체를 공유한다.
    public bool Split(TimeSpan time, Guid? selectedClipId) => Split(time, selectedClipId, preserveTime: false);

    // 분할 시각과 후속 반올림 보정을 Rust에서 계산한 뒤 기존 이력으로 확정합니다.
    public bool Split(TimeSpan time, Guid? selectedClipId, bool preserveTime)
    {
        var clip = selectedClipId.HasValue ? project.Clips.FirstOrDefault(c => c.Id == selectedClipId) : VideoTimelineLayout.GetActiveClips(project, time).FirstOrDefault();
        if (clip is null) return false;
        var target = Position(time, quantize: !preserveTime);
        var values = EzShot.NativeBridge.NativeTimelineEdit.Split(VideoNativeTimeline.EditItems(project.Clips), [clip.Id],
            VideoNativeTimeline.Settings(project.Settings), target.Ticks, single: true);
        if (!values.Any(value => value.IsSplit != 0)) return false;
        return Commit(Copy(clips: VideoNativeTimeline.ApplySplit(project.Clips, values)));
    }

    // 절대 시작만 변경하고 같은 트랙과 겹치는 이동은 거부한다.
    public bool Move(Guid clipId, TimeSpan targetTimeBeforeRemoval)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        return Commit(Copy(clips: project.Clips.Select(c => c.Id == clipId ? c with { Start = Position(targetTimeBeforeRemoval) } : c).ToArray()));
    }

    // 선택 클립과 연결 오디오를 지정 트랙으로 옮기고 비게 된 원래 트랙을 정리한다.
    public bool Move(Guid clipId, TimeSpan targetTime, Guid targetTrackId)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        if (!project.Tracks.Any(t => t.Id == targetTrackId)) throw new ArgumentException("이동할 트랙을 찾을 수 없습니다.", nameof(targetTrackId));
        return MoveClip(clip, targetTime, targetTrackId, project.Tracks);
    }

    // 트랙 사이에 놓은 클립은 새 트랙으로 분리하고 단독 클립은 기존 트랙의 순서만 바꾼다.
    public bool MoveToNewTrack(Guid clipId, TimeSpan targetTime, int trackIndex)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        if (trackIndex < 0 || trackIndex > project.Tracks.Count) throw new ArgumentOutOfRangeException(nameof(trackIndex));
        var tracks = project.Tracks.ToList();
        var source = tracks.First(t => t.Id == clip.TrackId);
        var target = source;
        if (project.Clips.Count(c => c.TrackId == source.Id) == 1)
        {
            var oldIndex = tracks.IndexOf(source);
            tracks.RemoveAt(oldIndex);
            if (trackIndex > oldIndex) trackIndex--;
        }
        else target = source with { Id = Guid.NewGuid() };
        tracks.Insert(trackIndex, target);
        return MoveClip(clip, targetTime, target.Id, tracks);
    }

    // 트랙·시각·배치 참조를 한 번에 확정하며 다른 트랙의 분할 조각은 독립적으로 조절하게 한다.
    private bool MoveClip(VideoTimelineClip clip, TimeSpan targetTime, Guid targetTrackId, IReadOnlyList<VideoTimelineTrack> tracks,
        IReadOnlyList<Guid>? layerOrder = null, bool preserveTime = false)
    {
        var placementId = clip.PlacementId;
        var placements = project.Placements;
        if (targetTrackId != clip.TrackId && project.Clips.Any(c => c.Id != clip.Id && c.PlacementId == placementId))
        {
            var placement = placements.First(p => p.Id == placementId) with { Id = Guid.NewGuid() };
            placements = placements.Append(placement).ToArray();
            placementId = placement.Id;
        }
        var moved = clip with { Start = Position(targetTime, quantize: !preserveTime), TrackId = targetTrackId, PlacementId = placementId };
        var clips = project.Clips.Select(c => c.Id == clip.Id ? moved : c).ToArray();
        return Commit(Copy(clips: clips, placements: placements,
            tracks: tracks.Where(t => t.Id != clip.TrackId || clips.Any(c => c.TrackId == t.Id)).ToArray(), layerOrder: layerOrder));
    }

    // Rust에서 검증한 트림 시간만 교체하여 이웃 위치와 이력 계약을 유지합니다.
    public bool Trim(Guid clipId, TimeSpan sourceIn, TimeSpan sourceOut, TimeSpan sourceDuration)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        var value = EzShot.NativeBridge.NativeTimelineEdit.Trim(VideoNativeTimeline.Clip(clip), VideoNativeTimeline.Settings(project.Settings),
            sourceIn.Ticks, sourceOut.Ticks, sourceDuration.Ticks);
        return Commit(Copy(clips: project.Clips.Select(c => c.Id == clipId ? VideoNativeTimeline.Apply(c, value) : c).ToArray()));
    }

    // 마지막 참조를 잃은 객체와 빈 트랙까지 한 번에 제거한다.
    public bool Remove(Guid id)
    {
        var clips = project.Clips.Where(c => c.Id != id).ToArray();
        return Commit(Copy(clips: clips, tracks: project.Tracks.Where(t => clips.Any(c => c.TrackId == t.Id)).ToArray(),
            placements: project.Placements.Where(p => clips.Any(c => c.PlacementId == p.Id)).ToArray()));
    }
    // 객체 위치나 크기를 변경하고 캔버스 합집합을 다시 계산한다.
    public bool UpdatePlacement(VideoPlacement placement)
    {
        if (!project.Placements.Any(p => p.Id == placement.Id)) throw new ArgumentException("화면 객체를 찾을 수 없습니다.");
        return Commit(Copy(placements: project.Placements.Select(p => p.Id == placement.Id ? placement : p).ToArray()));
    }
    // 여러 객체의 교체값을 전체 검증한 뒤 한 번의 편집으로 저장한다.
    public bool UpdatePlacements(IReadOnlyList<VideoPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        if (placements.Any(p => p is null) || placements.Select(p => p.Id).Distinct().Count() != placements.Count ||
            placements.Any(p => !project.Placements.Any(existing => existing.Id == p.Id)))
            throw new ArgumentException("화면 객체 참조가 유효하지 않습니다.", nameof(placements));
        var replacements = placements.ToDictionary(p => p.Id);
        return Commit(Copy(placements: project.Placements.Select(p => replacements.GetValueOrDefault(p.Id, p)).ToArray()));
    }
    // Rust에서 목표 길이의 무변경 여부와 새 배속을 받아 기존 이력에 연결합니다.
    public bool SetClipDuration(Guid clipId, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
            throw new ArgumentException("목표 길이는 표현 가능한 0보다 큰 초 단위 값이어야 합니다.", nameof(seconds));
        var clip = FindClip(clipId);
        var result = NativeTimelineCommands.DurationSpeed(VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed, seconds);
        return result.Changed && SetClipPlaybackSpeed(clipId, result.Speed);
    }

    // Rust에서 단일 클립 배속과 후속 이동을 계산하고 기존 편집 이력에 저장합니다.
    public bool SetClipPlaybackSpeed(Guid clipId, double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("배속은 유한한 양수여야 합니다.", nameof(speed));
        var clip = FindClip(clipId);
        if (clip.PlaybackSpeed == speed) return false;
        var result = EzShot.NativeBridge.NativeTimelineEdit.Speeds(VideoNativeTimeline.EditItems(project.Clips), [clipId],
            VideoNativeTimeline.Settings(project.Settings), speed, EzShot.NativeBridge.NativeTimelineSpeedKind.SingleSpeed);
        return Commit(Copy(clips: VideoNativeTimeline.Apply(project.Clips, result)));
    }
    // 뒤에서 앞으로 저장된 트랙의 순서를 변경한다.
    public bool ReorderTrack(Guid id, int index)
    {
        var tracks = project.Tracks.ToList();
        var track = tracks.FirstOrDefault(t => t.Id == id) ?? throw new ArgumentException("트랙을 찾을 수 없습니다.");
        if (index < 0 || index >= tracks.Count) throw new ArgumentOutOfRangeException(nameof(index));
        tracks.Remove(track);
        tracks.Insert(index, track);
        return Commit(Copy(tracks: tracks));
    }
    // 트랙의 음소거 상태를 편집 이력에 기록한다.
    public bool SetTrackMuted(Guid id, bool muted)
    {
        if (!project.Tracks.Any(t => t.Id == id)) throw new ArgumentException("트랙을 찾을 수 없습니다.");
        return Commit(Copy(tracks: project.Tracks.Select(t => t.Id == id ? t with { IsMuted = muted } : t).ToArray()));
    }
    // 출력 설정을 변경하되 객체 합집합으로 해상도를 유지한다.
    public bool SetSettings(VideoProjectSettings settings) => Commit(Copy(settings: settings));
    // 화면 확대·이동은 네이티브 현재 보기에만 반영하고 이력을 만들지 않습니다.
    public void SetCompositionView(VideoCompositionView view)
    {
        var next = Copy(view: view);
        Validate(next);
        UpdateNativeView(next);
        project = next;
    }
    // 타임라인 탐색·배율을 네이티브 보기 상태와 동기화합니다.
    public void SetViewState(TimeSpan playhead, double pixelsPerSecond)
    {
        var next = Copy(playhead: playhead < TimeSpan.Zero ? TimeSpan.Zero : playhead > Duration ? Duration : playhead, pixelsPerSecond: pixelsPerSecond);
        Validate(next);
        UpdateNativeView(next);
        project = next;
    }
    // 현재 표시 상태를 유지하며 이전 편집으로 되돌린다.
    public bool Undo() => Restore(false);
    // 현재 표시 상태를 유지하며 취소한 편집을 다시 적용한다.
    public bool Redo() => Restore(true);
    // Rust가 현재 보기와 결합한 이력 스냅샷을 기존 공개 모델로 복원합니다.
    private bool Restore(bool redo)
    {
        if (!history.Step(redo)) return false;
        var next = VideoNativeProjectCodec.Decode(history.Read());
        Validate(next);
        project = next;
        return true;
    }
    // 검증된 편집을 Rust에서 비교·공유·확정하고 현재 화면 모델을 갱신합니다.
    private bool Commit(VideoTimelineProject next)
    {
        using var bytes = EncodeValidated(next);
        if (!history.Commit(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)))) return false;
        project = next;
        SetViewState(project.Playhead, project.PixelsPerSecond);
        return true;
    }
    // 픽셀이나 편집 목록을 다시 보내지 않고 현재 보기만 전달합니다.
    private void UpdateNativeView(VideoTimelineProject value) => history.SetView(new(value.Playhead.Ticks, value.PixelsPerSecond,
        value.CompositionView.Zoom, value.CompositionView.OffsetX, value.CompositionView.OffsetY));
    // 지정한 편집 속성만 바꾼 독립 스냅샷을 생성한다.
    private VideoTimelineProject Copy(IReadOnlyList<VideoTimelineClip>? clips = null, IReadOnlyList<VideoTimelineTrack>? tracks = null,
        IReadOnlyList<VideoPlacement>? placements = null, VideoProjectSettings? settings = null, VideoCompositionView? view = null,
        TimeSpan? playhead = null, double? pixelsPerSecond = null, IReadOnlyList<VideoEffect>? effects = null,
        IReadOnlyList<VideoEffectTrack>? effectTracks = null, string? backgroundColor = null,
        VideoCanvasBounds? retainedCanvasBounds = null, bool restoreBounds = false, IReadOnlyList<Guid>? layerOrder = null) => new(project.ProjectId, project.SchemaVersion, settings ?? project.Settings,
            clips ?? project.Clips, playhead ?? project.Playhead, pixelsPerSecond ?? project.PixelsPerSecond, tracks ?? project.Tracks,
            placements ?? project.Placements, view ?? project.CompositionView, effects ?? project.Effects,
            effectTracks ?? project.EffectTracks, backgroundColor ?? project.BackgroundColor,
            restoreBounds ? retainedCanvasBounds : clips is { Count: 0 } && project.Clips.Count > 0
                ? project.CanvasBounds : retainedCanvasBounds ?? project.RetainedCanvasBounds,
            layerOrder ?? SynchronizeLayers(tracks ?? project.Tracks, effectTracks ?? project.EffectTracks));
    // 기존 경계 보존과 전체 배속·프레임 정렬을 네이티브 위치 계산에 맡깁니다.
    private TimeSpan Position(TimeSpan time, bool quantize = true)
    {
        return TimeSpan.FromTicks(EzShot.NativeBridge.NativeTimelineEdit.Position(VideoNativeTimeline.Clips(project.Clips),
            VideoNativeTimeline.Settings(project.Settings), time.Ticks, quantize));
    }
}
