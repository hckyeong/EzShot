using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ShareXScrollCaptureComposerTests
{
    // 기준 행 한 픽셀만 달라도 실제 겹침 이동량과 원본 복사 경계를 복원합니다.
    [Fact]
    public void Append_Region_Fallback_Recovers_One_Pixel_Anchor_Change()
    {
        var composer = new ShareXScrollCaptureComposer();
        var first = Frame(1278, 1270, 0);
        var current = ChangedFrame(133, 1009);
        composer.Append(first);
        var result = composer.Append(current);
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
        Assert.Equal(0, result.MatchCount);
        Assert.Equal(1271, result.ComparedRows);
        Assert.NotNull(result.RegionEvidence);
        Assert.Equal(133, result.RegionEvidence.Displacement);
        Assert.Equal(133, result.AddedRows);
        Assert.Equal(1403, result.OutputHeight);
        var expected = first.Bgra32Pixels.Span[..(1143 * 1278 * 4)].ToArray()
            .Concat(current.Bgra32Pixels.Span[(1010 * 1278 * 4)..].ToArray()).ToArray();
        Assert.Equal(expected, composer.Result!.Bgra32Pixels.ToArray());
        Assert.Equal(2, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 기준 밖 한 픽셀 변화는 기존 정확 행 매칭을 계속 사용합니다.
    [Fact]
    public void Append_NonAnchor_Pixel_Change_Preserves_Exact_Match()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        var result = composer.Append(ChangedFrame(133, 500));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
        Assert.True(result.MatchCount > 0);
        Assert.Null(result.RegionEvidence);
        Assert.Equal(133, result.AddedRows);
        Assert.Equal(Frame(1278, 1403, 0).Bgra32Pixels.ToArray(), composer.Result!.Bgra32Pixels.ToArray());
    }

    // 연속 보완과 마지막 짧은 이동도 원본 문서의 행을 빠짐없이 보존합니다.
    [Fact]
    public void Append_Consecutive_Region_Joins_And_Short_Last_Move_Preserve_Pixels()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        foreach (var start in new[] { 133, 266, 283 })
        {
            var before = composer.Result!;
            var displacement = start == 283 ? 17 : 133;
            var sourceStart = 1143 - displacement;
            var current = ChangedFrame(start, sourceStart - 1);
            var result = composer.Append(current);
            Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
            Assert.NotNull(result.RegionEvidence);
            Assert.Equal(start + 1270, result.OutputHeight);
            Assert.Equal(displacement, result.AddedRows);
            var expected = before.Bgra32Pixels.Span[..((before.Height - 127) * 1278 * 4)].ToArray()
                .Concat(current.Bgra32Pixels.Span[(sourceStart * 1278 * 4)..].ToArray()).ToArray();
            Assert.Equal(expected, composer.Result!.Bgra32Pixels.ToArray());
        }
        Assert.Equal(4, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 보완 성공은 다음 정확 연결을 방해하지 않고 정확 연결의 추정 기준만 등록합니다.
    [Fact]
    public void Append_Exact_Join_After_Region_Join_Becomes_The_Estimate_Basis()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, composer.Append(ChangedFrame(133, 1009)).Status);
        var exact = composer.Append(Frame(1278, 1270, 266));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, exact.Status);
        Assert.Null(exact.RegionEvidence);
        Assert.Equal(133, exact.AddedRows);
        var estimate = composer.Append(Frame(1278, 1270, 100_000));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Estimated, estimate.Status);
        Assert.Equal(exact.MatchIndex, estimate.MatchIndex);
        Assert.Null(estimate.RegionEvidence);
    }

    // 정확 연결 이력이 있어도 새로운 실제 겹침을 과거 좌표 추정보다 먼저 사용합니다.
    [Fact]
    public void Append_Region_Join_Precedes_Existing_Best_Guess()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        var exact = composer.Append(Frame(1278, 1270, 133));
        var result = composer.Append(ChangedFrame(150, 1125));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
        Assert.NotNull(result.RegionEvidence);
        Assert.Equal(17, result.AddedRows);
        Assert.Equal(1420, result.OutputHeight);
        Assert.Equal(0, composer.EstimatedJoinCount);
        var estimate = composer.Append(Frame(1278, 1270, 100_000));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Estimated, estimate.Status);
        Assert.Equal(exact.MatchIndex, estimate.MatchIndex);
        Assert.Equal(exact.MatchCount, estimate.MatchCount);
    }

    // 보완만 성공한 이력은 무겹침 화면을 추정 연결할 근거가 되지 않습니다.
    [Fact]
    public void Append_Region_Only_History_Does_Not_Estimate_An_Unrelated_Frame()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, composer.Append(ChangedFrame(133, 1009)).Status);
        var previous = composer.Result;
        var result = composer.Append(Frame(1278, 1270, 100_000));
        Assert.Equal(ShareXScrollCaptureAppendStatus.NoMatch, result.Status);
        Assert.Null(result.RegionEvidence);
        Assert.Same(previous, composer.Result);
        Assert.Equal(2, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 보완 이후 취소와 크기 오류도 확정 결과와 추정 카운트를 변경하지 않습니다.
    [Fact]
    public void Append_Region_History_Preserves_State_On_Cancellation_And_Size_Error()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1278, 1270, 0));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, composer.Append(ChangedFrame(133, 1009)).Status);
        var previous = composer.Result;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => composer.Append(ChangedFrame(266, 1009), cancellation.Token));
        Assert.Throws<ArgumentException>(() => composer.Append(Frame(1277, 1270, 266)));
        Assert.Same(previous, composer.Result);
        Assert.Equal(2, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 기존 일곱 위치 인자 생성과 분해는 별도 증거가 추가되어도 호환됩니다.
    [Fact]
    public void Append_Result_Preserves_Seven_Argument_Construction_And_Deconstruction()
    {
        var result = new ShareXScrollCaptureAppendResult(ShareXScrollCaptureAppendStatus.Matched, 1, 2, 3, 4, 5, 6);
        var (status, count, index, ignored, added, height, compared) = result;
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, status);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, new[] { count, index, ignored, added, height, compared });
        Assert.Null(result.RegionEvidence);
    }

    // 첫 결과는 입력과 별도 배열이며 연속 세 화면은 전체 문서 픽셀과 일치합니다.
    [Fact]
    public void Append_Copies_First_And_Composes_Accumulated_Document()
    {
        var composer = new ShareXScrollCaptureComposer();
        var first = Frame(30, 180, 0);
        Assert.Equal(ShareXScrollCaptureAppendStatus.FirstFrame, composer.Append(first).Status);
        Assert.NotSame(first, composer.Result);
        var second = composer.Append(Frame(30, 180, 17));
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, second.Status);
        Assert.Equal(90, second.MatchCount);
        Assert.Equal(112, second.MatchIndex);
        Assert.Equal(50, second.IgnoreBottomOffset);
        Assert.Equal(17, second.AddedRows);
        var third = composer.Append(Frame(30, 180, 34));
        Assert.Equal(214, third.OutputHeight);
        Assert.Equal(Frame(30, 214, 0).Bgra32Pixels.ToArray(), composer.Result!.Bgra32Pixels.ToArray());
        Assert.Equal(3, composer.AcceptedFrameCount);
    }

    // 고정 하단 길이에 기본 여유 높이를 더한 원본 제외량과 최종 하단 픽셀을 확인합니다.
    [Fact]
    public void Append_Preserves_Automatic_Footer_Crop_And_Current_Footer()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(30, 180, 0, footer: 20));
        var result = composer.Append(Frame(30, 180, 17, footer: 20));
        Assert.Equal(60, result.IgnoreBottomOffset);
        Assert.Equal(102, result.MatchIndex);
        Assert.Equal(197, result.OutputHeight);
        Assert.Equal(Frame(30, 197, 0, footer: 20).Bgra32Pixels.ToArray(), composer.Result!.Bgra32Pixels.ToArray());
    }

    // 매칭이 사라지면 과거 최선 좌표를 그대로 재사용하고 추정 횟수를 기록합니다.
    [Fact]
    public void Append_Reuses_Best_Guess_With_Explicit_Estimated_Status()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(30, 180, 0));
        var matched = composer.Append(Frame(30, 180, 17));
        var previous = composer.Result!;
        var changed = Frame(30, 180, 100_000);
        var estimated = composer.Append(changed);
        Assert.Equal(ShareXScrollCaptureAppendStatus.Estimated, estimated.Status);
        Assert.Equal(matched.MatchCount, estimated.MatchCount);
        Assert.Equal(matched.MatchIndex, estimated.MatchIndex);
        Assert.Equal(matched.IgnoreBottomOffset, estimated.IgnoreBottomOffset);
        Assert.Equal(1, composer.EstimatedJoinCount);
        var expected = previous.Bgra32Pixels.Span[..(147 * 30 * 4)].ToArray()
            .Concat(changed.Bgra32Pixels.Span[(113 * 30 * 4)..].ToArray()).ToArray();
        Assert.Equal(expected, composer.Result!.Bgra32Pixels.ToArray());
    }

    // 근거 없는 첫 이음새와 동일 화면의 비증가 합성은 이전 결과를 보존합니다.
    [Fact]
    public void Append_NoMatch_And_NonGrowing_Join_Leave_State_Unchanged()
    {
        var composer = new ShareXScrollCaptureComposer();
        var frame = Frame(30, 180, 0);
        composer.Append(frame);
        var previous = composer.Result;
        Assert.Equal(ShareXScrollCaptureAppendStatus.NoMatch, composer.Append(Frame(30, 180, 100_000)).Status);
        Assert.Equal(ShareXScrollCaptureAppendStatus.NoMatch, composer.Append(frame).Status);
        Assert.Equal(ShareXScrollCaptureAppendStatus.NoMatch, composer.Append(Frame(30, 180, 200_000)).Status);
        Assert.Same(previous, composer.Result);
        Assert.Equal(1, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 취소와 입력 크기 오류는 결과·최선 좌표·카운트를 모두 바꾸지 않습니다.
    [Fact]
    public void Append_Cancellation_And_Invalid_Dimensions_Preserve_Best_State()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(30, 180, 0));
        var matched = composer.Append(Frame(30, 180, 17));
        var previous = composer.Result;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => composer.Append(Frame(30, 180, 34), cancellation.Token));
        Assert.Throws<ArgumentException>(() => composer.Append(Frame(31, 180, 34)));
        Assert.Same(previous, composer.Result);
        Assert.Equal(2, composer.AcceptedFrameCount);
        var estimated = composer.Append(Frame(30, 180, 100_000));
        Assert.Equal(matched.MatchIndex, estimated.MatchIndex);
        Assert.Equal(ShareXScrollCaptureAppendStatus.Estimated, estimated.Status);
    }

    // 반복 행 탐색 도중 취소해도 첫 결과와 추정 기준이 교체되지 않습니다.
    [Fact]
    public void Append_Cancellation_During_Repeated_Row_Search_Preserves_Result()
    {
        const int height = 60_000;
        var composer = new ShareXScrollCaptureComposer();
        var pixels = new byte[height * 4];
        pixels[24_001 * 4] = 1;
        composer.Append(ScrollCaptureFrame.FromOwnedBgra32Pixels(1, height, pixels));
        var previous = composer.Result;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        Assert.Throws<OperationCanceledException>(() => composer.Append(
            ScrollCaptureFrame.FromOwnedBgra32Pixels(1, height, new byte[height * 4]), cancellation.Token));
        Assert.Same(previous, composer.Result);
        Assert.Equal(1, composer.AcceptedFrameCount);
        Assert.Equal(0, composer.EstimatedJoinCount);
    }

    // 최대 출력 높이를 넘는 합성은 할당과 상태 교체 전에 실패합니다.
    [Fact]
    public void Append_Output_Height_Limit_Preserves_Previous_Result()
    {
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(Frame(1, ScrollCaptureLimits.MaximumOutputHeight, 0));
        var previous = composer.Result;
        Assert.Throws<InvalidOperationException>(() => composer.Append(Frame(1, ScrollCaptureLimits.MaximumOutputHeight, 1)));
        Assert.Same(previous, composer.Result);
        Assert.Equal(1, composer.AcceptedFrameCount);
    }

    // 프레임 수 상한에 도달한 다음 합성은 기존 상태를 보존합니다.
    [Fact]
    public void Append_Frame_Count_Limit_Preserves_Previous_Result()
    {
        var composer = new ShareXScrollCaptureComposer();
        for (var i = 0; i < ScrollCaptureLimits.MaximumFrameCount; i++) composer.Append(Frame(3, 180, i));
        var previous = composer.Result;
        Assert.Throws<InvalidOperationException>(() => composer.Append(Frame(3, 180, ScrollCaptureLimits.MaximumFrameCount)));
        Assert.Same(previous, composer.Result);
        Assert.Equal(ScrollCaptureLimits.MaximumFrameCount, composer.AcceptedFrameCount);
    }

    // 완전 동일성은 가장자리와 알파 채널을 포함하며 취소도 전달합니다.
    [Fact]
    public void AreIdentical_Compares_All_Bytes_And_Observes_Cancellation()
    {
        var first = Frame(30, 180, 0);
        Assert.True(ShareXScrollCaptureComposer.AreIdentical(first, Frame(30, 180, 0)));
        var pixels = first.Bgra32Pixels.ToArray();
        pixels[3]--;
        Assert.False(ShareXScrollCaptureComposer.AreIdentical(first, ScrollCaptureFrame.FromOwnedBgra32Pixels(30, 180, pixels)));
        Assert.False(ShareXScrollCaptureComposer.AreIdentical(first, Frame(31, 180, 0)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => ShareXScrollCaptureComposer.AreIdentical(first, first, cancellation.Token));
    }

    // 실제 재현 크기에서 지정한 현재 행 중앙의 파란 채널 한 비트만 바꿉니다.
    private static ScrollCaptureFrame ChangedFrame(int start, int row)
    {
        var pixels = Frame(1278, 1270, start).Bgra32Pixels.ToArray();
        pixels[(row * 1278 + 639) * 4] ^= 1;
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(1278, 1270, pixels);
    }

    // 문서 행 번호를 픽셀에 넣어 반복 없는 원본과 선택적 고정 하단을 만듭니다.
    private static ScrollCaptureFrame Frame(int width, int height, int start, int footer = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = y >= height - footer ? 1_000_000 + y - height : y + start;
            var index = (y * width + x) * 4;
            pixels[index] = (byte)value;
            pixels[index + 1] = (byte)(value >> 8);
            pixels[index + 2] = (byte)(value >> 16);
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }
}
