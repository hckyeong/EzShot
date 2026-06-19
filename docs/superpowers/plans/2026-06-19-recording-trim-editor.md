# Recording Trim Editor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 녹화 저장창 안에서 아이폰 영상 자르기처럼 앞/뒤 구간을 선택하고, 선택한 구간만 MP4 또는 GIF로 저장할 수 있게 한다.

**Architecture:** 현재 `RecordingSaveDialog`의 미리보기/저장 옵션 창을 유지하고, 미리보기 아래에 시작/끝 핸들이 있는 트림 바를 추가한다. 최종 저장은 기존 rawvideo 임시 파일을 계속 원본으로 사용하되, `FfmpegCommandBuilder`의 MP4/GIF 필터 체인에 `trim=start=...:duration=...`와 `setpts=PTS-STARTPTS`를 넣어 선택 구간만 인코딩한다. 예상 용량과 저장 진행률은 전체 녹화 시간이 아니라 선택 구간 길이를 기준으로 계산한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, FFmpeg filtergraph `trim`/`setpts`, xUnit, XAML 구조 테스트.

---

## 참고 기준

- FFmpeg 공식 필터 문서의 `trim` 필터는 영상 프레임 구간을 필터 체인에서 제한할 수 있다.
- FFmpeg 공식 필터 문서의 `setpts=PTS-STARTPTS` 예시는 필터 후 출력 타임스탬프를 0부터 다시 시작시키는 방식이다.
- FFmpeg `-ss` 입력 탐색은 포맷과 seek 지점에 따라 정확도가 달라질 수 있으므로, 이번 구현은 rawvideo 입력을 대상으로 필터 기반 구간 선택을 사용한다.

## 파일 구조

- Create: `src/EzShot.Core/Recording/RecordingTrimRange.cs`
  - 저장할 녹화 구간의 시작, 끝, 길이를 표현하고 전체 녹화 시간 안으로 정규화한다.
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
  - 기존 MP4/GIF 인자 빌더는 호환 유지하고, 트림 구간을 받는 overload를 추가한다.
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
  - MP4/GIF 필터 체인에 `trim`과 `setpts`가 올바르게 들어가는지 검증한다.
- Create: `tests/EzShot.Core.Tests/Recording/RecordingTrimRangeTests.cs`
  - 구간 정규화, 최소 길이, 예외 처리를 검증한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
  - 미리보기 아래에 트림 타임라인, 시작/끝 핸들, 선택 구간 시간 표시를 추가한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 트림 핸들 드래그, 선택 구간 갱신, 예상 용량 재계산, 미리보기 seek를 처리한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - `RecordingSaveSelection.TrimRange`를 최종 FFmpeg 인자와 저장 진행 시간에 전달한다.
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
  - 저장창에 트림 UI가 있고 저장 흐름이 선택 구간 길이를 사용하는지 문자열 회귀 테스트를 추가한다.

---

### Task 1: 트림 구간 모델 추가

**Files:**
- Create: `src/EzShot.Core/Recording/RecordingTrimRange.cs`
- Create: `tests/EzShot.Core.Tests/Recording/RecordingTrimRangeTests.cs`

- [ ] **Step 1: 실패하는 트림 구간 테스트 작성**

`tests/EzShot.Core.Tests/Recording/RecordingTrimRangeTests.cs`를 만든다.

```csharp
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingTrimRangeTests
{
    [Fact]
    public void Full_Covers_Entire_Duration()
    {
        var duration = TimeSpan.FromSeconds(12);

        var range = RecordingTrimRange.Full(duration);

        Assert.Equal(TimeSpan.Zero, range.Start);
        Assert.Equal(duration, range.End);
        Assert.Equal(duration, range.Duration);
        Assert.True(range.IsFullRange);
    }

    [Fact]
    public void Create_Clamps_Start_And_End_To_Total_Duration()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(-2),
            TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.Zero, range.Start);
        Assert.Equal(TimeSpan.FromSeconds(10), range.End);
        Assert.Equal(TimeSpan.FromSeconds(10), range.Duration);
    }

    [Fact]
    public void Create_Maintains_Minimum_Duration_When_End_Is_Before_Start()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(7),
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(7), range.Start);
        Assert.Equal(TimeSpan.FromSeconds(7.1), range.End);
        Assert.Equal(TimeSpan.FromSeconds(0.1), range.Duration);
    }

    [Fact]
    public void Create_Moves_Start_Back_When_Minimum_Duration_Would_Exceed_Total()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(9.98),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(9.9), range.Start);
        Assert.Equal(TimeSpan.FromSeconds(10), range.End);
        Assert.Equal(TimeSpan.FromSeconds(0.1), range.Duration);
    }

    [Fact]
    public void Full_Throws_For_Zero_Duration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTrimRange.Full(TimeSpan.Zero));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingTrimRangeTests
```

Expected: `RecordingTrimRange` 타입이 없어 실패한다.

- [ ] **Step 3: 트림 구간 모델 구현**

`src/EzShot.Core/Recording/RecordingTrimRange.cs`를 만든다.

```csharp
namespace EzShot.Core.Recording;

public readonly record struct RecordingTrimRange(TimeSpan Start, TimeSpan End, TimeSpan TotalDuration)
{
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMilliseconds(100);

    public TimeSpan Duration => End - Start;

    public bool IsFullRange => Start == TimeSpan.Zero && End == TotalDuration;

    public static RecordingTrimRange Full(TimeSpan totalDuration)
    {
        ValidateTotalDuration(totalDuration);
        return new RecordingTrimRange(TimeSpan.Zero, totalDuration, totalDuration);
    }

    public static RecordingTrimRange Create(TimeSpan start, TimeSpan end, TimeSpan totalDuration)
    {
        ValidateTotalDuration(totalDuration);

        var normalizedStart = Clamp(start, TimeSpan.Zero, totalDuration);
        var normalizedEnd = Clamp(end, TimeSpan.Zero, totalDuration);

        if (normalizedEnd - normalizedStart < MinimumDuration)
        {
            normalizedEnd = normalizedStart + MinimumDuration;
            if (normalizedEnd > totalDuration)
            {
                normalizedEnd = totalDuration;
                normalizedStart = totalDuration - MinimumDuration;
            }
        }

        return new RecordingTrimRange(normalizedStart, normalizedEnd, totalDuration);
    }

    private static void ValidateTotalDuration(TimeSpan totalDuration)
    {
        if (totalDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(totalDuration), "전체 녹화 시간은 0보다 커야 합니다.");
        }

        if (totalDuration < MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(totalDuration), "전체 녹화 시간은 최소 100ms 이상이어야 합니다.");
        }
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min)
        {
            return min;
        }

        if (value > max)
        {
            return max;
        }

        return value;
    }
}
```

- [ ] **Step 4: 트림 모델 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingTrimRangeTests
```

Expected: `RecordingTrimRangeTests`가 모두 통과한다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Core\Recording\RecordingTrimRange.cs tests\EzShot.Core.Tests\Recording\RecordingTrimRangeTests.cs
git commit -m "feat: add recording trim range model"
```

---

### Task 2: FFmpeg 저장 인자에 트림 필터 추가

**Files:**
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패하는 FFmpeg 트림 테스트 작성**

`tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`의 `BuildMp4Args_With_Input_FrameRate_Keeps_Input_And_Output_Rates_Separate` 아래에 추가한다.

```csharp
    [Fact]
    public void BuildMp4Args_With_TrimRange_Trims_Video_And_Rebases_Timestamps()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1.25),
            TimeSpan.FromSeconds(4.75),
            TimeSpan.FromSeconds(8));

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange);

        Assert.Contains("trim=start=1.25:duration=3.5", args);
        Assert.Contains("setpts=PTS-STARTPTS", args);
        Assert.Contains("trim=start=1.25:duration=3.5,setpts=PTS-STARTPTS,scale=1280:720", args);
        AssertAppearsBefore(args, "-i \"temp.raw\"", "-vf");
    }

    [Fact]
    public void BuildGifArgs_With_TrimRange_Trims_Before_Fps_And_Palette_Filters()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced, 128);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(9));

        var args = FfmpegCommandBuilder.BuildGifArgs(
            "temp.raw",
            "out.gif",
            rect,
            quality,
            inputFrameRate: 30,
            trimRange);

        Assert.Contains("trim=start=2:duration=3,setpts=PTS-STARTPTS,fps=12", args);
        Assert.Contains("palettegen=max_colors=128:reserve_transparent=0", args);
        AssertAppearsBefore(args, "trim=start=2:duration=3", "fps=12");
        AssertAppearsBefore(args, "setpts=PTS-STARTPTS", "palettegen");
    }
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "BuildMp4Args_With_TrimRange|BuildGifArgs_With_TrimRange"
```

Expected: 트림 구간을 받는 overload가 없어 실패한다.

- [ ] **Step 3: FFmpeg 인자 빌더 구현**

`src/EzShot.Core/Recording/FfmpegCommandBuilder.cs` 상단에 추가한다.

```csharp
using System.Globalization;
```

기존 overload는 유지하고, 아래 overload와 helper를 추가한다.

```csharp
    public static string BuildMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality,
        int inputFrameRate,
        RecordingTrimRange trimRange)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var videoFilter = BuildMp4VideoFilter(quality, trimRange);

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset veryfast",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildGifArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        GifQuality quality,
        int inputFrameRate,
        RecordingTrimRange trimRange)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateGifQuality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var scale = $"scale={quality.Width}:{quality.Height}:flags=lanczos";
        var paletteGenerator = $"palettegen=max_colors={quality.PaletteColorCount}:reserve_transparent=0";
        var filter = string.Join(
            string.Empty,
            $"{BuildTrimFilterPrefix(trimRange)}fps={quality.Fps},{scale},format=rgb24,split[s0][s1];",
            $"[s0]{paletteGenerator}[p];",
            "[s1][p]paletteuse=dither=bayer:diff_mode=rectangle");

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            $"-filter_complex {Quote(filter)}",
            "-gifflags +offsetting+transdiff",
            Quote(outputPath)
        });
    }

    private static string BuildMp4VideoFilter(Mp4Quality quality, RecordingTrimRange? trimRange = null)
    {
        var trimPrefix = trimRange is null
            ? string.Empty
            : BuildTrimFilterPrefix(trimRange.Value);

        return $"{trimPrefix}scale={quality.Width}:{quality.Height}:flags=lanczos,pad=ceil(iw/2)*2:ceil(ih/2)*2";
    }

    private static string BuildTrimFilterPrefix(RecordingTrimRange trimRange)
    {
        return trimRange.IsFullRange
            ? string.Empty
            : $"trim=start={FormatFilterSeconds(trimRange.Start)}:duration={FormatFilterSeconds(trimRange.Duration)},setpts=PTS-STARTPTS,";
    }

    private static string FormatFilterSeconds(TimeSpan value)
    {
        return value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static void ValidateTrimRange(RecordingTrimRange trimRange, string parameterName)
    {
        if (trimRange.Duration < RecordingTrimRange.MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(parameterName, "저장 구간은 최소 100ms 이상이어야 합니다.");
        }
    }
```

기존 `BuildMp4Args(..., int inputFrameRate)` 내부의 `videoFilter` 생성은 아래처럼 바꿔 중복을 줄인다.

```csharp
        var videoFilter = BuildMp4VideoFilter(quality);
```

- [ ] **Step 4: FFmpeg 트림 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: 기존 FFmpeg 테스트와 새 트림 테스트가 모두 통과한다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Core\Recording\FfmpegCommandBuilder.cs tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs
git commit -m "feat: add ffmpeg trim filters for recording save"
```

---

### Task 3: 저장창 내부에 A안 트림 UI 추가

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패하는 저장창 UI 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`의 `RecordingSaveDialog_Uses_Manual_Save_Quality_Controls` 아래에 추가한다.

```csharp
    [Fact]
    public void RecordingSaveDialog_Contains_Integrated_Trim_Timeline()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.Contains("TrimTimelineCanvas", xaml);
        Assert.Contains("TrimStartThumb", xaml);
        Assert.Contains("TrimEndThumb", xaml);
        Assert.Contains("TrimSelectedRangeRectangle", xaml);
        Assert.Contains("TrimRangeText", xaml);
        Assert.Contains("SelectedTrimRange", code);
        Assert.Contains("InitializeTrimControls", code);
        Assert.Contains("TrimStartThumb_DragDelta", code);
        Assert.Contains("TrimEndThumb_DragDelta", code);
        Assert.Contains("UpdateTrimRangeFromThumbs", code);
        Assert.Contains("SeekPreviewToTrimStart", code);
    }
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Contains_Integrated_Trim_Timeline
```

Expected: 트림 UI 이름들이 아직 없어 실패한다.

- [ ] **Step 3: XAML에 트림 타임라인 추가**

`RecordingSaveDialog.xaml`에서 `PreviewViewport` Grid 아래, 같은 왼쪽 `StackPanel` 안에 추가한다.

```xml
                <StackPanel Spacing="6">
                    <Grid
                        x:Name="TrimTimelineHost"
                        Height="58"
                        Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
                        BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                        BorderThickness="1"
                        CornerRadius="6">
                        <Canvas
                            x:Name="TrimTimelineCanvas"
                            Height="58"
                            SizeChanged="TrimTimelineCanvas_SizeChanged">
                            <Rectangle
                                x:Name="TrimFullRangeRectangle"
                                Canvas.Left="12"
                                Canvas.Top="25"
                                Height="8"
                                RadiusX="4"
                                RadiusY="4"
                                Fill="#444A52" />
                            <Rectangle
                                x:Name="TrimSelectedRangeRectangle"
                                Canvas.Top="22"
                                Height="14"
                                RadiusX="4"
                                RadiusY="4"
                                Fill="#50BDF2" />
                            <Thumb
                                x:Name="TrimStartThumb"
                                Width="18"
                                Height="44"
                                Canvas.Top="7"
                                DragDelta="TrimStartThumb_DragDelta" />
                            <Thumb
                                x:Name="TrimEndThumb"
                                Width="18"
                                Height="44"
                                Canvas.Top="7"
                                DragDelta="TrimEndThumb_DragDelta" />
                        </Canvas>
                    </Grid>
                    <TextBlock
                        x:Name="TrimRangeText"
                        Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                        TextWrapping="Wrap" />
                </StackPanel>
```

- [ ] **Step 4: 코드 비하인드에 트림 상태와 public 선택값 추가**

`RecordingSaveDialog.xaml.cs` 필드에 추가한다.

```csharp
    private const double TrimTimelineHorizontalPadding = 12d;

    private RecordingTrimRange _trimRange;
```

생성자에서 `_duration` 할당 뒤에 추가한다.

```csharp
        _trimRange = RecordingTrimRange.Full(_duration);
```

생성자에서 `UpdateEstimate();` 앞에 추가한다.

```csharp
        InitializeTrimControls();
```

public property를 추가한다.

```csharp
    public RecordingTrimRange SelectedTrimRange => _trimRange;
```

- [ ] **Step 5: 트림 타임라인 메서드 구현**

`RecordingSaveDialog.xaml.cs`에 아래 메서드들을 추가한다.

```csharp
    private void InitializeTrimControls()
    {
        UpdateTrimVisuals();
        UpdateTrimText();
    }

    private void TrimTimelineCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTrimVisuals();
    }

    private void TrimStartThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        MoveTrimThumb(TrimStartThumb, e.HorizontalChange, isStartThumb: true);
        UpdateTrimRangeFromThumbs();
        SeekPreviewToTrimStart();
    }

    private void TrimEndThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        MoveTrimThumb(TrimEndThumb, e.HorizontalChange, isStartThumb: false);
        UpdateTrimRangeFromThumbs();
    }

    private void MoveTrimThumb(Thumb thumb, double horizontalChange, bool isStartThumb)
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0)
        {
            return;
        }

        var currentLeft = Canvas.GetLeft(thumb);
        if (double.IsNaN(currentLeft))
        {
            currentLeft = isStartThumb
                ? TrimTimelineHorizontalPadding
                : TrimTimelineHorizontalPadding + timelineWidth;
        }

        var nextLeft = currentLeft + horizontalChange;
        var minLeft = TrimTimelineHorizontalPadding;
        var maxLeft = TrimTimelineHorizontalPadding + timelineWidth;

        if (isStartThumb)
        {
            maxLeft = Canvas.GetLeft(TrimEndThumb) - TimeToPixels(RecordingTrimRange.MinimumDuration);
        }
        else
        {
            minLeft = Canvas.GetLeft(TrimStartThumb) + TimeToPixels(RecordingTrimRange.MinimumDuration);
        }

        Canvas.SetLeft(thumb, Math.Clamp(nextLeft, minLeft, maxLeft));
    }

    private void UpdateTrimRangeFromThumbs()
    {
        var start = PixelsToTime(Canvas.GetLeft(TrimStartThumb) - TrimTimelineHorizontalPadding);
        var end = PixelsToTime(Canvas.GetLeft(TrimEndThumb) - TrimTimelineHorizontalPadding);
        _trimRange = RecordingTrimRange.Create(start, end, _duration);
        UpdateTrimVisuals();
        UpdateTrimText();
        UpdateEstimate();
    }

    private void UpdateTrimVisuals()
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0)
        {
            return;
        }

        var startLeft = TrimTimelineHorizontalPadding + TimeToPixels(_trimRange.Start);
        var endLeft = TrimTimelineHorizontalPadding + TimeToPixels(_trimRange.End);

        TrimFullRangeRectangle.Width = timelineWidth;
        Canvas.SetLeft(TrimStartThumb, startLeft);
        Canvas.SetLeft(TrimEndThumb, endLeft);
        Canvas.SetLeft(TrimSelectedRangeRectangle, startLeft);
        TrimSelectedRangeRectangle.Width = Math.Max(0, endLeft - startLeft);
    }

    private void UpdateTrimText()
    {
        TrimRangeText.Text = $"선택 구간: {FormatDuration(_trimRange.Start)} - {FormatDuration(_trimRange.End)} / 저장 길이 {FormatDuration(_trimRange.Duration)}";
    }

    private void SeekPreviewToTrimStart()
    {
        if (PreviewPlayer.MediaPlayer is not null)
        {
            PreviewPlayer.MediaPlayer.Position = _trimRange.Start;
        }
    }

    private double GetTrimTimelineWidth()
    {
        return Math.Max(0, TrimTimelineCanvas.ActualWidth - (TrimTimelineHorizontalPadding * 2));
    }

    private double TimeToPixels(TimeSpan value)
    {
        if (_duration <= TimeSpan.Zero)
        {
            return 0;
        }

        return GetTrimTimelineWidth() * value.TotalSeconds / _duration.TotalSeconds;
    }

    private TimeSpan PixelsToTime(double pixels)
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0 || _duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var normalized = Math.Clamp(pixels / timelineWidth, 0, 1);
        return TimeSpan.FromSeconds(_duration.TotalSeconds * normalized);
    }
```

- [ ] **Step 6: 예상 용량을 선택 구간 기준으로 변경**

`UpdateEstimate()`에서 `_duration`으로 계산하던 부분을 `_trimRange.Duration`으로 바꾼다.

```csharp
            var bytes = RecordingSizeEstimator.EstimateMp4Bytes(selection.Mp4Quality, _trimRange.Duration);
```

GIF도 같은 방식으로 바꾼다.

```csharp
        var range = RecordingSizeEstimator.EstimateGifBytesRange(selection.GifQuality, _trimRange.Duration);
```

- [ ] **Step 7: UI 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Contains_Integrated_Trim_Timeline
```

Expected: 저장창 트림 UI 테스트가 통과한다.

- [ ] **Step 8: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingSaveDialog.xaml src\EzShot.App\Views\RecordingSaveDialog.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: add trim timeline to recording save dialog"
```

---

### Task 4: 저장 흐름에 선택 구간 연결

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패하는 저장 흐름 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`에 추가한다.

```csharp
    [Fact]
    public void RecordingPage_Uses_Selected_Trim_Range_For_Final_Save_And_Progress()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var buildMethod = ExtractMethod(code, "private static string BuildFfmpegArguments");
        var prepareMethod = ExtractMethod(code, "private async Task<PreparedRecordingSave?> PrepareRecordingSaveAsync");

        Assert.Contains("dialog.SelectedTrimRange", prepareMethod);
        Assert.Contains("selection.TrimRange.Duration", prepareMethod);
        Assert.Contains("selection.TrimRange", buildMethod);
        Assert.Contains("BuildGifArgs(rawVideoPath, outputPath, sourceRect, selection.GifQuality, sourceFrameRate, selection.TrimRange)", buildMethod);
        Assert.Contains("BuildMp4Args(rawVideoPath, outputPath, sourceRect, selection.Mp4Quality, sourceFrameRate, selection.TrimRange)", buildMethod);
    }
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingPage_Uses_Selected_Trim_Range_For_Final_Save_And_Progress
```

Expected: `SelectedTrimRange`와 `TrimRange` 연결이 없어 실패한다.

- [ ] **Step 3: `RecordingSaveSelection`에 트림 구간 추가**

`RecordingSaveDialog.xaml.cs` 하단의 `RecordingSaveSelection` record를 아래처럼 바꾼다.

```csharp
public sealed record RecordingSaveSelection(
    RecordingSaveFormat Format,
    RecordingResolutionScale ResolutionScale,
    int OutputFrameRate,
    int VideoBitrateBitsPerSecond,
    RecordingTrimRange TrimRange,
    Mp4Quality Mp4Quality,
    GifQuality GifQuality)
```

`ForMp4`와 `ForGif` 시그니처에 `RecordingTrimRange trimRange`를 추가하고 생성자 인자에 전달한다.

```csharp
    public static RecordingSaveSelection ForMp4(
        RecordingResolutionScale resolutionScale,
        int outputFrameRate,
        int videoBitrateBitsPerSecond,
        RecordingTrimRange trimRange,
        Mp4Quality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Mp4,
            resolutionScale,
            outputFrameRate,
            videoBitrateBitsPerSecond,
            trimRange,
            quality,
            default);
    }

    public static RecordingSaveSelection ForGif(
        RecordingResolutionScale resolutionScale,
        int outputFrameRate,
        RecordingTrimRange trimRange,
        GifQuality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Gif,
            resolutionScale,
            outputFrameRate,
            0,
            trimRange,
            default,
            quality);
    }
```

- [ ] **Step 4: `CreateSelection()`에서 현재 트림 구간 전달**

`RecordingSaveDialog.CreateSelection()`의 factory 호출을 수정한다.

```csharp
            ? RecordingSaveSelection.ForGif(
                SelectedResolutionScale,
                SelectedOutputFrameRate,
                _trimRange,
                RecordingSaveQualityFactory.CreateGifQuality(
                    _sourceRect,
                    SelectedResolutionScale,
                    SelectedOutputFrameRate,
                    _sourceFrameRate,
                    SelectedGifPaletteColorCount))
            : RecordingSaveSelection.ForMp4(
                SelectedResolutionScale,
                SelectedOutputFrameRate,
                SelectedBitrateBitsPerSecond,
                _trimRange,
                RecordingSaveQualityFactory.CreateMp4Quality(
                    _sourceRect,
                    SelectedResolutionScale,
                    SelectedOutputFrameRate,
                    _sourceFrameRate,
                    SelectedBitrateBitsPerSecond,
                    _includeSystemAudio));
```

- [ ] **Step 5: 최종 FFmpeg 인자에 트림 구간 전달**

`RecordingPage.BuildFfmpegArguments()`를 수정한다.

```csharp
        return selection.Format == RecordingSaveFormat.Gif
            ? FfmpegCommandBuilder.BuildGifArgs(rawVideoPath, outputPath, sourceRect, selection.GifQuality, sourceFrameRate, selection.TrimRange)
            : FfmpegCommandBuilder.BuildMp4Args(rawVideoPath, outputPath, sourceRect, selection.Mp4Quality, sourceFrameRate, selection.TrimRange);
```

- [ ] **Step 6: 저장 진행률 기준 시간을 선택 구간으로 변경**

`PrepareRecordingSaveAsync()`에서 `PreparedRecordingSave`를 만들 때 `actualDuration` 대신 `selection.TrimRange.Duration`을 전달한다.

```csharp
                return new PreparedRecordingSave(
                    outputPath,
                    selection,
                    sourceFrameRate,
                    selection.TrimRange.Duration,
                    ffmpegArguments,
                    dialog.PreviewPath);
```

- [ ] **Step 7: 저장 흐름 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RecordingPage_Uses_Selected_Trim_Range_For_Final_Save_And_Progress|RecordingSaveDialog_Uses_Manual_Save_Quality_Controls"
```

Expected: 저장 흐름과 기존 수동 품질 테스트가 통과한다.

- [ ] **Step 8: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingSaveDialog.xaml.cs src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: save selected recording trim range"
```

---

### Task 5: 통합 검증

**Files:**
- Verify only.

- [ ] **Step 1: Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 Core 테스트가 통과한다.

- [ ] **Step 2: Infrastructure 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 Infrastructure 테스트가 통과한다.

- [ ] **Step 3: 솔루션 빌드**

Run:

```powershell
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: 오류 0개로 빌드가 통과한다.

- [ ] **Step 4: 수동 확인**

Visual Studio에서 EzShot을 실행하고 아래를 확인한다.

1. 영역 녹화 또는 선택 모니터 녹화를 시작한다.
2. `Esc`로 녹화를 중지한다.
3. 녹화 저장창이 뜨고, 미리보기 아래에 트림 타임라인이 보인다.
4. 시작 핸들을 오른쪽으로 옮기면 선택 구간 시작 시간이 증가하고 예상 용량이 줄어든다.
5. 끝 핸들을 왼쪽으로 옮기면 선택 구간 종료 시간이 감소하고 예상 용량이 줄어든다.
6. MP4로 저장하면 선택 구간만 재생되는 파일이 생성된다.
7. GIF로 저장하면 선택 구간만 포함된 GIF가 생성된다.
8. 저장 중 진행창의 퍼센트가 선택 구간 길이를 기준으로 자연스럽게 증가한다.
9. 저장 성공 후 저장 폴더가 자동으로 열린다.
10. 저장 위치 선택에서 취소하면 녹화 저장창은 닫히지 않고, 선택했던 트림 구간도 유지된다.

- [ ] **Step 5: 최종 상태 확인**

Run:

```powershell
git status --short
```

Expected: 구현 커밋이 모두 만들어졌고, 기존에 있던 `Backup/`, `UpgradeLog.htm` 외에는 의도하지 않은 변경이 없다.

---

## Self-Review

- Spec coverage: A안인 “녹화 저장창 안에 바로 넣기” 구조를 따른다. 미리보기 아래 트림 타임라인, 선택 구간 예상 용량, 최종 MP4/GIF 저장 구간 반영, 진행률 기준 시간 변경이 모두 작업으로 분리되어 있다.
- Placeholder scan: 미완료 지시어와 추상적인 처리 지시는 사용하지 않았다.
- Type consistency: `RecordingTrimRange`, `SelectedTrimRange`, `RecordingSaveSelection.TrimRange`, `BuildMp4Args(..., trimRange)`, `BuildGifArgs(..., trimRange)`가 도입 순서대로 정의되고 이후 태스크에서 같은 이름으로 사용된다.
