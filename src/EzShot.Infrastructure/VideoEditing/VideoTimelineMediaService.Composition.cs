using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    // 내보내기와 같은 출력 시간축의 혼합 오디오를 재사용해 배속 중복 처리를 방지한다.
    public Task<string?> EnsurePlaybackAudioAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CancellationToken cancellationToken = default) =>
        EnsureCompositionAudioAsync(project, assets, cancellationToken);

    // 원본 파일 버전을 포함한 실제 혼합 오디오 계약을 준비된 재생본과 비교합니다.
    public static string GetPlaybackAudioKey(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets)
    {
        project = VideoPreviewCanonicalizer.Normalize(project, audio: true);
        var audible = GetAudibleCompositionClips(project, assets);
        return audible.Length == 0 ? "silent" : BuildCompositionAudioKey(project, assets, audible);
    }

    // Rust가 혼합 오디오를 렌더링하고 원본이 유지된 완성 파일만 캐시에 게시합니다.
    public async Task<string?> EnsureCompositionAudioAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CancellationToken cancellationToken = default)
    {
        VideoTimelineEditor.Validate(project);
        project = VideoPreviewCanonicalizer.Normalize(project, audio: true);
        var duration = VideoTimelineLayout.GetDuration(project);
        var audible = GetAudibleCompositionClips(project, assets);
        if (audible.Length == 0) return null;
        var key = BuildCompositionAudioKey(project, assets, audible);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var job = _previewCache.Begin(NativePreviewCacheKind.Audio, key, duration.TotalSeconds);
            if (job.PendingPath is not { } pending) return job.TargetPath;
            var clips = audible.Select(clip => new NativeAudioClip(
                assets[clip.AssetId].AudioKind == VideoAudioKind.Sidecar ? assets[clip.AssetId].AudioPath! : assets[clip.AssetId].VideoPath,
                clip.SourceIn.Ticks, clip.SourceOut.Ticks,
                assets[clip.AssetId].AudioKind == VideoAudioKind.Sidecar ? assets[clip.AssetId].AudioOffset.Ticks : 0,
                VideoTimelineLayout.GetClipStart(project, clip).Ticks, VideoTimelineLayout.GetClipEnd(project, clip).Ticks,
                VideoTimelineLayout.GetEffectiveSpeed(project, clip))).ToArray();
            await _renderAudio(clips, duration.Ticks, pending, cancellationToken).ConfigureAwait(false);
            job.ValidateAudio();
            if (key != BuildCompositionAudioKey(project, assets, audible)) throw new IOException("혼합 오디오를 만드는 동안 원본 파일이 변경되었습니다.");
            job.Publish(cancellationToken);
            return job.TargetPath;
        }
        finally { _previewGate.Release(); }
    }

    // 원본 오디오와 트랙 음소거를 확인하여 실제 합산 대상만 선택한다.
    private static VideoTimelineClip[] GetAudibleCompositionClips(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets)
    {
        var muted = project.Tracks.Where(track => track.IsMuted).Select(track => track.Id).ToHashSet();
        return VideoPreviewCanonicalizer.Normalize(project, audio: true).Clips
            .Where(clip => !muted.Contains(clip.TrackId) && assets[clip.AssetId].AudioKind != VideoAudioKind.None).ToArray();
    }

    // 클립과 원본의 순서를 보존한 DTO를 Rust 혼합 오디오 키 계산에 넘깁니다.
    internal static string BuildCompositionAudioKey(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        IReadOnlyList<VideoTimelineClip>? audible = null)
    {
        audible ??= GetAudibleCompositionClips(project, assets);
        var clips = audible.Select(clip => new NativePreviewKeyClip(PreviewKeyAsset(assets[clip.AssetId]),
            clip.Start.Ticks, clip.SourceIn.Ticks, clip.SourceOut.Ticks, clip.PlaybackSpeed)).ToArray();
        return NativePreviewDiskCache.AudioKey(VideoTimelineLayout.GetDuration(project).Ticks, project.Settings.PlaybackSpeed, clips);
    }
}
