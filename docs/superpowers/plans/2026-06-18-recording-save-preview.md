# Recording Save Preview Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 녹화 중지 후 저장창을 즉시 열고, 저장 전에 비동기 미리보기 MP4를 재생할 수 있게 만든다.

**Architecture:** 원본 `.raw` 녹화 파일은 최종 저장의 기준으로 유지한다. 저장창은 즉시 표시하고, `RecordingPreviewService`가 백그라운드에서 저용량 임시 MP4를 생성한 뒤 `RecordingSaveDialog`의 `MediaPlayerElement`에 연결한다. 최종 MP4/GIF 저장은 기존 저장 경로 선택 흐름을 유지하되, 저장 성공 후 최근 저장 폴더를 갱신한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK `MediaPlayerElement`, FFmpeg, xUnit

---

## File Structure

- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
  - 미리보기 MP4 생성용 FFmpeg 인자 빌더를 추가한다.
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
  - 미리보기 MP4 인자 검증 테스트를 추가한다.
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs`
  - `IRecordingProcessRunner` 인터페이스를 구현하게 한다.
- Create: `src/EzShot.Infrastructure/Recording/IRecordingProcessRunner.cs`
  - FFmpeg 실행기를 테스트 가능한 의존성으로 분리한다.
- Modify: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`
  - `.preview.mp4` 임시 경로 생성을 추가한다.
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/TempRecordingStoreTests.cs`
  - 미리보기 임시 경로 생성 테스트를 추가한다.
- Create: `src/EzShot.Infrastructure/Recording/RecordingPreviewService.cs`
  - rawvideo 파일을 재생 가능한 임시 MP4로 변환한다.
- Create: `tests/EzShot.Infrastructure.Tests/Recording/RecordingPreviewServiceTests.cs`
  - 미리보기 서비스의 인자 전달, 실패 시 정리 동작을 검증한다.
- Modify: `src/EzShot.App/Services/AppServices.cs`
  - 미리보기 서비스 팩토리와 최근 저장 폴더 상태를 제공한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
  - 미리보기 플레이어, 상태 텍스트, 최근 저장 폴더 버튼을 추가한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 비동기 미리보기 생성, 플레이어 연결, 최근 저장 폴더 열기를 구현한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 저장창에 미리보기 생성 함수를 전달하고, 저장 성공 후 최근 저장 폴더를 갱신한다.
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
  - 저장창 UI와 저장 흐름 구조를 문자열 기반 회귀 테스트로 검증한다.

---

### Task 1: Add FFmpeg Preview MP4 Arguments

**Files:**
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`

- [ ] **Step 1: Write the failing tests**

Append these tests to `FfmpegCommandBuilderTests` before `AssertAppearsBefore`:

```csharp
    [Fact]
    public void BuildPreviewMp4Args_Uses_Raw_Input_And_Fast_Low_Cost_Output()
    {
        var rect = new ScreenRect(10, 20, 1920, 1080);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 1920x1080", args);
        AssertAppearsBefore(args, "-r 30", "-i \"temp.raw\"");
        Assert.Contains("-c:v libx264", args);
        Assert.Contains("-preset ultrafast", args);
        Assert.Contains("-crf 30", args);
        Assert.Contains("-r 15", args);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("pad=ceil(iw/2)*2:ceil(ih/2)*2", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("-an", args);
        Assert.Contains("\"preview.mp4\"", args);
    }

    [Fact]
    public void BuildPreviewMp4Args_Does_Not_Upscale_Small_Recordings()
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 12);

        Assert.Contains("scale=640:360", args);
        Assert.Contains("-r 12", args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildPreviewMp4Args_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", outputPath, rect, 15));

        Assert.Equal("outputPath", exception.ParamName);
    }
```

- [ ] **Step 2: Run the tests to verify failure**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: fail because `BuildPreviewMp4Args` does not exist.

- [ ] **Step 3: Implement preview argument builder**

Add this method and helpers to `FfmpegCommandBuilder`:

```csharp
    public static string BuildPreviewMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        int inputFrameRate)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));

        var previewFps = Math.Min(inputFrameRate, 15);
        var (width, height) = FitWithin(sourceRect.Width, sourceRect.Height, 1280, 720);
        (width, height) = EnsureEvenDimensions(width, height);
        var videoFilter = $"scale={width}:{height}:flags=fast_bilinear,pad=ceil(iw/2)*2:ceil(ih/2)*2";

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset ultrafast",
            "-crf 30",
            $"-r {previewFps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            "-an",
            Quote(outputPath)
        });
    }

    private static (int Width, int Height) FitWithin(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
    {
        if (sourceWidth <= maxWidth && sourceHeight <= maxHeight)
        {
            return (sourceWidth, sourceHeight);
        }

        var scale = Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        return (Math.Max(1, (int)Math.Round(sourceWidth * scale)), Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    private static (int Width, int Height) EnsureEvenDimensions(int width, int height)
    {
        return (MakeEven(width), MakeEven(height));
    }

    private static int MakeEven(int value)
    {
        if (value <= 2)
        {
            return 2;
        }

        return value % 2 == 0 ? value : value - 1;
    }
```

- [ ] **Step 4: Run the tests to verify pass**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: all `FfmpegCommandBuilderTests` pass.

- [ ] **Step 5: Commit**

```powershell
git add src\EzShot.Core\Recording\FfmpegCommandBuilder.cs tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs
git commit -m "feat: add recording preview ffmpeg args"
```

---

### Task 2: Add Preview Temp Path And Preview Service

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/IRecordingProcessRunner.cs`
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs`
- Modify: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`
- Create: `src/EzShot.Infrastructure/Recording/RecordingPreviewService.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/TempRecordingStoreTests.cs`
- Create: `tests/EzShot.Infrastructure.Tests/Recording/RecordingPreviewServiceTests.cs`

- [ ] **Step 1: Write the failing temp-store test**

Append this test to `TempRecordingStoreTests`:

```csharp
    [Fact]
    public void CreatePreviewVideoPath_Creates_Directory_And_Returns_Unique_Preview_Paths()
    {
        var directory = Path.Combine(_testDirectory, "recordings");
        var store = new TempRecordingStore(directory);

        var firstPath = store.CreatePreviewVideoPath();
        var secondPath = store.CreatePreviewVideoPath();

        Assert.NotEqual(firstPath, secondPath);
        Assert.StartsWith(directory, firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".preview.mp4", firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(directory));
    }
```

- [ ] **Step 2: Write the failing preview service tests**

Create `tests/EzShot.Infrastructure.Tests/Recording/RecordingPreviewServiceTests.cs`:

```csharp
using EzShot.Core.Capture;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class RecordingPreviewServiceTests : IDisposable
{
    private readonly string _testDirectory;

    public RecordingPreviewServiceTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task CreatePreviewAsync_Runs_Ffmpeg_With_Preview_Arguments_And_Returns_Path()
    {
        var runner = new FakeRecordingProcessRunner();
        var store = new TempRecordingStore(_testDirectory);
        var service = new RecordingPreviewService(store, runner);
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var previewPath = await service.CreatePreviewAsync(
            "capture.raw",
            rect,
            sourceFrameRate: 30,
            CancellationToken.None);

        Assert.EndsWith(".preview.mp4", previewPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"capture.raw\"", runner.Arguments);
        Assert.Contains($"\"{previewPath}\"", runner.Arguments);
        Assert.Contains("-preset ultrafast", runner.Arguments);
    }

    [Fact]
    public async Task CreatePreviewAsync_Deletes_Preview_File_When_Ffmpeg_Fails()
    {
        var runner = new FakeRecordingProcessRunner
        {
            OnRun = arguments =>
            {
                var outputPath = arguments.Split('"', StringSplitOptions.RemoveEmptyEntries).Last();
                File.WriteAllText(outputPath, "partial");
                throw new InvalidOperationException("preview failed");
            }
        };
        var store = new TempRecordingStore(_testDirectory);
        var service = new RecordingPreviewService(store, runner);
        var rect = new ScreenRect(0, 0, 640, 360);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreatePreviewAsync("capture.raw", rect, 15, CancellationToken.None));

        Assert.False(Directory.EnumerateFiles(_testDirectory, "*.preview.mp4").Any());
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    private sealed class FakeRecordingProcessRunner : IRecordingProcessRunner
    {
        public string Arguments { get; private set; } = string.Empty;
        public Action<string>? OnRun { get; init; }

        public Task RunAsync(string arguments, CancellationToken cancellationToken)
        {
            Arguments = arguments;
            OnRun?.Invoke(arguments);
            return Task.CompletedTask;
        }
    }
}
```

- [ ] **Step 3: Run the tests to verify failure**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "TempRecordingStoreTests|RecordingPreviewServiceTests"
```

Expected: fail because `CreatePreviewVideoPath`, `IRecordingProcessRunner`, and `RecordingPreviewService` do not exist.

- [ ] **Step 4: Add the runner interface**

Create `src/EzShot.Infrastructure/Recording/IRecordingProcessRunner.cs`:

```csharp
namespace EzShot.Infrastructure.Recording;

public interface IRecordingProcessRunner
{
    Task RunAsync(string arguments, CancellationToken cancellationToken);
}
```

Modify `FfmpegProcessRunner` declaration:

```csharp
public sealed class FfmpegProcessRunner : IRecordingProcessRunner
```

- [ ] **Step 5: Add preview path creation**

Add this method to `TempRecordingStore`:

```csharp
    public string CreatePreviewVideoPath()
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.preview.mp4");
        DeleteIfExists(path);

        return path;
    }
```

- [ ] **Step 6: Add the preview service**

Create `src/EzShot.Infrastructure/Recording/RecordingPreviewService.cs`:

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed class RecordingPreviewService
{
    private readonly TempRecordingStore _recordingStore;
    private readonly IRecordingProcessRunner _processRunner;

    public RecordingPreviewService(TempRecordingStore recordingStore, IRecordingProcessRunner processRunner)
    {
        _recordingStore = recordingStore ?? throw new ArgumentNullException(nameof(recordingStore));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<string> CreatePreviewAsync(
        string rawVideoPath,
        ScreenRect sourceRect,
        int sourceFrameRate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawVideoPath))
        {
            throw new ArgumentException("원본 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(rawVideoPath));
        }

        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "FPS는 0보다 커야 합니다.");
        }

        var previewPath = _recordingStore.CreatePreviewVideoPath();
        var arguments = FfmpegCommandBuilder.BuildPreviewMp4Args(
            rawVideoPath,
            previewPath,
            sourceRect,
            sourceFrameRate);

        try
        {
            await _processRunner.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
            return previewPath;
        }
        catch
        {
            _recordingStore.DeleteIfExists(previewPath);
            throw;
        }
    }
}
```

- [ ] **Step 7: Run the tests to verify pass**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "TempRecordingStoreTests|RecordingPreviewServiceTests"
```

Expected: selected tests pass.

- [ ] **Step 8: Commit**

```powershell
git add src\EzShot.Infrastructure\Recording tests\EzShot.Infrastructure.Tests\Recording
git commit -m "feat: add recording preview service"
```

---

### Task 3: Wire Preview Service And Recent Folder State

**Files:**
- Modify: `src/EzShot.App/Services/AppServices.cs`

- [ ] **Step 1: Write no new test for static app service**

This file is covered by the app flow tests in Task 5. Keep this step explicit so the implementation stays small.

- [ ] **Step 2: Add recent folder state and preview factory**

Modify `AppServices` by adding these members:

```csharp
    public static string? LastRecordingSaveDirectory { get; set; }

    public static RecordingPreviewService? CreateRecordingPreviewService()
    {
        return FfmpegPath is null
            ? null
            : new RecordingPreviewService(
                RecordingStore,
                new FfmpegProcessRunner(FfmpegPath));
    }
```

- [ ] **Step 3: Build the app project**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: build succeeds or fails only for existing Windows App SDK sandbox access. If sandbox blocks SDK access, rerun outside sandbox.

- [ ] **Step 4: Commit**

```powershell
git add src\EzShot.App\Services\AppServices.cs
git commit -m "feat: expose recording preview app services"
```

---

### Task 4: Expand Recording Save Dialog UI And Behavior

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`

- [ ] **Step 1: Replace the dialog XAML**

Replace `RecordingSaveDialog.xaml` content with:

```xml
<?xml version="1.0" encoding="utf-8" ?>
<ContentDialog
    x:Class="EzShot.App.Views.RecordingSaveDialog"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="녹화 저장"
    CloseButtonText="취소"
    DefaultButton="Primary"
    FontFamily="{StaticResource AppFontFamily}"
    MinWidth="900"
    PrimaryButtonText="저장 위치 선택">
    <Grid RowSpacing="16">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
        </Grid.RowDefinitions>

        <Grid ColumnSpacing="18">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="1.35*" />
                <ColumnDefinition Width="0.9*" />
            </Grid.ColumnDefinitions>

            <StackPanel Grid.Column="0" Spacing="8">
                <TextBlock
                    FontWeight="SemiBold"
                    Text="미리보기" />
                <Grid
                    MinHeight="260"
                    Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    BorderThickness="1"
                    CornerRadius="8">
                    <MediaPlayerElement
                        x:Name="PreviewPlayer"
                        AreTransportControlsEnabled="True"
                        AutoPlay="False"
                        Visibility="Collapsed" />
                    <TextBlock
                        x:Name="PreviewStatusText"
                        Margin="18"
                        HorizontalAlignment="Center"
                        VerticalAlignment="Center"
                        Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                        Text="미리보기 생성 중..."
                        TextAlignment="Center"
                        TextWrapping="Wrap" />
                </Grid>
            </StackPanel>

            <StackPanel Grid.Column="1" Spacing="16">
                <TextBlock
                    x:Name="DurationText"
                    FontWeight="SemiBold"
                    TextWrapping="Wrap" />

                <ComboBox
                    x:Name="FormatComboBox"
                    MinWidth="280"
                    Header="파일 형식"
                    SelectedIndex="0">
                    <ComboBoxItem Content="MP4 동영상 (*.mp4)" />
                    <ComboBoxItem Content="GIF 이미지 (*.gif)" />
                </ComboBox>

                <ComboBox
                    x:Name="PresetComboBox"
                    MinWidth="280"
                    Header="품질 프리셋"
                    SelectedIndex="1">
                    <ComboBoxItem Content="작은 용량" />
                    <ComboBoxItem Content="균형" />
                    <ComboBoxItem Content="고화질" />
                </ComboBox>

                <StackPanel Spacing="6">
                    <TextBlock
                        x:Name="QualitySummaryText"
                        Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                        TextWrapping="Wrap" />
                    <TextBlock
                        x:Name="EstimatedSizeText"
                        FontSize="18"
                        FontWeight="SemiBold"
                        TextWrapping="Wrap" />
                    <TextBlock
                        x:Name="AudioPolicyText"
                        Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                        TextWrapping="Wrap" />
                </StackPanel>

                <Button
                    x:Name="OpenLastFolderButton"
                    Click="OpenLastFolderButton_Click"
                    Content="최근 저장 폴더 열기"
                    HorizontalAlignment="Left" />

                <TextBlock
                    x:Name="FolderStatusText"
                    Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                    TextWrapping="Wrap" />
            </StackPanel>
        </Grid>
    </Grid>
</ContentDialog>
```

- [ ] **Step 2: Update dialog constructor and preview fields**

Add these `using` statements to `RecordingSaveDialog.xaml.cs`:

```csharp
using Microsoft.UI.Xaml;
using System.Diagnostics;
using Windows.Media.Core;
using Windows.Storage;
```

Add fields:

```csharp
    private readonly Func<CancellationToken, Task<string>> _createPreviewAsync;
    private readonly string? _lastRecordingSaveDirectory;
    private readonly CancellationTokenSource _previewCancellation = new();

    private string? _previewPath;
```

Change constructor signature:

```csharp
    public RecordingSaveDialog(
        TimeSpan duration,
        ScreenRect sourceRect,
        bool includeSystemAudio,
        Func<CancellationToken, Task<string>> createPreviewAsync,
        string? lastRecordingSaveDirectory)
```

Inside the constructor, assign the new dependencies:

```csharp
        _createPreviewAsync = createPreviewAsync ?? throw new ArgumentNullException(nameof(createPreviewAsync));
        _lastRecordingSaveDirectory = lastRecordingSaveDirectory;
```

After `UpdateEstimate();`, add:

```csharp
        Loaded += RecordingSaveDialog_Loaded;
        Closed += RecordingSaveDialog_Closed;
        OpenLastFolderButton.IsEnabled = CanOpenFolder(_lastRecordingSaveDirectory);
```

Add property:

```csharp
    public string? PreviewPath => _previewPath;
```

- [ ] **Step 3: Add preview loading and folder opening methods**

Add these methods inside `RecordingSaveDialog`:

```csharp
    private void RecordingSaveDialog_Loaded(object sender, RoutedEventArgs e)
    {
        _ = LoadPreviewAsync();
    }

    private void RecordingSaveDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _previewCancellation.Cancel();
        PreviewPlayer.Source = null;
        _previewCancellation.Dispose();
    }

    private async Task LoadPreviewAsync()
    {
        PreviewPlayer.Visibility = Visibility.Collapsed;
        PreviewStatusText.Visibility = Visibility.Visible;
        PreviewStatusText.Text = "미리보기 생성 중...";

        try
        {
            _previewPath = await _createPreviewAsync(_previewCancellation.Token);
            var file = await StorageFile.GetFileFromPathAsync(_previewPath);
            PreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
            PreviewPlayer.Visibility = Visibility.Visible;
            PreviewStatusText.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (_previewCancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewStatusText.Visibility = Visibility.Visible;
            PreviewStatusText.Text = $"미리보기를 생성할 수 없습니다. 저장은 계속 진행할 수 있습니다.{Environment.NewLine}{ex.Message}";
        }
    }

    private void OpenLastFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenFolder(_lastRecordingSaveDirectory))
        {
            FolderStatusText.Text = "최근 저장 폴더가 없습니다.";
            OpenLastFolderButton.IsEnabled = false;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _lastRecordingSaveDirectory!,
                UseShellExecute = true
            });
            FolderStatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            FolderStatusText.Text = $"저장 폴더를 열 수 없습니다. {ex.Message}";
        }
    }

    private static bool CanOpenFolder(string? folderPath)
    {
        return !string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath);
    }
```

- [ ] **Step 4: Replace broken Korean display strings if present**

Ensure these methods return readable Korean strings:

```csharp
    private static string FormatMp4Summary(Mp4Quality quality)
    {
        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, 영상 {quality.VideoBitrateBitsPerSecond / 1_000_000d:F1} Mbps";
    }

    private static string FormatGifSummary(GifQuality quality)
    {
        var palette = quality.PaletteQuality switch
        {
            GifPaletteQuality.SmallSize => "작은 용량 팔레트",
            GifPaletteQuality.HighQuality => "고화질 팔레트",
            _ => "균형 팔레트"
        };

        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, {palette}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}시간 {duration.Minutes}분 {duration.Seconds}초";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}분 {duration.Seconds}초";
        }

        return $"{duration.Seconds}초";
    }
```

Also ensure `UpdateEstimate` uses these strings:

```csharp
            EstimatedSizeText.Text = $"예상 용량: {FormatBytes(bytes)}";
            AudioPolicyText.Text = selection.Mp4Quality.IncludeSystemAudio
                ? "MP4 예상 용량은 시스템 소리 비트레이트를 포함합니다."
                : "MP4 예상 용량은 현재 영상 스트림 기준입니다.";
```

For GIF:

```csharp
        EstimatedSizeText.Text = $"예상 용량: {FormatBytes(range.MinBytes)} - {FormatBytes(range.MaxBytes)}";
        AudioPolicyText.Text = "GIF 저장은 오디오를 포함하지 않습니다.";
```

- [ ] **Step 5: Build the app project**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: build succeeds or fails only for existing Windows App SDK sandbox access. If sandbox blocks SDK access, rerun outside sandbox.

- [ ] **Step 6: Commit**

```powershell
git add src\EzShot.App\Views\RecordingSaveDialog.xaml src\EzShot.App\Views\RecordingSaveDialog.xaml.cs
git commit -m "feat: add recording save preview dialog"
```

---

### Task 5: Integrate Save Flow Cleanup And Recent Folder

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: Write failing app flow tests**

Append these tests to `RecordingOverlayWindowVisualTests` before `FindAppFilePath`:

```csharp
    [Fact]
    public void RecordingSaveDialog_Contains_Preview_Player_And_Save_Folder_Button()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));

        Assert.Contains("MediaPlayerElement", xaml);
        Assert.Contains("PreviewStatusText", xaml);
        Assert.Contains("미리보기 생성 중", xaml);
        Assert.Contains("최근 저장 폴더 열기", xaml);
        Assert.Contains("저장 위치 선택", xaml);
    }

    [Fact]
    public void RecordingPage_Passes_Async_Preview_Creation_To_Save_Dialog()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("CreateRecordingPreviewAsync", code);
        Assert.Contains("AppServices.CreateRecordingPreviewService()", code);
        Assert.Contains("dialog.PreviewPath", code);
        Assert.Contains("DeletePreviewIfExists", code);
    }

    [Fact]
    public void RecordingPage_Updates_Last_Save_Folder_After_Successful_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);", code);
        Assert.Contains("AppServices.LastRecordingSaveDirectory", code);
    }
```

- [ ] **Step 2: Run tests to verify failure**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingOverlayWindowVisualTests
```

Expected: fail until dialog XAML and page flow are integrated.

- [ ] **Step 3: Add preview path to prepared save record**

Modify `PreparedRecordingSave`:

```csharp
internal sealed record PreparedRecordingSave(
    string OutputPath,
    RecordingSaveSelection Selection,
    int SourceFrameRate,
    string FfmpegArguments,
    string? PreviewPath);
```

- [ ] **Step 4: Pass preview creation into the dialog**

Replace dialog construction in `PrepareRecordingSaveAsync` with:

```csharp
        var dialog = new RecordingSaveDialog(
            actualDuration,
            sourceRect,
            includeSystemAudio,
            cancellationToken => CreateRecordingPreviewAsync(
                rawVideoPath,
                sourceRect,
                sourceFrameRate,
                cancellationToken),
            AppServices.LastRecordingSaveDirectory)
        {
            XamlRoot = XamlRoot
        };
```

Return the preview path:

```csharp
        return new PreparedRecordingSave(
            outputPath,
            selection,
            sourceFrameRate,
            ffmpegArguments,
            dialog.PreviewPath);
```

- [ ] **Step 5: Add preview creation helper**

Add to `RecordingPage`:

```csharp
    private static async Task<string> CreateRecordingPreviewAsync(
        string rawVideoPath,
        ScreenRect sourceRect,
        int sourceFrameRate,
        CancellationToken cancellationToken)
    {
        var previewService = AppServices.CreateRecordingPreviewService()
            ?? throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없어 미리보기를 생성할 수 없습니다.");

        return await previewService.CreatePreviewAsync(
            rawVideoPath,
            sourceRect,
            sourceFrameRate,
            cancellationToken);
    }
```

- [ ] **Step 6: Clean preview files and update recent folder**

After final FFmpeg save succeeds in `StopRecordingAsync`, add:

```csharp
            DeletePreviewIfExists(preparedSave.PreviewPath);
            UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);
```

When `preparedSave is null`, replace the raw delete block with:

```csharp
                AppServices.RecordingStore.DeleteIfExists(segment.RawVideoPath);
                return;
```

In the `catch`, keep raw cleanup and add preview cleanup only if a prepared save exists. To do that, declare before `try`:

```csharp
        PreparedRecordingSave? preparedSave = null;
```

Then assign inside the try:

```csharp
            preparedSave = await PrepareRecordingSaveAsync(
```

In the catch:

```csharp
            DeletePreviewIfExists(preparedSave?.PreviewPath);
```

Add helpers:

```csharp
    private static void DeletePreviewIfExists(string? previewPath)
    {
        if (string.IsNullOrWhiteSpace(previewPath))
        {
            return;
        }

        try
        {
            AppServices.RecordingStore.DeleteIfExists(previewPath);
        }
        catch (Exception)
        {
            // 저장 흐름의 주 오류 메시지를 유지하기 위해 미리보기 정리 실패는 삼킵니다.
        }
    }

    private static void UpdateLastRecordingSaveDirectory(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            AppServices.LastRecordingSaveDirectory = directory;
        }
    }
```

- [ ] **Step 7: Ensure preview is cleaned when final save path is canceled**

In `PrepareRecordingSaveAsync`, after `PickSavePathAsync` returns `null`, call:

```csharp
            DeletePreviewIfExists(dialog.PreviewPath);
```

before returning `null`.

- [ ] **Step 8: Run app flow tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingOverlayWindowVisualTests
```

Expected: selected tests pass.

- [ ] **Step 9: Commit**

```powershell
git add src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: integrate recording save preview flow"
```

---

### Task 6: Full Verification

**Files:**
- No code changes expected.

- [ ] **Step 1: Run core tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: all core tests pass.

- [ ] **Step 2: Run infrastructure tests**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: all infrastructure tests pass.

- [ ] **Step 3: Build solution**

Run:

```powershell
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: build succeeds. If sandbox blocks Windows App SDK package access, rerun outside sandbox and record the result.

- [ ] **Step 4: Manual Windows smoke test**

Run EzShot from Visual Studio or with the already working launch path. Verify:

1. Start area recording.
2. Stop recording.
3. Save dialog appears before preview is ready.
4. Preview area shows `미리보기 생성 중...`.
5. Preview starts playing after MP4 generation completes.
6. Change MP4/GIF and presets; estimated size changes.
7. Click `저장 위치 선택`; Windows save dialog opens.
8. Save MP4; final file exists.
9. Run another recording; `최근 저장 폴더 열기` opens the previous save folder.

- [ ] **Step 5: Final status check**

Run:

```powershell
git status --short
```

Expected: only intentional untracked files remain. Existing `Backup/` and `UpgradeLog.htm` can remain untracked if they were present before this work.

---

## Self-Review

- Spec coverage: preview dialog, async preview generation, raw-based final save, recent folder button, cleanup, failure behavior, and tests are covered by Tasks 1-6.
- Placeholder scan: no unfinished markers or incomplete implementation steps are present.
- Type consistency: `RecordingPreviewService`, `IRecordingProcessRunner`, `CreatePreviewVideoPath`, `CreateRecordingPreviewAsync`, `PreviewPath`, and `LastRecordingSaveDirectory` are introduced before later tasks use them.
