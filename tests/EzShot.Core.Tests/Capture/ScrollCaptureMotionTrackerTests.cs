using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScrollCaptureMotionTrackerTests
{
    // 본문 색상의 작은 렌더 차이가 있어도 글자 경계가 유일하면 실제 이동을 유지합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Small_Rendering_Color_Differences_Preserve_Text_Motion(int delta)
    {
        var first = ScrollCaptureMotionSamples.Web(0, 0);
        var current = ScrollCaptureMotionSamples.Web(17, 1);
        var pixels = current.Bgra32Pixels.ToArray();
        for (var i = 0; i < pixels.Length; i += 4)
        for (var channel = 0; channel < 3; channel++) pixels[i + channel] = (byte)Math.Min(255, pixels[i + channel] + delta);
        var motion = new ScrollCaptureMotionTracker().Analyze(first,
            ScrollCaptureFrame.FromOwnedBgra32Pixels(current.Width, current.Height, pixels));
        Assert.True(motion.Evidence.Kind == ScrollCaptureMotionKind.Moved, motion.Evidence.ToString());
        Assert.Equal(17, motion.Evidence.Displacement);
    }

    // 색상 변화와 위치 변화가 경쟁하는 단순 램프는 더 낮은 평균 오차만으로 오연결하지 않습니다.
    [Fact]
    public void Color_Ramp_With_Competing_NonExact_Candidates_Is_Ambiguous()
    {
        var frames = new ScrollCaptureFrame[2];
        for (var frame = 0; frame < 2; frame++)
        {
            var pixels = new byte[384 * 1271 * 4];
            for (var y = 0; y < 1271; y++)
            for (var x = 0; x < 384; x++)
            {
                var row = y + frame * 17;
                var index = (y * 384 + x) * 4;
                pixels[index] = (byte)Math.Min(255, row % 128 + frame);
                pixels[index + 1] = (byte)(row / 128 + frame);
                pixels[index + 2] = (byte)(x / 48 + frame);
                pixels[index + 3] = 255;
            }
            frames[frame] = ScrollCaptureFrame.FromOwnedBgra32Pixels(384, 1271, pixels);
        }
        var motion = new ScrollCaptureMotionTracker().Analyze(frames[0], frames[1]);
        Assert.True(motion.Evidence.Kind == ScrollCaptureMotionKind.Unknown, motion.Evidence.ToString());
    }

    // 기존 고정 가로 표본 사이의 본문은 누락되지만 정보 구간 검색은 실제 이동을 복구합니다.
    [Fact]
    public void Body_Between_Legacy_Sample_Columns_Reproduces_Missing_Short_Move()
    {
        var frames = new[] { ScrollCaptureMotionSamples.Web(0, 0), ScrollCaptureMotionSamples.Web(17, 1) };
        for (var i = 0; i < frames.Length; i++)
        {
            var pixels = frames[i].Bgra32Pixels.ToArray();
            for (var y = 0; y < 1271; y++) pixels.AsSpan((y * 2560 + 1250) * 4, 60 * 4).Fill(255);
            frames[i] = ScrollCaptureFrame.FromOwnedBgra32Pixels(2560, 1271, pixels);
        }
        Assert.False(ScrollCaptureRegionMatcher.Match(frames[0], frames[1], 127).IsMatch);
        var motion = new ScrollCaptureMotionTracker().Analyze(frames[0], frames[1]);
        Assert.Equal(ScrollCaptureMotionKind.Moved, motion.Evidence.Kind);
        Assert.Equal(17, motion.Evidence.Displacement);
    }

    // 실제 로그 크기의 희소 본문에서 1행부터 마지막 짧은 이동까지 정확히 측정합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(267)]
    public void Sparse_Body_With_Animation_And_Fixed_Panels_Has_Exact_Motion(int displacement)
    {
        var first = ScrollCaptureMotionSamples.Web(0, 0);
        var current = ScrollCaptureMotionSamples.Web(displacement, 1);
        var tracker = new ScrollCaptureMotionTracker();
        var motion = tracker.Analyze(first, current);
        Assert.True(motion.Evidence.Kind == ScrollCaptureMotionKind.Moved, motion.Evidence.ToString());
        Assert.Equal(displacement, motion.Evidence.Displacement);
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(first);
        var result = composer.AppendVerified(current);
        Assert.True(result.Status == ShareXScrollCaptureAppendStatus.Matched, result.ToString());
        Assert.Equal(displacement, result.AddedRows);
        Assert.Equal(1271 + displacement, composer.Result!.Height);
        var retained = 1271 - result.IgnoreBottomOffset;
        Assert.True(first.Bgra32Pixels.Span[..(retained * 2560 * 4)].SequenceEqual(
            composer.Result.Bgra32Pixels.Span[..(retained * 2560 * 4)]));
        Assert.True(current.Bgra32Pixels.Span[((retained - displacement) * 2560 * 4)..].SequenceEqual(
            composer.Result.Bgra32Pixels.Span[(retained * 2560 * 4)..]));
    }

    // 영상은 계속 바뀌어도 실제 이동했던 본문 구간은 정지를 지지할 수 있습니다.
    [Fact]
    public void Animated_End_Uses_Tracked_Body_And_Does_Not_Append_Zero_Rows()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(ScrollCaptureMotionSamples.Web(0, 0));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, composer.AppendVerified(ScrollCaptureMotionSamples.Web(133, 1)).Status);
        var before = composer.Result;
        var end = composer.AppendVerified(ScrollCaptureMotionSamples.Web(133, 2));
        Assert.True(end.Status == ShareXScrollCaptureAppendStatus.Stationary, end.MotionEvidence?.ToString());
        Assert.Same(before, composer.Result);
        Assert.Equal(2, composer.AcceptedFrameCount);
        Assert.True(end.MotionEvidence!.TrackedRegions >= 4);
        Assert.False(ShareXScrollCaptureComposer.AreIdentical(ScrollCaptureMotionSamples.Web(133, 1), ScrollCaptureMotionSamples.Web(133, 2)));
    }

    // 본문이 사라졌을 때 고정 패널만 일치해도 정상 정지로 바꾸지 않습니다.
    [Fact]
    public void Fixed_Panels_Cannot_Replace_Lost_Body_Evidence()
    {
        var tracker = new ScrollCaptureMotionTracker();
        var previous = ScrollCaptureMotionSamples.Web(133, 1);
        var first = tracker.Analyze(ScrollCaptureMotionSamples.Web(0, 0), previous);
        Assert.Equal(ScrollCaptureMotionKind.Moved, first.Evidence.Kind);
        tracker.Commit(first);
        var lost = tracker.Analyze(previous, ScrollCaptureMotionSamples.Web(133, 2, bodyVisible: false));
        Assert.Equal(ScrollCaptureMotionKind.Unknown, lost.Evidence.Kind);
    }

    // 원시 이동이 맞아도 과거의 잘못된 연결 때문에 누적 대응이 틀리면 합성하지 않습니다.
    [Fact]
    public void Raw_Motion_Is_Separate_From_Corrupted_Accumulation()
    {
        var previous = ScrollCaptureMotionSamples.Web(133, 1);
        var current = ScrollCaptureMotionSamples.Web(150, 2);
        var motion = new ScrollCaptureMotionTracker().Analyze(previous, current);
        Assert.Equal(17, motion.Evidence.Displacement);
        Assert.True(ScrollCaptureMotionTracker.VerifyAccumulated(previous, previous, current, motion, 127, default));
        Assert.False(ScrollCaptureMotionTracker.VerifyAccumulated(ScrollCaptureMotionSamples.Web(140, 1), previous, current, motion, 127, default));
    }

    // 이동 후보의 취소는 누적 원시 기준과 본문 추적 상태를 바꾸지 않습니다.
    [Fact]
    public void Cancellation_Preserves_Composer_And_Can_Resume_The_Same_Move()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(ScrollCaptureMotionSamples.Web(0, 0));
        var before = composer.Result;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var current = ScrollCaptureMotionSamples.Web(17, 1);
        Assert.ThrowsAny<OperationCanceledException>(() => composer.AppendVerified(current, cancellation.Token));
        Assert.Same(before, composer.Result);
        Assert.Equal(1, composer.AcceptedFrameCount);
        Assert.Equal(17, composer.AppendVerified(current).AddedRows);
    }

    // 서로 다른 패널이 이동하거나 본문의 일부만 멈춘 경우 단일 이동과 정지를 강제하지 않습니다.
    [Theory]
    [InlineData(17, 31)]
    [InlineData(0, 17)]
    public void Competing_Panels_Do_Not_Create_A_Join_Or_False_End(int left, int right)
    {
        var tracker = new ScrollCaptureMotionTracker();
        var first = ScrollCaptureSessionRunnerTests.Document(384, 400, 0);
        var previous = ScrollCaptureSessionRunnerTests.Document(384, 400, 40);
        var established = tracker.Analyze(first, previous);
        Assert.Equal(ScrollCaptureMotionKind.Moved, established.Evidence.Kind);
        tracker.Commit(established);
        var a = ScrollCaptureSessionRunnerTests.Document(384, 400, 40 + left).Bgra32Pixels.ToArray();
        var b = ScrollCaptureSessionRunnerTests.Document(384, 400, 40 + right).Bgra32Pixels.Span;
        for (var y = 0; y < 400; y++) b.Slice((y * 384 + 192) * 4, 192 * 4).CopyTo(a.AsSpan((y * 384 + 192) * 4));
        var result = tracker.Analyze(previous, ScrollCaptureFrame.FromOwnedBgra32Pixels(384, 400, a));
        Assert.Equal(ScrollCaptureMotionKind.Unknown, result.Evidence.Kind);
    }

    // 정보 없는 화면이나 완전히 다른 문서는 임의 양수 이동을 만들지 않습니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Blank_Or_Unrelated_Content_Is_Not_A_Movement(bool blank)
    {
        var first = ScrollCaptureSessionRunnerTests.Document(384, 400, 0);
        var current = ScrollCaptureSessionRunnerTests.Document(384, 400, 9000);
        if (blank)
        {
            var pixels = Enumerable.Repeat((byte)255, 384 * 400 * 4).ToArray();
            first = current = ScrollCaptureFrame.FromOwnedBgra32Pixels(384, 400, pixels);
        }
        Assert.Equal(ScrollCaptureMotionKind.Unknown, new ScrollCaptureMotionTracker().Analyze(first, current).Evidence.Kind);
    }

    // 사용자의 긴 누적 상황처럼 20회 이동 뒤 마지막 17행까지 추정 없이 연결하고 정지를 확인합니다.
    [Fact]
    public void Long_Accumulation_Keeps_The_Final_Seventeen_Rows()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(ScrollCaptureMotionSamples.Web(0, 0, 9973));
        for (var index = 1; index <= 21; index++)
        {
            var position = index <= 20 ? index * 267 : 20 * 267 + 17;
            var result = composer.AppendVerified(ScrollCaptureMotionSamples.Web(position, index, 9973));
            Assert.True(result.Status == ShareXScrollCaptureAppendStatus.Matched, $"{index}: {result.MotionEvidence}, {result.AccumulationVerification}");
            Assert.Equal(index <= 20 ? 267 : 17, result.AddedRows);
            Assert.Equal(1271 + position, composer.Result!.Height);
        }
        Assert.Equal(22, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
        var final = composer.Result;
        Assert.Equal(ShareXScrollCaptureAppendStatus.Stationary,
            composer.AppendVerified(ScrollCaptureMotionSamples.Web(20 * 267 + 17, 22, 9973)).Status);
        Assert.Same(final, composer.Result);
    }
}
