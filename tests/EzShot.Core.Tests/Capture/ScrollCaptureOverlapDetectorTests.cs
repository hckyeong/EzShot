using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScrollCaptureOverlapDetectorTests
{
    private const int Width = 48;
    private const int Height = 64;

    private readonly ScrollCaptureOverlapDetector _detector = new();

    // 넓은 고정 사이드바가 남아 있어도 좁은 본문의 실제 이동을 검출합니다.
    [Fact]
    public void Detect_Does_Not_Let_Fixed_Sidebars_Hide_Narrow_Content_Movement()
    {
        const int width = 320;
        const int height = 240;
        const int shift = 31;
        var first = CreateDocumentFrame(width, height, 0);
        var moved = CreateDocumentFrame(width, height, shift);
        var pixels = first.Bgra32Pixels.ToArray();
        for (var y = 0; y < height; y++)
            moved.Bgra32Pixels.Span.Slice((y * width + 140) * 4, 32 * 4).CopyTo(pixels.AsSpan((y * width + 140) * 4));
        var result = _detector.Detect(first, ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels));
        Assert.Equal(ScrollCaptureOverlapStatus.Matched, result.Status);
        Assert.Equal(height - shift, result.OverlapHeight);
    }

    // 근거 없는 빈 화면은 페이지 끝을 확인한 것으로 처리하지 않습니다.
    [Fact]
    public void Blank_Frames_Are_Not_Confident_End_Evidence()
    {
        var first = new ScrollCaptureFrame(Width, Height, CreateBlankPixels());
        var second = new ScrollCaptureFrame(Width, Height, CreateBlankPixels());
        Assert.Equal(ScrollCaptureOverlapStatus.Uncertain, _detector.Detect(first, second).Status);
    }

    [Fact]
    public void Detect_Returns_Duplicate_For_Identical_Frames()
    {
        var frame = CreateDocumentFrame(startRow: 0);

        var result = _detector.Detect(frame, frame);

        Assert.Equal(ScrollCaptureOverlapStatus.Duplicate, result.Status);
        Assert.Equal(Height, result.OverlapHeight);
        Assert.Equal(0d, result.DifferenceScore);
    }

    [Fact]
    public void Detect_Does_Not_Treat_Moving_Content_As_Duplicate_When_Static_Background_Dominates()
    {
        var previous = CreateMostlyStaticFrame(contentStartRow: 0);
        var current = CreateMostlyStaticFrame(contentStartRow: 7);

        var result = _detector.Detect(previous, current);

        Assert.NotEqual(ScrollCaptureOverlapStatus.Duplicate, result.Status);
        Assert.False(_detector.IsVisuallyStable(previous, current));
        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    // 서로 떨어진 정적 띠가 정지를 지지하면 국소 애니메이션을 허용합니다.
    public void Detect_Tolerates_A_Small_Dynamic_Region_During_Stationary_Detection_At_The_Same_Position()
    {
        var previous = CreateDocumentFrame(startRow: 0);
        var currentPixels = previous.Bgra32Pixels.ToArray();
        PaintRectangle(currentPixels, x: 14, y: 20, width: 10, height: 4, blue: 255, green: 0, red: 255);
        var current = new ScrollCaptureFrame(Width, Height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.Equal(ScrollCaptureOverlapStatus.Duplicate, result.Status);
        Assert.True(_detector.IsVisuallyStable(previous, current));
        Assert.True(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stationary_Check_Does_Not_Treat_A_Sparse_Line_Scroll_As_Page_End()
    {
        var previousPixels = CreateBlankPixels();
        var currentPixels = CreateBlankPixels();
        PaintRectangle(previousPixels, x: 8, y: 50, width: 32, height: 2, blue: 0, green: 0, red: 0);
        PaintRectangle(currentPixels, x: 8, y: 20, width: 32, height: 2, blue: 0, green: 0, red: 0);
        var previous = new ScrollCaptureFrame(Width, Height, previousPixels);
        var current = new ScrollCaptureFrame(Width, Height, currentPixels);

        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stationary_Check_Does_Not_Treat_A_Large_Sparse_Line_Scroll_As_Page_End()
    {
        const int width = 320;
        const int height = 240;
        var previousPixels = CreateBlankPixels(width, height);
        var currentPixels = CreateBlankPixels(width, height);
        PaintRectangle(previousPixels, width, x: 40, y: 190, rectangleWidth: 180, rectangleHeight: 2, blue: 0, green: 0, red: 0);
        PaintRectangle(currentPixels, width, x: 40, y: 50, rectangleWidth: 180, rectangleHeight: 2, blue: 0, green: 0, red: 0);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stationary_Check_Allows_A_Local_Change_In_A_Large_Frame()
    {
        const int width = 320;
        const int height = 240;
        var previous = CreateDocumentFrame(width, height, startRow: 0);
        var currentPixels = previous.Bgra32Pixels.ToArray();
        PaintRectangle(currentPixels, width, x: 120, y: 80, rectangleWidth: 24, rectangleHeight: 8, blue: 255, green: 0, red: 255);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        Assert.True(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stability_Check_Allows_A_Large_Playing_Video_After_Scrolling_Stops()
    {
        const int width = 320;
        const int height = 240;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: 0);
        PaintVideoFrame(previousPixels, width, x: 40, y: 52, rectangleWidth: 240, rectangleHeight: 128, frameSeed: 1);
        PaintVideoFrame(
            currentPixels,
            width,
            x: 40,
            y: 52,
            rectangleWidth: 240,
            rectangleHeight: 128,
            frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        Assert.True(_detector.IsVisuallyStable(previous, current));
        Assert.True(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stability_Check_Does_Not_Hide_Vertical_Movement_Behind_A_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: movedRows);
        PaintVideoFrame(previousPixels, width, x: 40, y: 52, rectangleWidth: 240, rectangleHeight: 128, frameSeed: 1);
        PaintVideoFrame(
            currentPixels,
            width,
            x: 40,
            y: 52 - movedRows,
            rectangleWidth: 240,
            rectangleHeight: 128,
            frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        Assert.False(_detector.IsVisuallyStable(previous, current));
        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Stability_Check_Does_Not_Hide_Vertical_Movement_Behind_A_Fixed_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: movedRows);
        PaintVideoFrame(previousPixels, width, x: 40, y: 52, rectangleWidth: 240, rectangleHeight: 128, frameSeed: 1);
        PaintVideoFrame(currentPixels, width, x: 40, y: 52, rectangleWidth: 240, rectangleHeight: 128, frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        Assert.False(_detector.IsVisuallyStable(previous, current));
        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Detect_Matches_Scrolled_Frames_With_A_Large_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: movedRows);
        PaintVideoFrame(previousPixels, width, x: 40, y: 52, rectangleWidth: 240, rectangleHeight: 128, frameSeed: 1);
        PaintVideoFrame(
            currentPixels,
            width,
            x: 40,
            y: 52 - movedRows,
            rectangleWidth: 240,
            rectangleHeight: 128,
            frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Uses_Temporal_Dynamic_Row_Masks_For_A_Dominant_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        const int previousVideoTop = 50;
        const int videoHeight = 170;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: movedRows);
        PaintVideoFrame(
            previousPixels,
            width,
            x: 0,
            y: previousVideoTop,
            rectangleWidth: width,
            rectangleHeight: videoHeight,
            frameSeed: 1);
        PaintVideoFrame(
            currentPixels,
            width,
            x: 0,
            y: previousVideoTop - movedRows,
            rectangleWidth: width,
            rectangleHeight: videoHeight,
            frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);
        var previousDynamicRows = CreateRowMask(height, previousVideoTop, videoHeight);
        var currentDynamicRows = CreateRowMask(height, previousVideoTop - movedRows, videoHeight);

        var unmaskedResult = _detector.Detect(previous, current);
        var maskedResult = _detector.Detect(
            previous,
            current,
            previousDynamicRows,
            currentDynamicRows);

        Assert.Equal(ScrollCaptureOverlapStatus.Matched, unmaskedResult.Status);
        Assert.Equal(height - movedRows, unmaskedResult.OverlapHeight);
        Assert.Equal(ScrollCaptureOverlapStatus.Matched, maskedResult.Status);
        Assert.Equal(height - movedRows, maskedResult.OverlapHeight);
    }

    [Fact]
    public void DetectDynamicRows_Finds_A_Dominant_Playing_Video_At_A_Stable_Scroll_Position()
    {
        const int width = 320;
        const int height = 240;
        const int videoTop = 50;
        const int videoHeight = 170;
        var previousPixels = CreateDocumentPixels(width, height, startRow: 0);
        var currentPixels = CreateDocumentPixels(width, height, startRow: 0);
        PaintVideoFrame(previousPixels, width, x: 0, y: videoTop, rectangleWidth: width, rectangleHeight: videoHeight, frameSeed: 1);
        PaintVideoFrame(currentPixels, width, x: 0, y: videoTop, rectangleWidth: width, rectangleHeight: videoHeight, frameSeed: 2);
        var previous = new ScrollCaptureFrame(width, height, previousPixels);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        var dynamicRows = _detector.DetectDynamicRows(previous, current);

        Assert.False(dynamicRows[10]);
        Assert.True(dynamicRows[videoTop + (videoHeight / 2)]);
        Assert.False(dynamicRows[height - 1]);
    }

    [Fact]
    public void Detect_Matches_A_Sparse_Browser_Page_With_A_Partial_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        var previousSample = CreateSparseBrowserFrame(width, height, startRow: 0, videoSeed: 1);
        var previous = CreateSparseBrowserFrame(width, height, startRow: 0, videoSeed: 2);
        var currentSample = CreateSparseBrowserFrame(width, height, startRow: movedRows, videoSeed: 3);
        var current = CreateSparseBrowserFrame(width, height, startRow: movedRows, videoSeed: 4);
        var previousMask = _detector.DetectDynamicMask(previousSample, previous);
        var currentMask = _detector.DetectDynamicMask(currentSample, current);

        var result = _detector.Detect(previous, current, previousMask, currentMask);

        Assert.True(previousMask.IsDynamicAtPixel(120, 100));
        Assert.False(previousMask.IsDynamicAtPixel(296, 100));
        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(height - movedRows, result.OverlapHeight);
        Assert.Equal(ScrollCaptureOverlapFailureReason.None, result.FailureReason);
    }

    [Fact]
    public void Stability_Check_Allows_A_Sparse_Browser_Page_With_A_Partial_Playing_Video()
    {
        const int width = 320;
        const int height = 240;
        var previous = CreateSparseBrowserFrame(width, height, startRow: 0, videoSeed: 1);
        var current = CreateSparseBrowserFrame(width, height, startRow: 0, videoSeed: 2);
        var dynamicMask = _detector.DetectDynamicMask(previous, current);

        var isStable = _detector.IsVisuallyStable(previous, current, dynamicMask, dynamicMask);

        Assert.True(isStable, _detector.Detect(previous, current, dynamicMask, dynamicMask).ToString());
    }

    [Fact]
    public void Detect_Returns_Uncertain_When_Dynamic_Masks_Leave_Too_Few_Static_Rows()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 36;
        var previous = CreateDocumentFrame(width, height, startRow: 0);
        var current = CreateDocumentFrame(width, height, startRow: movedRows);
        var previousDynamicRows = CreateRowMask(height, firstRow: 0, rowCount: height - 8);
        var currentDynamicRows = CreateRowMask(height, firstRow: 0, rowCount: height - 8);

        var result = _detector.Detect(
            previous,
            current,
            previousDynamicRows,
            currentDynamicRows);

        Assert.Equal(ScrollCaptureOverlapStatus.Uncertain, result.Status);
        Assert.Equal(0, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Returns_Matched_For_Normal_Vertical_Movement()
    {
        const int movedRows = 21;
        var previous = CreateDocumentFrame(startRow: 0);
        var current = CreateDocumentFrame(startRow: movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
        Assert.True(result.IsConfident);
        Assert.True(result.RunnerUpDifferenceScore > result.DifferenceScore);
    }

    [Fact]
    public void Detect_Returns_Matched_For_Final_Short_Movement()
    {
        const int movedRows = 3;
        var previous = CreateDocumentFrame(startRow: 100);
        var current = CreateDocumentFrame(startRow: 100 + movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Accepts_Unique_Exact_Match_When_RunnerUp_Is_Close()
    {
        const int movedRows = 20;
        var previous = CreateDocumentFrame(startRow: 30);
        var current = CreateDocumentFrame(startRow: 30 + movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
        Assert.Equal(0d, result.DifferenceScore);
        Assert.True(result.RunnerUpDifferenceScore > result.DifferenceScore);
    }

    [Fact]
    public void Detect_Returns_Exact_Match_For_FullHd_Frame()
    {
        const int width = 1920;
        const int height = 1080;
        const int movedRows = 360;
        var previous = CreateDocumentFrame(width, height, startRow: 0);
        var current = CreateDocumentFrame(width, height, startRow: movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(height - movedRows, result.OverlapHeight);
        Assert.Equal(0d, result.DifferenceScore);
        Assert.False(_detector.IsVerticallyStationary(previous, current));
    }

    [Fact]
    public void Detect_Returns_Uncertain_For_Large_Repeating_Pattern()
    {
        const int width = 320;
        const int height = 240;
        const int patternHeight = 8;
        var previous = CreateRepeatingFrame(width, height, startRow: 0, patternHeight);
        var current = CreateRepeatingFrame(width, height, startRow: 4, patternHeight);

        var result = _detector.Detect(previous, current);

        Assert.Equal(ScrollCaptureOverlapStatus.Uncertain, result.Status);
        Assert.Equal(0, result.OverlapHeight);
        Assert.Equal(result.DifferenceScore, result.RunnerUpDifferenceScore, precision: 10);
        Assert.Equal(ScrollCaptureOverlapFailureReason.AmbiguousCandidates, result.FailureReason);
    }

    [Fact]
    public void Detect_Ignores_Fixed_Header_And_Dynamic_Region_In_Large_Frame()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 72;
        const int fixedHeaderRows = 24;
        var previous = CreateDocumentFrame(width, height, startRow: 0, fixedHeaderRows);
        var currentPixels = CreateDocumentPixels(width, height, startRow: movedRows, fixedHeaderRows);
        PaintRectangle(currentPixels, width, x: 100, y: 35, rectangleWidth: 50, rectangleHeight: 10, blue: 250, green: 15, red: 190);
        var current = new ScrollCaptureFrame(width, height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Returns_Matched_For_Short_Movement_In_Large_Frame()
    {
        const int width = 320;
        const int height = 240;
        const int movedRows = 3;
        var previous = CreateDocumentFrame(width, height, startRow: 100);
        var current = CreateDocumentFrame(width, height, startRow: 100 + movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Ignores_Fixed_Header_Rows()
    {
        const int movedRows = 18;
        const int fixedHeaderRows = 7;
        var previous = CreateDocumentFrame(startRow: 0, fixedHeaderRows);
        var current = CreateDocumentFrame(startRow: movedRows, fixedHeaderRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Reports_A_Fixed_Footer_Band()
    {
        const int movedRows = 18;
        const int fixedFooterRows = 10;
        var previous = CreateDocumentFrameWithFixedFooter(startRow: 0, fixedFooterRows);
        var current = CreateDocumentFrameWithFixedFooter(startRow: movedRows, fixedFooterRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
        Assert.Equal(fixedFooterRows, result.FixedFooterHeight);
    }

    [Fact]
    public void Detect_Returns_Uncertain_When_A_Fixed_Footer_Exceeds_The_Safe_Band_Limit()
    {
        const int movedRows = 18;
        const int fixedFooterRows = 20;
        var previous = CreateDocumentFrameWithFixedFooter(startRow: 0, fixedFooterRows);
        var current = CreateDocumentFrameWithFixedFooter(startRow: movedRows, fixedFooterRows);

        var result = _detector.Detect(previous, current);

        Assert.Equal(ScrollCaptureOverlapStatus.Uncertain, result.Status);
        Assert.Equal(0, result.OverlapHeight);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Detect_Returns_Matched_For_One_Or_Two_Row_Final_Movement(int movedRows)
    {
        var previous = CreateDocumentFrame(startRow: 100);
        var current = CreateDocumentFrame(startRow: 100 + movedRows);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Ignores_Small_Dynamic_Region()
    {
        const int movedRows = 16;
        var previous = CreateDocumentFrame(startRow: 0);
        var currentPixels = CreateDocumentPixels(startRow: movedRows);
        PaintRectangle(currentPixels, x: 15, y: 9, width: 12, height: 4, blue: 250, green: 15, red: 190);
        var current = new ScrollCaptureFrame(Width, Height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
    }

    [Fact]
    // 서로 떨어진 정적 띠가 정지를 지지하면 국소 애니메이션을 허용합니다.
    public void Detect_Tolerates_A_Small_Changed_Region_During_Stationary_Detection()
    {
        var previous = CreateDocumentFrame(startRow: 0);
        var currentPixels = CreateDocumentPixels(startRow: 0);
        PaintRectangle(currentPixels, x: 15, y: 9, width: 12, height: 4, blue: 250, green: 15, red: 190);
        var current = new ScrollCaptureFrame(Width, Height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.Equal(ScrollCaptureOverlapStatus.Duplicate, result.Status);
    }

    [Fact]
    public void Detect_Ignores_Left_And_Right_Edge_Changes()
    {
        const int movedRows = 20;
        var previous = CreateDocumentFrame(startRow: 0);
        var currentPixels = CreateDocumentPixels(startRow: movedRows);
        PaintRectangle(currentPixels, x: 0, y: 0, width: 2, height: Height, blue: 0, green: 0, red: 0);
        PaintRectangle(currentPixels, x: Width - 2, y: 0, width: 2, height: Height, blue: 255, green: 255, red: 255);
        var current = new ScrollCaptureFrame(Width, Height, currentPixels);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(Height - movedRows, result.OverlapHeight);
    }

    [Fact]
    public void Detect_Returns_Uncertain_For_Repeating_Pattern_With_Equal_Candidates()
    {
        const int patternHeight = 8;
        var previous = CreateRepeatingFrame(startRow: 0, patternHeight);
        var current = CreateRepeatingFrame(startRow: 4, patternHeight);

        var result = _detector.Detect(previous, current);

        Assert.Equal(ScrollCaptureOverlapStatus.Uncertain, result.Status);
        Assert.Equal(0, result.OverlapHeight);
        Assert.False(result.IsConfident);
        Assert.Equal(result.DifferenceScore, result.RunnerUpDifferenceScore, precision: 10);
    }

    [Fact]
    public void Detect_Rejects_Frames_With_Different_Dimensions()
    {
        var previous = CreateDocumentFrame(startRow: 0);
        var current = new ScrollCaptureFrame(Width + 1, Height, new byte[(Width + 1) * Height * 4]);

        var exception = Assert.Throws<ArgumentException>(() => _detector.Detect(previous, current));

        Assert.Contains("크기", exception.Message);
    }

    [Fact]
    public void Detector_Operations_Honor_Cancellation()
    {
        var previous = CreateDocumentFrame(startRow: 0);
        var current = CreateDocumentFrame(startRow: 20);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => _detector.Detect(previous, current, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => _detector.IsVisuallyStable(previous, current, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => _detector.IsVerticallyStationary(previous, current, cancellation.Token));
    }

    [Fact]
    public void Detect_Handles_Frames_Shorter_Than_The_Fixed_Footer_Minimum()
    {
        var previous = CreateDocumentFrame(width: 12, height: 4, startRow: 0);
        var current = CreateDocumentFrame(width: 12, height: 4, startRow: 1);

        var result = _detector.Detect(previous, current);

        Assert.True(result.Status == ScrollCaptureOverlapStatus.Matched, result.ToString());
        Assert.Equal(3, result.OverlapHeight);
        Assert.Equal(0, result.FixedFooterHeight);
    }

    [Fact]
    public void Frame_Rejects_Pixel_Buffer_With_Incorrect_Length()
    {
        var exception = Assert.Throws<ArgumentException>(() => new ScrollCaptureFrame(10, 8, new byte[10 * 8 * 4 - 1]));

        Assert.Contains("BGRA32", exception.Message);
    }

    [Fact]
    public void Frame_Copies_Input_Pixel_Buffer()
    {
        var pixels = CreateDocumentPixels(startRow: 0);
        var originalFirstByte = pixels[0];
        var frame = new ScrollCaptureFrame(Width, Height, pixels);

        pixels[0] ^= byte.MaxValue;

        Assert.Equal(originalFirstByte, frame.Bgra32Pixels.Span[0]);
    }

    [Fact]
    public void FixedFooterPolicy_Rejects_A_Footer_That_Appears_During_Capture()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            ScrollCaptureFixedRegionPolicy.ResolveConsistentFooterHeight(new[] { 0, 10, 10 }));

        Assert.Contains("나타나거나 사라져", exception.Message);
    }

    [Fact]
    public void FixedFooterPolicy_Returns_The_Median_Of_Consistent_Heights()
    {
        var height = ScrollCaptureFixedRegionPolicy.ResolveConsistentFooterHeight(new[] { 9, 10, 11 });

        Assert.Equal(10, height);
    }

    [Fact]
    public void FixedFooterPolicy_Returns_Zero_When_No_Footer_Was_Detected()
    {
        var height = ScrollCaptureFixedRegionPolicy.ResolveConsistentFooterHeight(new[] { 0, 0, 0 });

        Assert.Equal(0, height);
    }

    [Fact]
    public void CalculateOutputHeight_Returns_Accumulated_New_Rows()
    {
        var outputHeight = ScrollCaptureLimits.CalculateOutputHeight(
            frameWidth: 800,
            frameHeight: 600,
            overlapHeights: new[] { 420, 420, 570 });

        Assert.Equal(990, outputHeight);
    }

    [Fact]
    public void CalculateOutputHeight_Rejects_Frame_Count_Above_Limit()
    {
        var overlaps = Enumerable.Repeat(99, ScrollCaptureLimits.MaximumFrameCount).ToArray();

        Assert.Throws<InvalidOperationException>(() => ScrollCaptureLimits.CalculateOutputHeight(100, 100, overlaps));
    }

    [Fact]
    public void ValidateFrameSize_Rejects_A_Frame_Above_The_Preallocation_Limit()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScrollCaptureLimits.ValidateFrameSize(10_000, 1_000));
    }

    [Theory]
    [InlineData(1_000_000, 1_000)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void CalculateOutputHeight_Rejects_Output_Pixel_Limit_Without_Integer_Overflow(int width, int height)
    {
        Assert.Throws<InvalidOperationException>(() => ScrollCaptureLimits.CalculateOutputHeight(width, height, Array.Empty<int>()));
    }

    [Fact]
    public void CalculateOutputHeight_Rejects_Output_Height_Above_Limit()
    {
        Assert.Throws<InvalidOperationException>(() => ScrollCaptureLimits.CalculateOutputHeight(1, ScrollCaptureLimits.MaximumOutputHeight + 1, Array.Empty<int>()));
    }

    [Fact]
    public void ValidateOutputSize_Rejects_Extreme_Values_Without_Overflow()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScrollCaptureLimits.ValidateOutputSize(int.MaxValue, long.MaxValue, frameCount: 1));
    }

    [Fact]
    public void CalculateOutputHeight_Rejects_Movement_Below_Minimum_New_Rows()
    {
        var overlapHeight = Height - ScrollCaptureLimits.MinimumNewRows + 1;

        Assert.Throws<InvalidOperationException>(() => ScrollCaptureLimits.CalculateOutputHeight(Width, Height, new[] { overlapHeight }));
    }

    private static ScrollCaptureFrame CreateDocumentFrame(int startRow, int fixedHeaderRows = 0)
    {
        return new ScrollCaptureFrame(Width, Height, CreateDocumentPixels(startRow, fixedHeaderRows));
    }

    private static ScrollCaptureFrame CreateDocumentFrameWithFixedFooter(int startRow, int fixedFooterRows)
    {
        var pixels = CreateDocumentPixels(startRow);
        for (var y = Height - fixedFooterRows; y < Height; y++)
        {
            var footerRow = y - (Height - fixedFooterRows);
            for (var x = 0; x < Width; x++)
            {
                SetPixel(
                    pixels,
                    x,
                    y,
                    blue: HashChannel(-2000 + footerRow, x, 37, 17, 11),
                    green: HashChannel(-2000 + footerRow, x, 73, 29, 19),
                    red: HashChannel(-2000 + footerRow, x, 109, 43, 23));
            }
        }

        return new ScrollCaptureFrame(Width, Height, pixels);
    }

    private static ScrollCaptureFrame CreateMostlyStaticFrame(int contentStartRow)
    {
        var pixels = new byte[Width * Height * ScrollCaptureFrame.BytesPerPixel];
        PaintRectangle(pixels, x: 0, y: 0, width: Width, height: Height, blue: 240, green: 240, red: 240);

        var movingRows = Height / 4;
        for (var y = Height - movingRows; y < Height; y++)
        {
            var contentRow = contentStartRow + y - (Height - movingRows);
            for (var x = 0; x < Width; x++)
            {
                SetPixel(
                    pixels,
                    x,
                    y,
                    blue: HashChannel(contentRow, x, 37, 17, 11),
                    green: HashChannel(contentRow, x, 73, 29, 19),
                    red: HashChannel(contentRow, x, 109, 43, 23));
            }
        }

        return new ScrollCaptureFrame(Width, Height, pixels);
    }

    private static byte[] CreateBlankPixels()
    {
        return CreateBlankPixels(Width, Height);
    }

    private static byte[] CreateBlankPixels(int width, int height)
    {
        var pixels = new byte[width * height * ScrollCaptureFrame.BytesPerPixel];
        PaintRectangle(pixels, width, x: 0, y: 0, rectangleWidth: width, rectangleHeight: height, blue: 255, green: 255, red: 255);
        return pixels;
    }

    private static ScrollCaptureFrame CreateDocumentFrame(
        int width,
        int height,
        int startRow,
        int fixedHeaderRows = 0)
    {
        return new ScrollCaptureFrame(
            width,
            height,
            CreateDocumentPixels(width, height, startRow, fixedHeaderRows));
    }

    private static byte[] CreateDocumentPixels(int startRow, int fixedHeaderRows = 0)
    {
        return CreateDocumentPixels(Width, Height, startRow, fixedHeaderRows);
    }

    private static byte[] CreateDocumentPixels(
        int width,
        int height,
        int startRow,
        int fixedHeaderRows = 0)
    {
        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++)
        {
            var contentRow = y < fixedHeaderRows ? -1000 + y : startRow + y;
            for (var x = 0; x < width; x++)
            {
                SetPixel(
                    pixels,
                    width,
                    x,
                    y,
                    blue: HashChannel(contentRow, x, 37, 17, 11),
                    green: HashChannel(contentRow, x, 73, 29, 19),
                    red: HashChannel(contentRow, x, 109, 43, 23));
            }
        }

        return pixels;
    }

    private static ScrollCaptureFrame CreateRepeatingFrame(int startRow, int patternHeight)
    {
        return CreateRepeatingFrame(Width, Height, startRow, patternHeight);
    }

    private static ScrollCaptureFrame CreateRepeatingFrame(
        int width,
        int height,
        int startRow,
        int patternHeight)
    {
        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++)
        {
            var patternRow = (startRow + y) % patternHeight;

            for (var x = 0; x < width; x++)
            {
                SetPixel(
                    pixels,
                    width,
                    x,
                    y,
                    blue: (byte)(patternRow * 23 + x * 3),
                    green: (byte)(patternRow * 41 + x * 5),
                    red: (byte)(patternRow * 67 + x * 7));
            }
        }

        return new ScrollCaptureFrame(width, height, pixels);
    }

    private static ScrollCaptureFrame CreateSparseBrowserFrame(
        int width,
        int height,
        int startRow,
        int videoSeed)
    {
        var pixels = CreateBlankPixels(width, height);

        for (var y = 0; y < height; y++)
        {
            var documentRow = startRow + y;
            if (documentRow % 40 < 2)
            {
                PaintRectangle(
                    pixels,
                    width,
                    x: 20,
                    y,
                    rectangleWidth: 180,
                    rectangleHeight: 1,
                    blue: 35,
                    green: 35,
                    red: 35);
            }

            if (documentRow % 28 < 3)
            {
                PaintRectangle(
                    pixels,
                    width,
                    x: 284,
                    y,
                    rectangleWidth: 24,
                    rectangleHeight: 1,
                    blue: 70,
                    green: 70,
                    red: 70);
            }

            if (documentRow is >= 50 and < 220)
            {
                PaintVideoFrame(
                    pixels,
                    width,
                    x: 70,
                    y,
                    rectangleWidth: 190,
                    rectangleHeight: 1,
                    frameSeed: videoSeed);
            }
        }

        return new ScrollCaptureFrame(width, height, pixels);
    }

    private static bool[] CreateRowMask(int height, int firstRow, int rowCount)
    {
        var mask = new bool[height];
        Array.Fill(mask, true, firstRow, rowCount);
        return mask;
    }

    private static byte HashChannel(int row, int column, int rowFactor, int columnFactor, int mixFactor)
    {
        var value = row * rowFactor + column * columnFactor + row * column * mixFactor;
        return (byte)(value ^ (value >> 8) ^ (value >> 16));
    }

    private static void PaintRectangle(
        byte[] pixels,
        int x,
        int y,
        int width,
        int height,
        byte blue,
        byte green,
        byte red)
    {
        PaintRectangle(pixels, Width, x, y, width, height, blue, green, red);
    }

    private static void PaintRectangle(
        byte[] pixels,
        int canvasWidth,
        int x,
        int y,
        int rectangleWidth,
        int rectangleHeight,
        byte blue,
        byte green,
        byte red)
    {
        for (var row = y; row < y + rectangleHeight; row++)
        {
            for (var column = x; column < x + rectangleWidth; column++)
            {
                SetPixel(pixels, canvasWidth, column, row, blue, green, red);
            }
        }
    }

    private static void PaintVideoFrame(
        byte[] pixels,
        int canvasWidth,
        int x,
        int y,
        int rectangleWidth,
        int rectangleHeight,
        int frameSeed)
    {
        for (var row = y; row < y + rectangleHeight; row++)
        {
            for (var column = x; column < x + rectangleWidth; column++)
            {
                SetPixel(
                    pixels,
                    canvasWidth,
                    column,
                    row,
                    blue: HashChannel(row + frameSeed * 97, column, 31, 17, 7),
                    green: HashChannel(row + frameSeed * 193, column, 43, 23, 11),
                    red: HashChannel(row + frameSeed * 389, column, 59, 29, 13));
            }
        }
    }

    private static void SetPixel(byte[] pixels, int x, int y, byte blue, byte green, byte red)
    {
        SetPixel(pixels, Width, x, y, blue, green, red);
    }

    private static void SetPixel(
        byte[] pixels,
        int canvasWidth,
        int x,
        int y,
        byte blue,
        byte green,
        byte red)
    {
        var offset = (y * canvasWidth + x) * 4;
        pixels[offset] = blue;
        pixels[offset + 1] = green;
        pixels[offset + 2] = red;
        pixels[offset + 3] = 255;
    }
}
