using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    private VideoTimelineProject project;
    // 편집 스냅샷과 선택 상태 복원에 사용하는 이력 식별자를 함께 보관합니다.
    private sealed record HistoryEntry(long Id, VideoTimelineProject Project);
    private static long nextHistoryId;
    private readonly Stack<HistoryEntry> undo = new();
    private readonly Stack<HistoryEntry> redo = new();
    // 보기 변경과 분리된 현재 편집 이력의 비직렬화 식별자를 반환한다.
    public long CurrentHistoryId { get; private set; } = Interlocked.Increment(ref nextHistoryId);
    // 현재 상태와 실행 취소·다시 실행에 남은 식별자의 독립 집합을 반환한다.
    public IReadOnlySet<long> RetainedHistoryIds => undo.Select(entry => entry.Id).Concat(redo.Select(entry => entry.Id))
        .Append(CurrentHistoryId).ToHashSet();
    public VideoTimelineProject Project => project;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public TimeSpan Duration => ReferenceTimelineLayout.GetDuration(project);
    public IReadOnlySet<Guid> UsedAssetIds => project.Clips.Concat(undo.SelectMany(entry => entry.Project.Clips))
        .Concat(redo.SelectMany(entry => entry.Project.Clips)).Select(c => c.AssetId).ToHashSet();

    // 복구한 프로젝트의 시간과 식별자를 검증한다.
    public ReferenceTimelineEditor(VideoTimelineProject project)
    {
        Validate(project);
        this.project = project;
    }

    // 저장 형식과 객체 참조 및 같은 트랙의 시간 중복을 검증한다.
    public static void Validate(VideoTimelineProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion != VideoTimelineProject.CurrentSchemaVersion)
            throw new NotSupportedException("지원하지 않는 영상 프로젝트 버전입니다.");
        var s = project.Settings;
        var v = project.CompositionView;
        if (project.ProjectId == Guid.Empty || s.Width <= 0 || s.Height <= 0 || s.FrameRateNumerator <= 0 || s.FrameRateDenominator <= 0 ||
            !double.IsFinite(s.PlaybackSpeed) || s.PlaybackSpeed <= 0 || !double.IsFinite(project.PixelsPerSecond) || project.PixelsPerSecond <= 0 ||
            project.Playhead < TimeSpan.Zero || !double.IsFinite(v.Zoom) || v.Zoom <= 0 || !double.IsFinite(v.OffsetX) || !double.IsFinite(v.OffsetY))
            throw new ArgumentException("영상 프로젝트 설정이 유효하지 않습니다.");
        if (project.Clips.Any(c => c is null) || project.Tracks.Any(t => t is null) || project.Placements.Any(p => p is null))
            throw new ArgumentException("빈 프로젝트 항목은 사용할 수 없습니다.");
        var tracks = project.Tracks.Select(t => t.Id).ToHashSet();
        var placements = project.Placements.Select(p => p.Id).ToHashSet();
        if (tracks.Contains(Guid.Empty) || placements.Contains(Guid.Empty) || tracks.Count != project.Tracks.Count || placements.Count != project.Placements.Count ||
            project.Clips.Select(c => c.Id).Distinct().Count() != project.Clips.Count || project.Tracks.Any(t => string.IsNullOrWhiteSpace(t.Name)))
            throw new ArgumentException("프로젝트 식별자 또는 트랙 이름이 유효하지 않습니다.");
        foreach (var clip in project.Clips)
        {
            if (clip.Id == Guid.Empty || clip.AssetId == Guid.Empty || clip.SourceIn < TimeSpan.Zero || clip.SourceOut <= clip.SourceIn ||
                clip.GapBefore != TimeSpan.Zero || clip.Start < TimeSpan.Zero || !tracks.Contains(clip.TrackId) || !placements.Contains(clip.PlacementId) ||
                !HasFrame((clip.SourceOut - clip.SourceIn).Ticks, s, ReferenceTimelineLayout.GetEffectiveSpeed(project, clip)) || (decimal)clip.Start.Ticks + ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks > long.MaxValue)
                throw new ArgumentException("클립 구간 또는 참조가 유효하지 않습니다.");
        }
        foreach (var group in project.Clips.GroupBy(c => c.TrackId))
        {
            decimal end = 0;
            foreach (var clip in group.OrderBy(c => c.Start))
            {
                if (clip.Start.Ticks < end) throw new ArgumentException("같은 트랙의 클립은 서로 겹칠 수 없습니다.");
                end = (decimal)clip.Start.Ticks + ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
            }
        }
        ValidateLayers(project);
        ValidateEffects(project);
        _ = project.CanvasBounds;
        _ = ReferenceTimelineLayout.GetDuration(project);
    }

    // 출력 한 프레임에 필요한 원본 길이를 정수 틱 오차 범위에서 확인한다.
    private static bool HasFrame(long ticks, VideoProjectSettings settings, double? effectiveSpeed = null)
    {
        var speed = effectiveSpeed ?? settings.PlaybackSpeed;
        var approximate = (double)TimeSpan.TicksPerSecond * settings.FrameRateDenominator / settings.FrameRateNumerator * speed;
        if (!double.IsFinite(approximate) || approximate > long.MaxValue) return false;
        if (approximate < 1) return ticks >= 1;
        var minimum = decimal.Floor((decimal)TimeSpan.TicksPerSecond * settings.FrameRateDenominator / settings.FrameRateNumerator * (decimal)speed);
        return ticks >= Math.Max(1, minimum);
    }

    // 식별자에 해당하는 클립의 출력 시작을 반환한다.
    public TimeSpan GetClipStart(Guid id) => ReferenceTimelineLayout.GetClipStart(project, FindClip(id));
    // 식별자에 해당하는 클립의 출력 끝을 반환한다.
    public TimeSpan GetClipEnd(Guid id) => ReferenceTimelineLayout.GetClipEnd(project, FindClip(id));
    // 필수 클립 참조가 존재하는지 확인한다.
    private VideoTimelineClip FindClip(Guid id) => project.Clips.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentException("클립을 찾을 수 없습니다.", nameof(id));
    // 타임라인 위치를 클립 내부의 원본 시간으로 변환한다.
    public TimeSpan GetSourceTime(Guid id, TimeSpan timelineTime)
    {
        return ReferenceTimelineLayout.GetSourceTime(project, FindClip(id), timelineTime);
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
        var start = ReferenceTimelineInsertion.FindStart(project, trackId, duration, at);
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

    // 재생 선에 스냅한 분할은 전달받은 시각을 보존하고 일반 분할은 기존 프레임 정렬을 유지한다.
    public bool Split(TimeSpan time, Guid? selectedClipId, bool preserveTime)
    {
        var clip = selectedClipId.HasValue ? project.Clips.FirstOrDefault(c => c.Id == selectedClipId) : ReferenceTimelineLayout.GetActiveClips(project, time).FirstOrDefault();
        if (clip is null) return false;
        var target = Position(time, quantize: !preserveTime);
        var baseOffset = (decimal)target.Ticks - clip.Start.Ticks;
        if (baseOffset <= 0 || baseOffset >= ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks) return false;
        var offset = checked((long)decimal.Round(baseOffset * (decimal)clip.PlaybackSpeed));
        var length = (clip.SourceOut - clip.SourceIn).Ticks;
        if (offset <= 0 || offset >= length || !HasFrame(offset, project.Settings, ReferenceTimelineLayout.GetEffectiveSpeed(project, clip)) || !HasFrame(length - offset, project.Settings, ReferenceTimelineLayout.GetEffectiveSpeed(project, clip))) return false;
        var split = clip.SourceIn + TimeSpan.FromTicks(offset);
        var clips = project.Clips.ToList();
        var index = clips.IndexOf(clip);
        clips[index] = clip with { SourceOut = split };
        var right = clip with { Id = Guid.NewGuid(), SourceIn = split,
            Start = clip.Start + ReferenceTimelineLayout.GetClipBaseDuration(clips[index]) };
        clips.Insert(index + 1, right);
        // 두 조각의 틱 반올림 합이 원래 길이와 다르면 뒤쪽 간격도 같은 한 틱만 보정한다.
        var oldEnd = (decimal)clip.Start.Ticks + ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
        var roundingDelta = (decimal)right.Start.Ticks + ReferenceTimelineLayout.GetClipBaseDuration(right).Ticks - oldEnd;
        if (roundingDelta != 0)
            for (var i = 0; i < clips.Count; i++)
                if (clips[i].Id != right.Id && clips[i].TrackId == clip.TrackId && clips[i].Start.Ticks >= oldEnd)
                {
                    var ticks = clips[i].Start.Ticks + roundingDelta;
                    if (ticks > long.MaxValue) throw new ArgumentException("분할 후 배치 시간이 범위를 벗어납니다.");
                    clips[i] = clips[i] with { Start = TimeSpan.FromTicks((long)ticks) };
                }
        return Commit(Copy(clips: clips));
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

    // 시작 트림만큼 절대 시작을 이동하고 이웃 위치를 보존한다.
    public bool Trim(Guid clipId, TimeSpan sourceIn, TimeSpan sourceOut, TimeSpan sourceDuration)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        if (sourceIn < TimeSpan.Zero || sourceOut > sourceDuration || sourceOut <= sourceIn || !HasFrame((sourceOut - sourceIn).Ticks, project.Settings, ReferenceTimelineLayout.GetEffectiveSpeed(project, clip)))
            throw new ArgumentException("트림 구간은 원본 범위 내에서 출력 한 프레임 이상이어야 합니다.");
        var start = (decimal)clip.Start.Ticks + ReferenceTimelineLayout.OutputTime((decimal)sourceIn.Ticks - clip.SourceIn.Ticks, clip.PlaybackSpeed).Ticks;
        if (start < 0 || start > long.MaxValue) throw new ArgumentException("트림 시작이 시간 범위를 벗어납니다.");
        return Commit(Copy(clips: project.Clips.Select(c => c.Id == clipId ? c with { SourceIn = sourceIn, SourceOut = sourceOut, Start = TimeSpan.FromTicks((long)start) } : c).ToArray()));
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
    // 원하는 출력 길이에서 클립 배속을 역산하고 기존 후속 이동·이력 규칙을 적용한다.
    public bool SetClipDuration(Guid clipId, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
            throw new ArgumentException("목표 길이는 표현 가능한 0보다 큰 초 단위 값이어야 합니다.", nameof(seconds));
        var clip = FindClip(clipId);
        if (Math.Abs(ReferenceTimelineLayout.GetClipDuration(project, clip).TotalSeconds - seconds) < .0000001) return false;
        return SetClipPlaybackSpeed(clipId, (clip.SourceOut - clip.SourceIn).TotalSeconds / seconds / project.Settings.PlaybackSpeed);
    }

    // 선택 클립의 배속을 바꾸고 같은 트랙의 뒤쪽 간격을 유지하여 이동한다.
    public bool SetClipPlaybackSpeed(Guid clipId, double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("배속은 유한한 양수여야 합니다.", nameof(speed));
        var clip = FindClip(clipId);
        if (clip.PlaybackSpeed == speed) return false;
        var changed = clip with { PlaybackSpeed = speed };
        _ = ReferenceTimelineLayout.GetEffectiveSpeed(project, changed);
        var oldDuration = ReferenceTimelineLayout.GetClipBaseDuration(clip);
        var delta = (decimal)ReferenceTimelineLayout.GetClipBaseDuration(changed).Ticks - oldDuration.Ticks;
        var oldEnd = (decimal)clip.Start.Ticks + oldDuration.Ticks;
        var clips = project.Clips.Select(item =>
        {
            if (item.Id == clipId) return changed;
            if (item.TrackId != clip.TrackId || item.Start.Ticks < oldEnd) return item;
            var ticks = item.Start.Ticks + delta;
            if (ticks < 0 || ticks > long.MaxValue) throw new ArgumentException("배속 변경 후 배치 시간이 범위를 벗어납니다.");
            return item with { Start = TimeSpan.FromTicks((long)ticks) };
        }).ToArray();
        return Commit(Copy(clips: clips));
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
    // 화면 확대와 이동 상태만 변경하고 편집 이력에서 분리한다.
    public void SetCompositionView(VideoCompositionView view)
    {
        var next = Copy(view: view);
        Validate(next);
        project = next;
    }
    // 타임라인 탐색과 배율을 화면 배율 및 편집 이력에서 분리한다.
    public void SetViewState(TimeSpan playhead, double pixelsPerSecond)
    {
        var next = Copy(playhead: playhead < TimeSpan.Zero ? TimeSpan.Zero : playhead > Duration ? Duration : playhead, pixelsPerSecond: pixelsPerSecond);
        Validate(next);
        project = next;
    }
    // 현재 표시 상태를 유지하며 이전 편집으로 되돌린다.
    public bool Undo() => Restore(undo, redo);
    // 현재 표시 상태를 유지하며 취소한 편집을 다시 적용한다.
    public bool Redo() => Restore(redo, undo);
    // 편집 스냅샷을 복원하며 별도의 표시 상태를 유지한다.
    private bool Restore(Stack<HistoryEntry> from, Stack<HistoryEntry> to)
    {
        if (from.Count == 0) return false;
        to.Push(new(CurrentHistoryId, project));
        var entry = from.Pop();
        var state = entry.Project;
        project = Copy(clips: state.Clips, tracks: state.Tracks, placements: state.Placements, settings: state.Settings, effects: state.Effects, effectTracks: state.EffectTracks,
            backgroundColor: state.BackgroundColor, retainedCanvasBounds: state.RetainedCanvasBounds, restoreBounds: true, layerOrder: state.LayerOrder);
        CurrentHistoryId = entry.Id;
        SetViewState(project.Playhead, project.PixelsPerSecond);
        return true;
    }
    // 변경된 스냅샷을 검증한 뒤에만 실행 취소 이력을 추가한다.
    private bool Commit(VideoTimelineProject next)
    {
        Validate(next);
        if (project.Settings == next.Settings && project.Clips.SequenceEqual(next.Clips) && project.Tracks.SequenceEqual(next.Tracks) && project.Placements.SequenceEqual(next.Placements) &&
            project.Effects.SequenceEqual(next.Effects) && project.EffectTracks.SequenceEqual(next.EffectTracks) &&
            project.BackgroundColor == next.BackgroundColor && project.RetainedCanvasBounds == next.RetainedCanvasBounds && project.LayerOrder.SequenceEqual(next.LayerOrder)) return false;
        undo.Push(new(CurrentHistoryId, project));
        redo.Clear();
        project = next;
        CurrentHistoryId = Interlocked.Increment(ref nextHistoryId);
        SetViewState(project.Playhead, project.PixelsPerSecond);
        return true;
    }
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
    // 기존 경계를 보존하고 일반 이동만 프레임에 맞추며 명시적인 정확한 분할 시각은 유지한다.
    private TimeSpan Position(TimeSpan time, bool quantize = true)
    {
        if (time <= TimeSpan.Zero) return TimeSpan.Zero;
        if (time == TimeSpan.MaxValue) return project.RawDuration;
        foreach (var clip in project.Clips)
        {
            if (ReferenceTimelineLayout.GetClipStart(project, clip) == time) return clip.Start;
            if (ReferenceTimelineLayout.GetClipEnd(project, clip) == time) return clip.Start + ReferenceTimelineLayout.GetClipBaseDuration(clip);
        }
        try
        {
            var s = project.Settings;
            var scale = (decimal)TimeSpan.TicksPerSecond * s.FrameRateDenominator * (decimal)s.PlaybackSpeed;
            var ticks = (decimal)time.Ticks * (decimal)s.PlaybackSpeed;
            if (!quantize) return TimeSpan.FromTicks(checked((long)decimal.Round(ticks)));
            return TimeSpan.FromTicks(checked((long)decimal.Round(decimal.Round(ticks * s.FrameRateNumerator / scale) * scale / s.FrameRateNumerator)));
        }
        catch (Exception ex) when (ex is OverflowException or DivideByZeroException)
        { throw new ArgumentException("배치 시간이 표현 가능한 범위를 벗어납니다.", ex); }
    }
}
