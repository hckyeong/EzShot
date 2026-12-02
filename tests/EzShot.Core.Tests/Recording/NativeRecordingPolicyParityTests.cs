using EzShot.Core.Capture;
using EzShot.Core.Recording;
using Old = EzShot.Core.Tests.Reference.RecordingPolicy;

namespace EzShot.Core.Tests.Recording;

public sealed class NativeRecordingPolicyParityTests
{
    // 이전 C# 기준과 Rust 연결 결과 또는 예외 종류·인수·문구를 비교합니다.
    private static void Same<T>(Func<T> expected, Func<T> actual)
    {
        T? left = default, right = default;
        var leftError = Record.Exception(() => left = expected());
        var rightError = Record.Exception(() => right = actual());
        Assert.Equal(leftError?.GetType(), rightError?.GetType());
        if (leftError is not null)
        {
            Assert.Equal((leftError as ArgumentException)?.ParamName, (rightError as ArgumentException)?.ParamName);
            Assert.Equal(leftError.Message, rightError!.Message);
        }
        else Assert.Equal(left, right);
    }

    // 모든 후보·제외 조합과 미지원 값 및 빈 집합의 동작을 보존합니다.
    [Fact]
    public void CandidateAndSupportedSetsMatchReference()
    {
        for (var mask = 0; mask < 16; mask++)
        {
            var set = Enumerable.Range(0, 4).Where(value => (mask & (1 << value)) != 0)
                .Select(value => (RealtimeRecordingEncoderKind)value).ToHashSet();
            set.Add((RealtimeRecordingEncoderKind)123);
            foreach (int? preferred in new int?[] { null, -1, 0, 1, 2, 3, int.MaxValue })
            {
                var value = (RealtimeRecordingEncoderKind?)preferred;
                Assert.Equal(Old.RecordingEncoderSelectionPolicy.GetCandidates(value, set), RecordingEncoderSelectionPolicy.GetCandidates(value, set));
            }
            foreach (var hardware in new[] { false, true })
                Same(() => Old.RealtimeRecordingProfilePolicy.CreateOptions(new(0, 0, 1919, 1079), 60, RecordingQualityProfile.Game, set, hardware),
                    () => RealtimeRecordingProfilePolicy.CreateOptions(new(0, 0, 1919, 1079), 60, RecordingQualityProfile.Game, set, hardware));
            Same(() => Old.RealtimeRecordingProfilePolicy.CreateOptions(default, 0, 0, set, false),
                () => RealtimeRecordingProfilePolicy.CreateOptions(default, 0, 0, set, false));
        }
        Same(() => Old.RealtimeRecordingProfilePolicy.CreateOptions(default, 0, 0, null!, false),
            () => RealtimeRecordingProfilePolicy.CreateOptions(default, 0, 0, null!, false));
        var result = RecordingEncoderSelectionPolicy.GetCandidates();
        Assert.Throws<NotSupportedException>(() => ((IList<RealtimeRecordingEncoderKind>)result)[0] = RealtimeRecordingEncoderKind.MediaFoundationH264);
    }

    // 품질별 반올림·상하한·알 수 없는 프로필·검증 순서와 극단 FPS를 비교합니다.
    [Fact]
    public void ProfilesAndBitratesMatchReference()
    {
        var random = new Random(143175);
        for (var i = 0; i < 2500; i++)
        {
            var rect = new ScreenRect(-500, 20, random.Next(1, 32769), random.Next(1, 32769));
            var fps = random.Next(1, 241);
            var profile = (RecordingQualityProfile)random.Next(-1, 5);
            var encoder = (RealtimeRecordingEncoderKind)random.Next(0, 4);
            Same(() => Old.RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, fps, profile, encoder),
                () => RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, fps, profile, encoder));
            Same(() => Old.RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, fps),
                () => RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, fps));
            Same(() => Old.RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(rect.Width, rect.Height, fps),
                () => RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(rect.Width, rect.Height, fps));
        }
        foreach (var width in new[] { int.MinValue, 0, 1, 1920, int.MaxValue })
        foreach (var fps in new[] { -1, 0, 1, 60, int.MaxValue })
        foreach (var encoder in new[] { -1, 0, 3, 4 })
        {
            var rect = new ScreenRect(0, 0, width, width);
            Same(() => Old.RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, fps, 0, (RealtimeRecordingEncoderKind)encoder),
                () => RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, fps, 0, (RealtimeRecordingEncoderKind)encoder));
        }
    }

    // MP4 짝수 크기와 GIF 홀수 크기·반올림·팔레트 및 오류 우선순위를 비교합니다.
    [Fact]
    public void SaveQualityAndIndividualSettingsMatchReference()
    {
        var random = new Random(812953);
        for (var i = 0; i < 3000; i++)
        {
            var rect = new ScreenRect(0, 0, random.Next(-1, 20001), random.Next(-1, 20001));
            var scale = (RecordingResolutionScale)random.Next(-1, 4);
            var requested = random.Next(-1, 241);
            var source = random.Next(-1, 241);
            var bitrate = random.Next(-1, 200_000_001);
            var palette = random.Next(0, 259);
            Same(() => Old.RecordingSaveQualityFactory.CreateMp4Quality(rect, scale, requested, source, bitrate, true),
                () => RecordingSaveQualityFactory.CreateMp4Quality(rect, scale, requested, source, bitrate, true));
            Same(() => Old.RecordingSaveQualityFactory.CreateGifQuality(rect, scale, requested, source, palette),
                () => RecordingSaveQualityFactory.CreateGifQuality(rect, scale, requested, source, palette));
            Same(() => Old.RecordingSaveQualityFactory.ClampOutputFps(requested, source),
                () => RecordingSaveQualityFactory.ClampOutputFps(requested, source));
            Same(() => Old.RecordingSaveQualityFactory.ClampBitrate(bitrate), () => RecordingSaveQualityFactory.ClampBitrate(bitrate));
            Same(() => Old.RecordingSaveQualityFactory.ToScaleFactor(scale), () => RecordingSaveQualityFactory.ToScaleFactor(scale));
        }
        foreach (var width in new[] { -1, 0, 1, 2, 3, 101, int.MaxValue })
        foreach (var scale in new[] { -1, 0, 1, 2, 3 })
        foreach (var fps in new[] { -1, 0, 30 })
        {
            var rect = new ScreenRect(0, 0, width, width);
            Same(() => Old.RecordingSaveQualityFactory.CreateMp4Quality(rect, (RecordingResolutionScale)scale, fps, 0, 0, false),
                () => RecordingSaveQualityFactory.CreateMp4Quality(rect, (RecordingResolutionScale)scale, fps, 0, 0, false));
            Same(() => Old.RecordingSaveQualityFactory.CreateGifQuality(rect, (RecordingResolutionScale)scale, fps, 0, 0),
                () => RecordingSaveQualityFactory.CreateGifQuality(rect, (RecordingResolutionScale)scale, fps, 0, 0));
        }
    }

    // 소수 초와 긴 시간의 예상 바이트 수를 오차 허용 없이 비교합니다.
    [Fact]
    public void SizeEstimatesMatchReferenceExactly()
    {
        var random = new Random(517932);
        for (var i = 0; i < 5000; i++)
        {
            var duration = TimeSpan.FromTicks(i % 2 == 0 ? random.NextInt64(0, long.MaxValue) : random.NextInt64(-1, 60_000_000_000));
            var mp4 = new Mp4Quality(1920, 1080, 60, random.Next(-1, int.MaxValue), random.Next(-1, int.MaxValue), i % 3 != 0);
            var gif = new GifQuality(random.Next(-1, 10001), random.Next(-1, 10001), random.Next(-1, 241),
                (GifPaletteQuality)random.Next(-1, 4), random.Next(-1, 301));
            Same(() => Old.RecordingSizeEstimator.EstimateMp4Bytes(mp4, duration), () => RecordingSizeEstimator.EstimateMp4Bytes(mp4, duration));
            Same(() => Old.RecordingSizeEstimator.EstimateGifBytesRange(gif, duration), () => RecordingSizeEstimator.EstimateGifBytesRange(gif, duration));
        }
        foreach (var ticks in new[] { long.MinValue, -1, 0, 1, 10_000_001, long.MaxValue })
        {
            var duration = TimeSpan.FromTicks(ticks);
            var mp4 = new Mp4Quality(1, 1, 1, int.MaxValue, int.MaxValue, true);
            var gif = new GifQuality(int.MaxValue, int.MaxValue, int.MaxValue, GifPaletteQuality.HighQuality, int.MaxValue);
            Same(() => Old.RecordingSizeEstimator.EstimateMp4Bytes(mp4, duration), () => RecordingSizeEstimator.EstimateMp4Bytes(mp4, duration));
            Same(() => Old.RecordingSizeEstimator.EstimateGifBytesRange(gif, duration), () => RecordingSizeEstimator.EstimateGifBytesRange(gif, duration));
        }
    }

    // 배속 시간의 최소 프레임·반올림·범위 경계와 검증 순서를 비교합니다.
    [Fact]
    public void PlaybackDurationsMatchReference()
    {
        foreach (var speed in new[] { double.NaN, double.NegativeInfinity, -1, 0, double.Epsilon, 0.1, 0.3, 1, 1.37, 10, double.MaxValue, double.PositiveInfinity })
        foreach (var ticks in new[] { long.MinValue, -1, 0, 999_999, 1_000_000, 10_000_005, long.MaxValue })
        foreach (var fps in new[] { -1, 0, 1, 5, 10, 30, int.MaxValue })
        {
            var duration = TimeSpan.FromTicks(ticks);
            Same(() => Old.RecordingPlaybackSpeedPolicy.CalculateOutputDuration(duration, speed, fps),
                () => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(duration, speed, fps));
        }
    }

    // 잘라내기 구간의 범위 보정·역순·최소 길이와 시간 오버플로를 비교합니다.
    [Fact]
    public void TrimRangesMatchReference()
    {
        foreach (var ticks in new[] { long.MinValue, 0, 999_999, 1_000_000, 10_000_000, long.MaxValue })
        foreach (var start in new[] { long.MinValue, 0, 1, 9_999_999, long.MaxValue })
        foreach (var end in new[] { long.MinValue, 0, 1, 10_000_000, long.MaxValue })
        {
            var total = TimeSpan.FromTicks(ticks);
            Same(() => { var r = Old.RecordingTrimRange.Create(TimeSpan.FromTicks(start), TimeSpan.FromTicks(end), total); return (r.Start, r.End, r.TotalDuration, r.IsFullRange); },
                () => { var r = RecordingTrimRange.Create(TimeSpan.FromTicks(start), TimeSpan.FromTicks(end), total); return (r.Start, r.End, r.TotalDuration, r.IsFullRange); });
            Same(() => { var r = Old.RecordingTrimRange.Full(total); return (r.Start, r.End, r.TotalDuration); },
                () => { var r = RecordingTrimRange.Full(total); return (r.Start, r.End, r.TotalDuration); });
        }
    }
}
