using EzShot.App.Services;
using EzShot.Core.Capture;

namespace EzShot.Core.Tests;

public sealed class ScrollCaptureSessionRunnerTests
{
    // 마지막 1행 이동을 포함한 뒤 애니메이션이 남아 있어도 무입력 확인으로 끝납니다.
    [Fact]
    public async Task Animated_End_Includes_The_Last_Single_Row()
    {
        var h = new Harness(Capture.ScrollCaptureMotionSamples.Web(0, 0),
            Capture.ScrollCaptureMotionSamples.Web(133, 1), Capture.ScrollCaptureMotionSamples.Web(134, 2),
            Capture.ScrollCaptureMotionSamples.Web(134, 3), Capture.ScrollCaptureMotionSamples.Web(134, 4));
        var result = await h.Run();
        Assert.False(result.IsPartial, result.StopReason);
        Assert.Equal(1405, result.OutputHeight);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(3, h.Operations.Wheels);
        Assert.Equal(5, h.Operations.Captures);
        Assert.Single(h.Operations.Encoded);
        Assert.Contains("Stationary", h.Diagnostics.GetSnapshot().Measurements["본문 이동 판정"]);
    }

    // 연결하지 못한 중간 렌더 후보를 기준으로 교체하지 않아 확인 화면의 17행 이동을 복구합니다.
    [Fact]
    public async Task Uncertain_Candidate_Keeps_The_Last_Committed_Raw_Reference()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20), Document(96, 128, 9000),
            Document(96, 128, 37), Document(96, 128, 37));
        var result = await h.Run();
        Assert.False(result.IsPartial, result.StopReason);
        Assert.Equal(165, result.OutputHeight);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(Document(96, 165, 0).Bgra32Pixels.ToArray(), Assert.Single(h.Operations.Encoded).Bgra32Pixels.ToArray());
        Assert.Equal(3, h.Operations.Wheels);
        Assert.Equal(6, h.Operations.Captures);
    }

    // 실패 직후의 한 번 정지는 미반영 이동을 복구했다는 증거가 아니므로 정상 완료하지 않습니다.
    [Fact]
    public async Task Unknown_Then_One_Stationary_Candidate_Is_Not_A_Confirmed_End()
    {
        var next = Document(96, 128, 20);
        var h = new Harness(Document(96, 128, 0), next, Document(96, 128, 9000), next);
        var result = await h.Run();
        Assert.Equal("SC-OVERLAP", result.StopReason);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(4, h.Operations.Captures);
        var diagnostic = h.Diagnostics.GetSnapshot();
        Assert.Contains("Stationary", diagnostic.Measurements["본문 이동 판정"]);
        Assert.Contains("누적 변경 없음", diagnostic.Measurements["누적 연결 검증"]);
        Assert.DoesNotContain("전체 BGRA32", string.Join(' ', diagnostic.Measurements.Values));
    }

    // 확인 대기 중 취소하면 추가 촬영·입력·PNG를 만들지 않습니다.
    [Fact]
    public async Task Cancellation_During_Confirmation_Does_Not_Capture_Or_Encode()
    {
        var frame = Document(96, 128, 0);
        var h = new Harness(frame, frame);
        using var cancellation = new CancellationTokenSource();
        h.Clock.OnDelay = () => { if (h.Clock.Delays[^1] == ScrollCaptureLimits.RetryDelay) cancellation.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Run(cancellation.Token));
        Assert.Equal(2, h.Operations.Captures);
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Empty(h.Operations.Encoded);
    }

    // 기준 행 변화는 본문 이동으로 연결하고 마지막 정지는 한 번의 무입력 촬영으로 확인합니다.
    [Fact]
    public async Task Verified_Join_Confirms_The_End_Without_Extra_Wheel()
    {
        var first = RowNumberDocument(0);
        var next = RowNumberDocument(133, changed: true);
        var h = new Harness(first, next, next);
        var result = await h.Run();
        Assert.False(result.IsPartial);
        Assert.False(result.HasEstimatedJoins);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(1403, result.OutputHeight);
        Assert.Equal(new[] { 2, 2 }, h.Operations.Detents);
        Assert.Equal(4, h.Operations.Captures);
        Assert.Equal(TimeSpan.FromMilliseconds(150), h.Clock.Delays[^1]);
        Assert.All(h.Clock.Delays.Take(h.Clock.Delays.Count - 1), delay => Assert.Equal(TimeSpan.FromMilliseconds(300), delay));
        Assert.Equal(new[] { "촬영", "휠", "촬영", "휠", "촬영", "촬영", "합성" }, h.Events);
        var expected = first.Bgra32Pixels.Span[..(1143 * 1278 * 4)].ToArray()
            .Concat(next.Bgra32Pixels.Span[(1010 * 1278 * 4)..].ToArray()).ToArray();
        Assert.Equal(expected, Assert.Single(h.Operations.Encoded).Bgra32Pixels.ToArray());
        var snapshot = h.Diagnostics.GetSnapshot();
        Assert.Equal(0, snapshot.EstimatedJoinCount);
        Assert.Null(snapshot.CollectionStop);
        Assert.Contains("Stationary", snapshot.Measurements["본문 이동 판정"]);
        Assert.Contains("이전에 이동한 본문", snapshot.Measurements["본문 이동 판정"]);
        Assert.Contains("재촬영=1", snapshot.Measurements["판정 횟수"]);
    }

    // 무겹침은 한 번 확인한 뒤 추정 연결 없이 마지막 확정 결과를 보존합니다.
    [Fact]
    public async Task Verified_History_Stops_Unrelated_Frame_After_One_Confirmation()
    {
        var first = RowNumberDocument(0);
        var next = RowNumberDocument(133, changed: true);
        var h = new Harness(first, next, RowNumberDocument(100_000));
        var result = await h.Run();
        Assert.Equal("SC-OVERLAP", result.StopReason);
        Assert.True(result.IsTruncated);
        Assert.False(result.HasEstimatedJoins);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(1403, result.OutputHeight);
        Assert.Equal(2, h.Operations.Wheels);
        Assert.Equal(4, h.Operations.Captures);
        Assert.Single(h.Operations.Encoded);
        Assert.Equal(0, h.Diagnostics.GetSnapshot().EstimatedJoinCount);
    }

    // 원본 정책의 두 칸 입력과 300ms 대기를 유지하며 최종 누적 화면만 한 번 인코딩합니다.
    [Fact]
    public async Task Fixed_Wheel_And_Render_Delay_Produce_One_Final_Png()
    {
        var last = Document(96, 128, 60);
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20), last, last);
        var result = await h.Run();
        Assert.False(result.IsPartial);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(188, result.OutputHeight);
        Assert.Equal(new[] { 2, 2, 2 }, h.Operations.Detents);
        Assert.Equal(TimeSpan.FromMilliseconds(150), h.Clock.Delays[^1]);
        Assert.All(h.Clock.Delays.Take(h.Clock.Delays.Count - 1), delay => Assert.Equal(TimeSpan.FromMilliseconds(300), delay));
        Assert.Single(h.Operations.Encoded);
        Assert.Equal(Document(96, 188, 0).Bgra32Pixels.ToArray(), h.Operations.Encoded[0].Bgra32Pixels.ToArray());
        Assert.Equal(new[] { "촬영", "휠", "촬영", "휠", "촬영", "휠", "촬영", "촬영", "합성" }, h.Events);
    }

    // 첫 화면의 정지는 휠을 추가하지 않고 확인하며 이동 미확인 PNG로 끝납니다.
    [Fact]
    public async Task NonScrolling_Area_Confirms_Then_Returns_First_Frame_Png()
    {
        var frame = Document(96, 128, 0);
        var h = new Harness(frame, frame, frame);
        var result = await h.Run();
        Assert.Equal("SC-NOMOVE", result.StopReason);
        Assert.True(result.IsTruncated);
        Assert.Equal(1, result.FrameCount);
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Equal(3, h.Operations.Captures);
        Assert.Single(h.Operations.Encoded);
        Assert.Equal(1, h.Diagnostics.GetSnapshot().NoMovementCount);
    }

    // 정지 후보 뒤 늦게 렌더된 이동도 마지막 확정 원시 화면을 기준으로 빠짐없이 반영합니다.
    [Fact]
    public async Task Stationary_Candidate_Resumes_When_Confirmation_Reveals_Movement()
    {
        var next = Document(96, 128, 20);
        var h = new Harness(Document(96, 128, 0), next, next, Document(96, 128, 40));
        var result = await h.Run();
        Assert.False(result.IsPartial);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(168, result.OutputHeight);
        Assert.Equal(3, h.Operations.Wheels);
        Assert.Equal(6, h.Operations.Captures);
    }

    // 최초 연결 근거가 없는 화면은 무입력 확인 한 번만 거친 뒤 기존 구간으로 종료합니다.
    [Fact]
    public async Task Unmatched_Changes_Stop_After_One_Confirmation()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 500), Document(96, 128, 1000));
        var result = await h.Run();
        Assert.Equal("SC-OVERLAP", result.StopReason);
        Assert.Equal(1, result.FrameCount);
        Assert.Equal(3, h.Operations.Captures);
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Equal(0, h.Diagnostics.GetSnapshot().NoMovementCount);
        Assert.False(h.Diagnostics.GetSnapshot().Measurements.ContainsKey("동일 위치 판정"));
        Assert.Single(h.Operations.Encoded);
    }

    // 앞선 정확한 연결이 있어도 무겹침 화면을 과거 이동량으로 추정해 붙이지 않습니다.
    [Fact]
    public async Task Unrelated_Content_Is_Not_Appended_Using_Previous_Displacement()
    {
        var estimate = Document(96, 128, 500);
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20), estimate, estimate);
        var result = await h.Run();
        Assert.False(result.HasEstimatedJoins);
        Assert.True(result.IsTruncated);
        Assert.True(result.IsPartial);
        Assert.Equal(0, result.EstimatedJoinCount);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(2, h.Operations.Wheels);
        Assert.Equal(0, h.Diagnostics.GetSnapshot().EstimatedJoinCount);
        Assert.Equal("SC-OVERLAP", h.Diagnostics.GetSnapshot().CollectionStop!.FailureCode);
        Assert.Single(h.Operations.Encoded);
    }

    // 미확정 후보의 확인 촬영 실패는 추가 휠이나 추정 연결 없이 마지막 구간을 보존합니다.
    [Fact]
    public async Task Confirmation_Capture_Failure_Preserves_The_Verified_Prefix()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20), Document(96, 128, 500));
        h.Operations.OnOperation = name =>
        {
            if (name == "촬영" && h.Operations.Captures == 4)
                throw new ScrollCaptureOperationException("SC-CAPTURE", "확인 촬영 실패");
        };
        var result = await h.Run();
        Assert.True(result.IsTruncated);
        Assert.False(result.HasEstimatedJoins);
        Assert.Equal("SC-CAPTURE", result.StopReason);
        Assert.Equal(0, result.EstimatedJoinCount);
        Assert.Equal(2, result.FrameCount);
        Assert.Single(h.Operations.Encoded);
    }

    // 반복 무늬의 여러 후보는 한 번 확인해도 구별되지 않으면 거절합니다.
    [Fact]
    public async Task Repeated_Pattern_Is_Rejected_After_One_Confirmation()
    {
        var first = RepeatedPattern(0);
        var next = RepeatedPattern(5);
        var h = new Harness(first, next, next);
        var result = await h.Run();
        Assert.InRange(h.Operations.Captures, 2, 3);
        Assert.Equal("SC-OVERLAP", result.StopReason);
        Assert.Single(h.Operations.Encoded);
        Assert.Contains("재촬영=1", h.Diagnostics.GetSnapshot().Measurements["판정 횟수"]);
        Assert.NotEmpty(result.PngBytes);
    }

    // 입력이나 촬영 오류는 마지막 확정 누적 픽셀을 변경하지 않고 부분 PNG로 보존합니다.
    [Theory]
    [InlineData("휠", "SC-INPUT")]
    [InlineData("촬영", "SC-CAPTURE")]
    public async Task Collection_Failure_Preserves_The_Accepted_Prefix(string phase, string code)
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20), Document(96, 128, 40));
        h.Operations.OnOperation = name =>
        {
            if (name == phase && (name == "휠" ? h.Operations.Wheels == 2 : h.Operations.Captures == 3))
                throw new ScrollCaptureOperationException(code, "의도적으로 주입한 수집 오류");
        };
        var result = await h.Run();
        Assert.Equal(code, result.StopReason);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(148, result.OutputHeight);
        Assert.Equal(Document(96, 148, 0).Bgra32Pixels.ToArray(), Assert.Single(h.Operations.Encoded).Bgra32Pixels.ToArray());
    }

    // 첫 촬영 오류는 확보한 화면이 없으므로 PNG를 만들지 않고 호출자에게 전달합니다.
    [Fact]
    public async Task First_Capture_Failure_Does_Not_Create_A_Result()
    {
        var h = new Harness(Document(96, 128, 0));
        h.Operations.OnOperation = name => { if (name == "촬영") throw new ScrollCaptureOperationException("SC-CAPTURE", "첫 촬영 실패"); };
        Assert.Equal("SC-CAPTURE", (await Assert.ThrowsAsync<ScrollCaptureOperationException>(() => h.Run())).Code);
        Assert.Empty(h.Operations.Encoded);
        Assert.Equal(0, h.Operations.Wheels);
    }

    // 수집 예산 종료 후에는 독립적인 PNG 예산으로 마지막 확정 구간을 완성합니다.
    [Fact]
    public async Task Collection_Timeout_Uses_A_Fresh_Finalization_Budget()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20));
        h.Operations.OnOperation = name =>
        {
            if (name == "촬영" && h.Operations.Captures == 2) h.Clock.Advance(TimeSpan.FromSeconds(10));
            if (name == "합성") h.Clock.Advance(TimeSpan.FromSeconds(5));
        };
        var result = await h.Run();
        Assert.Equal("SC-PROCESSING-TIMEOUT", result.StopReason);
        Assert.Equal(1, result.FrameCount);
        Assert.Single(h.Operations.Encoded);
        Assert.Contains("5000.0ms", h.Diagnostics.GetSnapshot().Measurements["최종 PNG 합성 시간"]);
    }

    // 비교 완료 뒤 발견한 시간 상한은 이미 확정한 픽셀을 보존하고 다음 입력을 막습니다.
    [Fact]
    public async Task Slow_Completed_Comparison_Preserves_The_Committed_Frame()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20));
        h.Clock.OnRead = () =>
        {
            if (h.Diagnostics.GetSnapshot().FrameCount != 2) return;
            h.Clock.OnRead = null;
            h.Clock.Advance(TimeSpan.FromMilliseconds(1609));
        };
        var result = await h.Run();
        Assert.Equal("SC-PROCESSING-TIMEOUT", result.StopReason);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal(148, result.OutputHeight);
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Contains("1609.0ms", h.Diagnostics.GetSnapshot().Measurements["행 매칭·누적 합성 시간"]);
        Assert.Equal(Document(96, 148, 0).Bgra32Pixels.ToArray(), Assert.Single(h.Operations.Encoded).Bgra32Pixels.ToArray());
    }

    // 느린 입력은 애니메이션으로 분류하지 않으며 다음 촬영과 입력을 보내지 않습니다.
    [Fact]
    public async Task Slow_Input_Is_Processing_Timeout_Without_Another_Capture()
    {
        var h = new Harness(Document(96, 128, 0));
        h.Operations.OnOperation = name => { if (name == "휠") h.Clock.Advance(TimeSpan.FromSeconds(10)); };
        var result = await h.Run();
        Assert.Equal("SC-PROCESSING-TIMEOUT", result.StopReason);
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Equal(1, h.Operations.Captures);
    }

    // 첫 촬영 세션 상한과 최종 PNG의 별도 30초 상한을 구분합니다.
    [Theory]
    [InlineData("촬영", 180, "SC-PROCESSING-TIMEOUT", 0)]
    [InlineData("합성", 30, "SC-STITCH-TIMEOUT", 2)]
    public async Task Initial_And_Final_Deadlines_Are_Separate(string phase, int seconds, string code, int wheels)
    {
        var moved = Document(96, 128, 20);
        var h = new Harness(Document(96, 128, 0), moved, moved);
        h.Operations.OnOperation = name => { if (name == phase) h.Clock.Advance(TimeSpan.FromSeconds(seconds)); };
        Assert.Equal(code, (await Assert.ThrowsAsync<ScrollCaptureOperationException>(() => h.Run())).Code);
        Assert.Equal(wheels, h.Operations.Wheels);
    }

    // PNG 인코딩 실패는 수집 중단 원인을 보존하면서 별도 합성 실패로 전달합니다.
    [Fact]
    public async Task Encoding_Failure_Remains_Distinct_From_Collection_Stop()
    {
        var frame = Document(96, 128, 0);
        var h = new Harness(frame, frame);
        h.Operations.OnOperation = name => { if (name == "합성") throw new InvalidOperationException("PNG 실패"); };
        Assert.Equal("SC-STITCH", (await Assert.ThrowsAsync<ScrollCaptureOperationException>(() => h.Run())).Code);
        Assert.Equal("SC-NOMOVE", h.Diagnostics.GetSnapshot().CollectionStop!.FailureCode);
    }

    // 이전 프레임별 PNG 제한 대신 최종 PNG의 빈 데이터와 전체 바이트 상한을 검사합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(128 * 1024 * 1024 + 1)]
    public async Task Final_Png_Size_Is_Validated(int bytes)
    {
        var frame = Document(96, 128, 0);
        var h = new Harness(frame, frame);
        h.Operations.EncodedBytes = new byte[bytes];
        Assert.Equal("SC-STITCH", (await Assert.ThrowsAsync<ScrollCaptureOperationException>(() => h.Run())).Code);
        Assert.Single(h.Operations.Encoded);
    }

    // 촬영 크기 변경은 비교나 추가 입력에 앞서 대상 변경으로 중단합니다.
    [Fact]
    public async Task Changed_Dimensions_Preserve_The_First_Frame()
    {
        var h = new Harness(Document(96, 128, 0), Document(97, 128, 20));
        var result = await h.Run();
        Assert.Equal("SC-TARGET", result.StopReason);
        Assert.Equal(1, result.FrameCount);
        Assert.Equal(1, h.Operations.Wheels);
    }

    // 120개 확정 뒤에는 다음 입력 없이 단일 PNG를 반환합니다.
    [Fact]
    public async Task Frame_Limit_Stops_Before_The_Next_Wheel()
    {
        var h = new Harness(Enumerable.Range(0, 120).Select(index => Document(96, 128, index * 20)).ToArray());
        var result = await h.Run();
        Assert.Equal("SC-LIMIT", result.StopReason);
        Assert.Equal(120, result.FrameCount);
        Assert.Equal(119, h.Operations.Wheels);
        Assert.Single(h.Operations.Encoded);
    }

    // 3천만 출력 픽셀 상한은 후보를 확정하기 전에 검사하여 기존 누적 구간을 보존합니다.
    [Fact]
    public async Task Output_Pixel_Limit_Preserves_The_Last_Committed_Image()
    {
        var h = new Harness(Enumerable.Range(0, 10).Select(index => Document(2500, 3000, index * 1500)).ToArray());
        var result = await h.Run();
        Assert.Equal("SC-LIMIT", result.StopReason);
        Assert.Equal(7, result.FrameCount);
        Assert.Equal(12000, result.OutputHeight);
        Assert.Equal(7, h.Operations.Wheels);
        Assert.Single(h.Operations.Encoded);
    }

    // 취소된 작업은 이후 입력이나 자동 PNG 결과를 만들지 않습니다.
    [Theory]
    [InlineData("첫대기", 0, 0)]
    [InlineData("첫촬영", 0, 0)]
    [InlineData("휠", 1, 0)]
    [InlineData("입력대기", 1, 0)]
    [InlineData("촬영", 1, 0)]
    [InlineData("합성", 2, 1)]
    public async Task Cancellation_Stops_At_Every_Operation(string phase, int wheels, int encodings)
    {
        var moved = Document(96, 128, 20);
        var h = new Harness(Document(96, 128, 0), moved, moved);
        using var cancellation = new CancellationTokenSource();
        h.Operations.OnOperation = name =>
        {
            if ((phase == "첫촬영" && name == "촬영" && h.Operations.Captures == 1)
                || (phase == "촬영" && name == "촬영" && h.Operations.Captures == 2)
                || (phase == "휠" && name == "휠") || (phase == "합성" && name == "합성")) cancellation.Cancel();
        };
        h.Clock.OnDelay = () =>
        {
            if ((phase == "첫대기" && h.Operations.Wheels == 0) || (phase == "입력대기" && h.Operations.Wheels == 1)) cancellation.Cancel();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Run(cancellation.Token));
        Assert.Equal(wheels, h.Operations.Wheels);
        Assert.Equal(encodings, h.Operations.Encoded.Count);
        Assert.False(h.Diagnostics.GetSnapshot().IsCompleted);
    }

    // 미완료 촬영 작업을 기다리는 동안 다음 휠 입력을 보내지 않습니다.
    [Fact]
    public async Task Pending_Capture_Blocks_The_Next_Wheel()
    {
        var frame = Document(96, 128, 0);
        var h = new Harness(frame, frame);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Operations.CaptureGate = gate.Task;
        var run = h.Run();
        await h.Operations.CaptureStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(run.IsCompleted);
        Assert.Equal(1, h.Operations.Wheels);
        gate.SetResult();
        Assert.Equal("SC-NOMOVE", (await run).StopReason);
    }

    // 원시 촬영의 GDI 복사 예약 검증은 새 누적 합성 경로에서도 유지합니다.
    [Fact]
    public void Raw_Budget_Counts_The_Gdi_Copy()
    {
        Assert.Equal(136_000_000, ScrollCaptureLimits.ValidateRawWorkingSet(2500, 3400, 4));
        Assert.Throws<InvalidOperationException>(() => ScrollCaptureLimits.ValidateRawWorkingSet(2500, 3400, 5));
    }

    // 누적 합성은 과거 원시 화면 목록을 보관하지 않고 촬영 두 장까지만 유지합니다.
    [Fact]
    public async Task Accumulation_Does_Not_Retain_All_Previous_Raw_Frames()
    {
        var h = new Harness();
        var references = new List<WeakReference<ScrollCaptureFrame>>();
        var maximumLiveFrames = 0;
        h.Operations.CaptureFactory = index =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var frame = Document(96, 128, Math.Min(index, 5) * 20);
            references.Add(new WeakReference<ScrollCaptureFrame>(frame));
            maximumLiveFrames = Math.Max(maximumLiveFrames, CountLiveFrames(references));
            return frame;
        };
        var result = await h.Run();
        Assert.False(result.IsPartial);
        Assert.Equal(6, result.FrameCount);
        Assert.InRange(maximumLiveFrames, 2, 3);
        Assert.Single(h.Operations.Encoded);
    }

    // 비교가 끝나는 순간 취소하면 확정 이미지가 있어도 자동 PNG를 만들지 않습니다.
    [Fact]
    public async Task Cancellation_After_Comparison_Does_Not_Encode_A_Result()
    {
        var h = new Harness(Document(96, 128, 0), Document(96, 128, 20));
        using var cancellation = new CancellationTokenSource();
        h.Clock.OnRead = () =>
        {
            if (h.Diagnostics.GetSnapshot().FrameCount != 2) return;
            h.Clock.OnRead = null;
            cancellation.Cancel();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Run(cancellation.Token));
        Assert.Equal(1, h.Operations.Wheels);
        Assert.Empty(h.Operations.Encoded);
    }

    // 약한 참조 검사에서 얻은 객체 참조가 다음 촬영까지 살아남지 않도록 분리합니다.
    private static int CountLiveFrames(IEnumerable<WeakReference<ScrollCaptureFrame>> references) =>
        references.Count(reference => reference.TryGetTarget(out _));

    // 행 번호를 색상으로 부호화하여 한 픽셀 기준 행 변화의 실제 압축 가능한 화면을 재현합니다.
    private static ScrollCaptureFrame RowNumberDocument(int start, bool changed = false)
    {
        const int width = 1278;
        const int height = 1270;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = start + y;
            var index = (y * width + x) * 4;
            pixels[index] = (byte)value;
            pixels[index + 1] = (byte)(value >> 8);
            pixels[index + 2] = (byte)(value >> 16);
            pixels[index + 3] = 255;
        }
        if (changed) pixels[(1009 * width + 639) * 4] ^= 1;
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 행 번호에서 만든 비반복 무늬로 실제 합성 픽셀을 검증합니다.
    internal static ScrollCaptureFrame Document(int width, int height, int startRow)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = (y * width + x) * 4;
            var value = unchecked((uint)((startRow + y) * 7919 + x * 104729 + 3571));
            value ^= value << 13; value ^= value >> 17; value ^= value << 5;
            pixels[index] = (byte)value;
            pixels[index + 1] = (byte)(value >> 8);
            pixels[index + 2] = (byte)(value >> 16);
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 주기적인 행 무늬로 반복 화면의 실제 원본 판정을 확인합니다.
    private static ScrollCaptureFrame RepeatedPattern(int offset)
    {
        var source = Document(96, 12, 0).Bgra32Pixels.ToArray();
        var pixels = new byte[96 * 128 * 4];
        for (var y = 0; y < 128; y++) Array.Copy(source, ((y + offset) % 12) * 96 * 4, pixels, y * 96 * 4, 96 * 4);
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(96, 128, pixels);
    }

    private sealed class Harness
    {
        public readonly List<string> Events = [];
        public readonly TestClock Clock = new();
        public readonly ScrollCaptureDiagnosticSession Diagnostics = new("누적 수집 검사");
        public readonly TestOperations Operations;
        // 실제 수집기에 프레임 공급기와 단조 시계를 연결합니다.
        public Harness(params ScrollCaptureFrame[] frames) => Operations = new TestOperations(frames, Events);
        // 실제 운영 수집기를 실행합니다.
        public Task<BrowserScrollCaptureResult> Run(CancellationToken token = default) =>
            new ScrollCaptureSessionRunner(Operations, new ScrollCaptureSessionOptions { Diagnostics = Diagnostics }, Clock).RunAsync(token);
    }

    private sealed class TestClock : ScrollCaptureSessionClock
    {
        private TimeSpan elapsed;
        // 확정 관측 직후의 시간 상한을 운영 코드 수정 없이 주입합니다.
        public override TimeSpan Elapsed { get { OnRead?.Invoke(); return elapsed; } }
        public Action? OnRead;
        public readonly List<TimeSpan> Delays = [];
        public Action? OnDelay;
        // 실제 대기 없이 가상 경과 시간을 증가시킵니다.
        public void Advance(TimeSpan duration) => elapsed += duration;
        // 요청한 대기를 기록하고 지정한 취소 시점을 실행합니다.
        public override Task DelayAsync(TimeSpan delay, CancellationToken token)
        { Delays.Add(delay); Advance(delay); OnDelay?.Invoke(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    }

    private sealed class TestOperations(ScrollCaptureFrame[] frames, List<string> events) : IScrollCaptureSessionOperations
    {
        public int Wheels;
        public int Captures;
        public readonly List<int> Detents = [];
        public readonly List<ScrollCaptureFrame> Encoded = [];
        public byte[] EncodedBytes = [1, 2, 3];
        public Action<string>? OnOperation;
        public Func<int, ScrollCaptureFrame>? CaptureFactory;
        public Task? CaptureGate;
        public readonly TaskCompletionSource CaptureStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // 휠 입력 순서와 성공 통지를 기록합니다.
        public Task ScrollAsync(int detents, Action sent, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Wheels++; Detents.Add(detents); events.Add("휠"); OnOperation?.Invoke("휠"); sent(); return Task.CompletedTask; }
        // 원시 화면을 순서대로 공급하고 끝에서는 마지막 화면을 유지하며 비동기 지연을 주입합니다.
        public async Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token)
        {
            events.Add("촬영");
            var index = Captures++;
            var frame = CaptureFactory is null ? frames[Math.Min(index, frames.Length - 1)] : CaptureFactory(index);
            OnOperation?.Invoke("촬영");
            if (Captures == 2 && CaptureGate is not null) { CaptureStarted.TrySetResult(); await CaptureGate; }
            return frame;
        }
        // 최종 누적 이미지의 픽셀과 단일 인코딩 호출을 기록합니다.
        public Task<byte[]> EncodeResultAsync(ScrollCaptureFrame frame, CancellationToken token)
        { token.ThrowIfCancellationRequested(); events.Add("합성"); Encoded.Add(frame); OnOperation?.Invoke("합성"); return Task.FromResult(EncodedBytes); }
    }
}
