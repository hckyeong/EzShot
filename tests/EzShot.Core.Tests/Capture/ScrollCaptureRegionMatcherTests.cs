using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScrollCaptureRegionMatcherTests
{
    // 고정 한 행의 한 바이트 변화 위치와 무관하게 실제 이동을 복원합니다.
    [Theory]
    [InlineData(1009)]
    [InlineData(500)]
    public void Match_RowNumberWithSinglePixelChange_Returns133(int changedRow)
    {
        var previous = Create(1278, 1270, 0, 0, false);
        var current = Create(1278, 1270, 133, 0, false);
        var pixels = current.Bgra32Pixels.ToArray();
        pixels[(changedRow * 1278 + 639) * 4] ^= 1;
        current = ScrollCaptureFrame.FromOwnedBgra32Pixels(1278, 1270, pixels);
        var snapshot = pixels.ToArray();
        var result = ScrollCaptureRegionMatcher.Match(previous, current, 0);
        Assert.True(result.IsMatch);
        Assert.Equal(133, result.Evidence!.Displacement);
        Assert.True(result.Evidence.SupportingBands >= 2);
        Assert.InRange(result.Evidence.WorkingBytes, 1, ScrollCaptureLimits.MaximumRegionMatchingWorkingBytes);
        Assert.Equal(snapshot, current.Bgra32Pixels.ToArray());
    }

    // 서로 다른 검증 시드의 텍스처와 고정 패널 폭에서 이동을 확인합니다.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(17, 10)]
    [InlineData(133, 25)]
    [InlineData(267, 40)]
    public void Match_TexturedBodyAndFixedPanels_ReturnsDisplacement(int displacement, int panelPercent)
    {
        var result = ScrollCaptureRegionMatcher.Match(Create(640, 720, 0, panelPercent, true),
            Create(640, 720, displacement, panelPercent, true), 0);
        Assert.True(result.IsMatch);
        Assert.Equal(displacement, result.Evidence!.Displacement);
    }

    // 동일 화면과 실제 겹침이 없는 화면은 연결하지 않습니다.
    [Theory]
    [InlineData(0)]
    [InlineData(1500)]
    public void Match_IdenticalOrNonOverlapping_Rejects(int displacement)
    {
        Assert.False(ScrollCaptureRegionMatcher.Match(Create(240, 360, 0, 0, true),
            Create(240, 360, displacement, 0, true), 0).IsMatch);
    }

    // 취소된 비교는 픽셀 탐색 전에 취소를 전달합니다.
    [Fact]
    public void Match_Canceled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => ScrollCaptureRegionMatcher.Match(
            Create(64, 64, 0, 0, true), Create(64, 64, 17, 0, true), 0, cancellation.Token));
    }

    // 여백과 세로 반복은 서로 구별할 수 있는 이동 근거가 없으므로 거절합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Match_BlankOrPeriodic_Rejects(bool periodic)
    {
        var first = new byte[240 * 360 * 4];
        var second = new byte[first.Length];
        for (var y = 0; y < 360; y++)
        for (var x = 0; x < 240; x++)
        {
            var index = (y * 240 + x) * 4;
            first[index] = periodic ? (byte)(y % 16 * 15) : (byte)255;
            second[index] = periodic ? (byte)((y + 7) % 16 * 15) : (byte)255;
        }
        Assert.False(ScrollCaptureRegionMatcher.Match(
            ScrollCaptureFrame.FromOwnedBgra32Pixels(240, 360, first),
            ScrollCaptureFrame.FromOwnedBgra32Pixels(240, 360, second), 0).IsMatch);
    }

    // 제한된 색상 오차와 일부 국소 변화가 함께 있어도 남은 독립 블록으로 검증합니다.
    [Fact]
    public void Match_ColorErrorAndLocalChange_ReturnsDisplacement()
    {
        var previous = Create(320, 480, 0, 0, true);
        var current = Create(320, 480, 73, 0, true);
        var pixels = current.Bgra32Pixels.ToArray();
        for (var y = 0; y < 480; y++)
        for (var x = 0; x < 320; x++)
        {
            var index = (y * 320 + x) * 4;
            pixels[index] = (byte)Math.Min(255, pixels[index] + 1);
            if (x < 50 && y < 100) pixels[index + 1] ^= 127;
        }
        var result = ScrollCaptureRegionMatcher.Match(previous,
            ScrollCaptureFrame.FromOwnedBgra32Pixels(320, 480, pixels), 0);
        Assert.True(result.IsMatch);
        Assert.Equal(73, result.Evidence!.Displacement);
    }

    // 작은 화면과 긴 화면에서도 후보 자료 크기가 화면 높이에 비례해 늘어나지 않습니다.
    [Theory]
    [InlineData(32, 64, 17)]
    [InlineData(64, 12000, 267)]
    public void Match_SizeExtremes_ReturnsDisplacement(int width, int height, int displacement)
    {
        var result = ScrollCaptureRegionMatcher.Match(Create(width, height, 0, 0, true),
            Create(width, height, displacement, 0, true), 0);
        Assert.True(result.IsMatch);
        Assert.Equal(displacement, result.Evidence!.Displacement);
    }

    // 본문 양쪽이 서로 다른 이동을 보이면 다수 구간 합의가 없으므로 거절합니다.
    [Fact]
    public void Match_ConflictingMovingPanels_Rejects()
    {
        var first = Create(320, 480, 0, 0, true);
        var left = Create(320, 480, 73, 0, true).Bgra32Pixels.ToArray();
        var right = Create(320, 480, 117, 0, true).Bgra32Pixels.Span;
        for (var y = 0; y < 480; y++)
            right.Slice((y * 320 + 160) * 4, 160 * 4).CopyTo(left.AsSpan((y * 320 + 160) * 4));
        Assert.False(ScrollCaptureRegionMatcher.Match(first,
            ScrollCaptureFrame.FromOwnedBgra32Pixels(320, 480, left), 0).IsMatch);
    }

    // 누적 영상 끝의 현재 높이만 비교하며 추가 할당은 고정 예산 이내인지 확인합니다.
    [Fact]
    public void Match_AccumulatedTailAndAllocation_UsesLastWindow()
    {
        var previous = Create(320, 960, 0, 0, true);
        var current = Create(320, 480, 553, 0, true);
        var previousSnapshot = previous.Bgra32Pixels.ToArray();
        ScrollCaptureRegionMatcher.Match(previous, current, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = ScrollCaptureRegionMatcher.Match(previous, current, 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(result.IsMatch);
        Assert.Equal(73, result.Evidence!.Displacement);
        Assert.InRange(allocated, 0, result.Evidence.WorkingBytes);
        Assert.Equal(previousSnapshot, previous.Bgra32Pixels.ToArray());
    }

    // 진행 중인 긴 탐색도 취소 요청을 관찰하여 정상 결과로 오인하지 않습니다.
    [Fact]
    public async Task Match_CanceledDuringComparison_Throws()
    {
        var previous = Create(64, 12000, 0, 0, true);
        var current = Create(64, 12000, 267, 0, true);
        using var cancellation = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        var comparison = Task.Run(() =>
        {
            started.Set();
            return ScrollCaptureRegionMatcher.Match(previous, current, 0, cancellation.Token);
        });
        started.Wait();
        await Task.Delay(5);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await comparison);
    }

    // 흰 여백이 많은 글자 모양 경계에서도 작은 색상 오차가 있는 이동을 확인합니다.
    [Fact]
    public void Match_SparseTextWithColorNoise_ReturnsDisplacement()
    {
        var result = ScrollCaptureRegionMatcher.Match(CreateText(0, false), CreateText(73, true), 0);
        Assert.True(result.IsMatch);
        Assert.Equal(73, result.Evidence!.Displacement);
    }

    // 평균은 작더라도 모든 블록의 일부 픽셀에 큰 채널 오차가 있으면 거절합니다.
    [Fact]
    public void Match_SmallMeanWithLargePixelErrors_Rejects()
    {
        var previous = Create(320, 480, 0, 0, true);
        var pixels = Create(320, 480, 73, 0, true).Bgra32Pixels.ToArray();
        for (var y = 0; y < 480; y++)
        for (var x = 0; x < 320; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var index = (y * 320 + x) * 4 + channel;
            pixels[index] = (byte)Math.Clamp(pixels[index] + (x % 8 == 0 && y % 6 == 0 ?
                (pixels[index] < 128 ? 20 : -20) : 1), 0, 255);
        }
        Assert.False(ScrollCaptureRegionMatcher.Match(previous,
            ScrollCaptureFrame.FromOwnedBgra32Pixels(320, 480, pixels), 0).IsMatch);
    }

    // 누적 과정에서 패널 행이 달라져도 직전 원시 화면으로 고정을 판별합니다.
    [Theory]
    [InlineData(25)]
    [InlineData(40)]
    public void Match_AccumulatedFixedPanels_UsesPreviousRawFrame(int panelPercent)
    {
        const int width = 640;
        const int height = 720;
        var first = Create(width, height, 0, panelPercent, true);
        var previousRaw = Create(width, height, 133, panelPercent, true);
        var next = Create(width, height, 406, panelPercent, true);
        var accumulatedPixels = new byte[width * (height + 133) * 4];
        first.Bgra32Pixels.Span.CopyTo(accumulatedPixels);
        previousRaw.Bgra32Pixels.Span.Slice(width * (height - 133) * 4)
            .CopyTo(accumulatedPixels.AsSpan(width * height * 4));
        var accumulated = ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height + 133, accumulatedPixels);
        Assert.False(ScrollCaptureRegionMatcher.Match(accumulated, next, 0).IsMatch);
        var result = ScrollCaptureRegionMatcher.Match(accumulated, next, 0, previousRawFrame: previousRaw);
        Assert.True(result.IsMatch);
        Assert.Equal(273, result.Evidence!.Displacement);
    }

    // 직전 원시 화면 크기가 현재 화면과 다르면 고정 판별에 사용하지 않습니다.
    [Fact]
    public void Match_PreviousRawDimensionsDiffer_Rejects()
    {
        Assert.False(ScrollCaptureRegionMatcher.Match(Create(320, 480, 0, 0, true),
            Create(320, 480, 73, 0, true), 0,
            previousRawFrame: Create(320, 479, 0, 0, true)).IsMatch);
    }

    // 모든 채널의 오차가 정확히 허용 경계 안팎일 때 실제 이동과 거절을 구분합니다.
    [Theory]
    [InlineData(-4, false)]
    [InlineData(-2, true)]
    [InlineData(-1, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    public void Match_UniformChannelErrorBoundary_UsesMeanLimit(int colorError, bool expectedMatch)
    {
        var previous = CreateBoundedTexture(0, 0);
        var current = CreateBoundedTexture(73, colorError);
        var result = ScrollCaptureRegionMatcher.Match(previous, current, 0);
        Assert.Equal(expectedMatch, result.IsMatch);
        if (expectedMatch)
        {
            Assert.Equal(73, result.Evidence!.Displacement);
            Assert.Equal(Math.Abs(colorError), result.Evidence.MeanError);
        }
    }

    // 독립 구간에 필요한 겹침 24행은 허용하고 바로 아래 23행은 거절합니다.
    [Theory]
    [InlineData(24, true)]
    [InlineData(23, false)]
    public void Match_MinimumOverlapBoundary_Requires24Rows(int overlap, bool expectedMatch)
    {
        const int height = 120;
        var displacement = height - overlap;
        var result = ScrollCaptureRegionMatcher.Match(Create(160, height, 0, 0, true),
            Create(160, height, displacement, 0, true), 0);
        Assert.Equal(expectedMatch, result.IsMatch);
        if (expectedMatch) Assert.Equal(displacement, result.Evidence!.Displacement);
    }

    // 같은 여백과 줄 배치에 다른 글자 모양만 있으면 이동으로 인정하지 않습니다.
    [Fact]
    public void Match_SameWhitespaceDifferentGlyphs_Rejects()
    {
        Assert.False(ScrollCaptureRegionMatcher.Match(CreateText(0, false),
            CreateText(0, false, 104729), 0).IsMatch);
    }

    // 모든 채널을 16~239로 제한한 결정적 텍스처에 클리핑 없이 오차를 더합니다.
    private static ScrollCaptureFrame CreateBoundedTexture(int start, int colorError)
    {
        var pixels = Create(320, 480, start, 0, true).Bgra32Pixels.ToArray();
        for (var index = 0; index < pixels.Length; index += 4)
        for (var channel = 0; channel < 3; channel++)
            pixels[index + channel] = checked((byte)(16 + pixels[index + channel] % 224 + colorError));
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(320, 480, pixels);
    }

    // 독립 검증 시드로 글자 줄과 여백을 만들고 모든 채널에 한 단계 잡음을 더합니다.
    private static ScrollCaptureFrame CreateText(int start, bool noise, int textSeed = 7919)
    {
        const int width = 320;
        const int height = 480;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var row = y + start;
            var seed = unchecked((uint)((row / 12) * 747796405 + (x / 8) * 2891336453L + textSeed));
            seed ^= seed >> 16;
            var ink = row % 12 < 8 && x % 8 < 6 && ((seed >> (row % 8)) & 1) != 0;
            var color = (byte)((ink ? 35 : 248) + (noise ? 1 : 0));
            var index = (y * width + x) * 4;
            pixels[index] = pixels[index + 1] = pixels[index + 2] = color;
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 행번호 또는 결정적인 검증용 텍스처와 양쪽 고정 패널을 생성합니다.
    private static ScrollCaptureFrame Create(int width, int height, int start, int panelPercent, bool texture)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var fixedPanel = x < width * panelPercent / 100 || x >= width * (100 - panelPercent) / 100;
            var row = y + (fixedPanel ? 0 : start);
            var value = texture ? unchecked((uint)(row * 747796405 + x * 2891336453L + 10937)) : (uint)row;
            if (texture) { value = ((value >> 13) ^ value) * 277803737; value ^= value >> 16; }
            var index = (y * width + x) * 4;
            pixels[index] = (byte)value;
            pixels[index + 1] = (byte)(value >> 8);
            pixels[index + 2] = (byte)(value >> 16);
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }
}
