namespace EzShot.Core.VideoEditing;

public sealed class VideoTimelineEditor
{
    private VideoTimelineProject project;
    private readonly Stack<VideoTimelineProject> undo = new();
    private readonly Stack<VideoTimelineProject> redo = new();
    public VideoTimelineProject Project => project;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public TimeSpan Duration => TimelineTime(project.Clips.Sum(c => (decimal)(c.SourceOut - c.SourceIn).Ticks));
    public IReadOnlySet<Guid> UsedAssetIds => project.Clips.Concat(undo.SelectMany(p => p.Clips))
        .Concat(redo.SelectMany(p => p.Clips)).Select(c => c.AssetId).ToHashSet();

    // 복구한 프로젝트의 시간과 식별자를 검증한다.
    public VideoTimelineEditor(VideoTimelineProject project)
    {
        Validate(project);
        this.project = project;
    }

    // 프로젝트의 저장 형식과 편집 불변 조건을 검증한다.
    public static void Validate(VideoTimelineProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion != VideoTimelineProject.CurrentSchemaVersion)
            throw new NotSupportedException("지원하지 않는 영상 프로젝트 버전입니다.");
        var s = project.Settings;
        if (project.ProjectId == Guid.Empty || s.Width <= 0 || s.Height <= 0 ||
            s.FrameRateNumerator <= 0 || s.FrameRateDenominator <= 0 ||
            !double.IsFinite(s.PlaybackSpeed) || s.PlaybackSpeed <= 0 ||
            !double.IsFinite(project.PixelsPerSecond) || project.PixelsPerSecond <= 0 || project.Playhead < TimeSpan.Zero)
            throw new ArgumentException("영상 프로젝트 설정이 유효하지 않습니다.");
        if (project.Clips.Any(c => c is null))
            throw new ArgumentException("빈 클립 항목은 사용할 수 없습니다.");
        if (project.Clips.Select(c => c.Id).Distinct().Count() != project.Clips.Count)
            throw new ArgumentException("클립 식별자가 중복됩니다.");
        foreach (var clip in project.Clips)
        {
            if (clip.Id == Guid.Empty || clip.AssetId == Guid.Empty || clip.SourceIn < TimeSpan.Zero ||
                clip.SourceOut <= clip.SourceIn || !HasFrame((clip.SourceOut - clip.SourceIn).Ticks, s))
                throw new ArgumentException("클립 원본 구간이 유효하지 않습니다.");
        }
        CalculateTimelineTicks(project.Clips.Sum(c => (decimal)(c.SourceOut - c.SourceIn).Ticks), s.PlaybackSpeed);
    }

    // 출력 한 프레임에 필요한 원본 길이를 정수 틱 오차 범위에서 확인한다.
    private static bool HasFrame(long ticks, VideoProjectSettings settings)
    {
        var approximate = (double)TimeSpan.TicksPerSecond * settings.FrameRateDenominator /
            settings.FrameRateNumerator * settings.PlaybackSpeed;
        if (!double.IsFinite(approximate) || approximate > long.MaxValue) return false;
        if (approximate < 1) return ticks >= 1;
        var minimum = decimal.Floor((decimal)TimeSpan.TicksPerSecond * settings.FrameRateDenominator /
            settings.FrameRateNumerator * (decimal)settings.PlaybackSpeed);
        return ticks >= Math.Max(1, minimum);
    }

    // 배속 제한 대신 실제 출력 길이의 표현 가능성을 검증한다.
    private static long CalculateTimelineTicks(decimal sourceTicks, double speed)
    {
        if (sourceTicks == 0) return 0;
        var approximate = (double)sourceTicks / speed;
        if (!double.IsFinite(approximate) || approximate > long.MaxValue)
            throw new ArgumentException("배속 적용 길이가 표현 가능한 시간 범위를 벗어납니다.");
        try
        {
            return checked((long)decimal.Round(sourceTicks / (decimal)speed));
        }
        catch (Exception ex) when (ex is OverflowException or DivideByZeroException)
        {
            throw new ArgumentException("배속 적용 길이가 표현 가능한 시간 범위를 벗어납니다.", ex);
        }
    }

    // 누적 원본 틱에서 타임라인 시간을 한 번만 반올림한다.
    private TimeSpan TimelineTime(decimal sourceTicks) => TimeSpan.FromTicks(
        CalculateTimelineTicks(sourceTicks, project.Settings.PlaybackSpeed));

    // 클립 시작 위치를 누적 원본 길이에서 계산한다.
    public TimeSpan GetClipStart(Guid id)
    {
        decimal ticks = 0;
        foreach (var clip in project.Clips)
        {
            if (clip.Id == id) return TimelineTime(ticks);
            ticks += (clip.SourceOut - clip.SourceIn).Ticks;
        }
        throw new ArgumentException("클립을 찾을 수 없습니다.", nameof(id));
    }

    // 타임라인 위치를 클립 내부의 원본 시간으로 변환한다.
    public TimeSpan GetSourceTime(Guid id, TimeSpan timelineTime)
    {
        var clip = project.Clips.First(c => c.Id == id);
        var localTicks = (decimal)timelineTime.Ticks - GetClipStart(id).Ticks;
        if (localTicks <= 0) return clip.SourceIn;
        if (localTicks >= (clip.SourceOut - clip.SourceIn).Ticks / (decimal)project.Settings.PlaybackSpeed) return clip.SourceOut;
        var ticks = clip.SourceIn.Ticks + decimal.Round(localTicks * (decimal)project.Settings.PlaybackSpeed);
        return TimeSpan.FromTicks((long)Math.Clamp(ticks, clip.SourceIn.Ticks, clip.SourceOut.Ticks));
    }

    // 새 클립을 삽입하고 겹치는 기존 클립을 분할한다.
    public bool Insert(Guid assetId, TimeSpan sourceDuration, TimeSpan atTimelineTime)
    {
        if (assetId == Guid.Empty || sourceDuration <= TimeSpan.Zero || !HasFrame(sourceDuration.Ticks, project.Settings))
            throw new ArgumentException("삽입할 원본이 유효하지 않습니다.");
        var clips = project.Clips.ToList();
        var index = SplitAt(clips, atTimelineTime);
        clips.Insert(index, new(Guid.NewGuid(), assetId, TimeSpan.Zero, sourceDuration));
        return Commit(clips, project.Settings);
    }

    // 지정한 위치에서 한 클립을 분할하며 기존 경계에서는 아무것도 바꾸지 않는다.
    public bool Split(TimeSpan time)
    {
        var clips = project.Clips.ToList();
        SplitAt(clips, time);
        return Commit(clips, project.Settings);
    }

    // 제거 전 좌표의 이동 목표를 보정한 뒤 클립을 다시 삽입한다.
    public bool Move(Guid clipId, TimeSpan targetTimeBeforeRemoval)
    {
        var clips = project.Clips.ToList();
        var index = clips.FindIndex(c => c.Id == clipId);
        if (index < 0) return false;
        var start = GetClipStart(clipId);
        var clip = clips[index];
        var end = TimelineTime(clips.Take(index + 1).Sum(c => (decimal)(c.SourceOut - c.SourceIn).Ticks));
        if (targetTimeBeforeRemoval >= start && targetTimeBeforeRemoval <= end) return false;
        clips.RemoveAt(index);
        var target = targetTimeBeforeRemoval > end ? targetTimeBeforeRemoval - (end - start) : targetTimeBeforeRemoval;
        clips.Insert(SplitAt(clips, target), clip);
        return Commit(clips, project.Settings);
    }

    // 원본 범위 내의 클립 끝점을 조정하고 뒤쪽 클립을 연속 배치한다.
    public bool Trim(Guid clipId, TimeSpan sourceIn, TimeSpan sourceOut, TimeSpan sourceDuration)
    {
        if (sourceIn < TimeSpan.Zero || sourceOut > sourceDuration || sourceOut <= sourceIn ||
            !HasFrame((sourceOut - sourceIn).Ticks, project.Settings))
            throw new ArgumentException("트림 구간은 원본 범위 내에서 출력 한 프레임 이상이어야 합니다.");
        var clips = project.Clips.ToList();
        var index = clips.FindIndex(c => c.Id == clipId);
        if (index < 0) return false;
        clips[index] = clips[index] with { SourceIn = sourceIn, SourceOut = sourceOut };
        return Commit(clips, project.Settings);
    }

    // 클립만 제거하고 참조 원본은 실행 취소 이력에 보존한다.
    public bool Remove(Guid id) => Commit(project.Clips.Where(c => c.Id != id).ToList(), project.Settings);

    // 출력 설정 변경을 편집 명령 한 번으로 기록한다.
    public bool SetSettings(VideoProjectSettings settings) => Commit(project.Clips.ToList(), settings);

    // 탐색과 확대 상태만 갱신하여 편집 이력과 분리한다.
    public void SetViewState(TimeSpan playhead, double pixelsPerSecond)
    {
        var next = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings,
            project.Clips, playhead < TimeSpan.Zero ? TimeSpan.Zero : playhead > Duration ? Duration : playhead, pixelsPerSecond);
        Validate(next);
        project = next;
    }

    // 현재 표시 상태를 유지하면서 이전 편집 내용을 복원한다.
    public bool Undo() => Restore(undo, redo);

    // 현재 표시 상태를 유지하면서 취소한 편집 내용을 다시 적용한다.
    public bool Redo() => Restore(redo, undo);

    // 표시 상태와 독립적인 편집 스냅샷을 두 이력 사이에서 이동한다.
    private bool Restore(Stack<VideoTimelineProject> from, Stack<VideoTimelineProject> to)
    {
        if (from.Count == 0) return false;
        to.Push(project);
        var state = from.Pop();
        project = new(project.ProjectId, project.SchemaVersion, state.Settings, state.Clips, project.Playhead, project.PixelsPerSecond);
        SetViewState(project.Playhead, project.PixelsPerSecond);
        return true;
    }

    // 실질적인 편집 변경만 검증하고 실행 취소 이력에 추가한다.
    private bool Commit(List<VideoTimelineClip> clips, VideoProjectSettings settings)
    {
        if (project.Settings == settings && project.Clips.SequenceEqual(clips)) return false;
        var next = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, settings, clips, project.Playhead, project.PixelsPerSecond);
        Validate(next);
        undo.Push(project);
        redo.Clear();
        project = next;
        SetViewState(project.Playhead, project.PixelsPerSecond);
        return true;
    }

    // 절대 원본 프레임 위치로 분할해 반복 편집의 반올림 누적을 방지한다.
    private int SplitAt(List<VideoTimelineClip> clips, TimeSpan time)
    {
        if (time <= TimeSpan.Zero) return 0;
        decimal accumulated = 0;
        for (var i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            var length = (clip.SourceOut - clip.SourceIn).Ticks;
            var start = TimelineTime(accumulated);
            var end = TimelineTime(accumulated + length);
            if (time == start) return i;
            if (time < end)
            {
                var s = project.Settings;
                var frameTicks = (decimal)TimeSpan.TicksPerSecond * s.FrameRateDenominator / s.FrameRateNumerator * (decimal)s.PlaybackSpeed;
                var source = clip.SourceIn.Ticks + time.Ticks * (decimal)s.PlaybackSpeed - accumulated;
                var split = checked((long)decimal.Round(decimal.Round(source / frameTicks) * frameTicks));
                if (!HasFrame(split - clip.SourceIn.Ticks, s)) return i;
                if (!HasFrame(clip.SourceOut.Ticks - split, s)) return i + 1;
                clips[i] = clip with { SourceOut = TimeSpan.FromTicks(split) };
                clips.Insert(i + 1, clip with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromTicks(split) });
                return i + 1;
            }
            accumulated += length;
        }
        return clips.Count;
    }
}
