# EzShot MVP Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Windows 11 전용 화면 캡처 및 화면 녹화 앱 EzShot의 MVP를 구현한다.

**Architecture:** WinUI 3 앱은 화면과 사용자 흐름을 담당하고, 테스트 가능한 핵심 규칙은 `EzShot.Core`에 둔다. Windows API, FFmpeg 실행, 클립보드, 트레이, 파일 저장 대화상자는 `EzShot.Infrastructure`와 `EzShot.App` 어댑터로 분리한다.

**Tech Stack:** C#/.NET 8 LTS, Visual Studio 2022, WinUI 3, Windows App SDK 1.8, Windows.Graphics.Capture, xUnit, System.Text.Json, FFmpeg CLI

---

## 사전 확인

- 현재 작업 폴더에는 .NET 8 SDK를 설치해 사용한다.
- 이 PC에는 Visual Studio 2022 Community가 이미 설치되어 있다.
- WinUI 프로젝트는 Microsoft 공식 `Microsoft.WindowsAppSDK.WinUI.CSharp.Templates` 템플릿의 `dotnet new winui` 명령으로 생성한다.
- Windows App SDK는 Visual Studio 2022 호환성을 우선해 1.8 계열을 기준으로 한다.
- 이 폴더는 현재 Git 저장소가 아니므로 첫 작업에서 `git init`을 수행한다.

## 파일 구조

- Create: `global.json` - .NET SDK 버전 고정
- Create: `.gitignore` - 빌드 산출물, 사용자 설정, 임시 파일 제외
- Create: `Directory.Build.props` - 공통 C# 설정
- Create: `EzShot.sln` - 솔루션
- Create: `src/EzShot.Core/EzShot.Core.csproj` - 순수 도메인/계산 로직
- Create: `src/EzShot.Core/Capture/ScreenRect.cs` - 화면 좌표 사각형 값 객체
- Create: `src/EzShot.Core/History/ScreenshotHistoryItem.cs` - 스크린샷 히스토리 항목
- Create: `src/EzShot.Core/History/SessionHistoryStore.cs` - 앱 실행 중 히스토리 저장소
- Create: `src/EzShot.Core/Recording/RecordingQuality.cs` - 녹화 품질 설정
- Create: `src/EzShot.Core/Recording/RecordingSizeEstimator.cs` - 저장 직전 예상 용량 계산
- Create: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs` - FFmpeg 인자 생성
- Create: `src/EzShot.Core/Settings/AppSettings.cs` - 저장 가능한 앱 설정
- Create: `src/EzShot.Core/Settings/HotkeyGesture.cs` - 사용자 지정 단축키 모델
- Create: `src/EzShot.Infrastructure/EzShot.Infrastructure.csproj` - OS/파일/프로세스 어댑터
- Create: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs` - JSON 설정 저장소
- Create: `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs` - FFmpeg 프로세스 실행
- Create: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs` - 녹화 임시 파일 관리
- Create: `src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs` - `RegisterHotKey` 기반 전역 단축키
- Create: `src/EzShot.App/EzShot.App.csproj` - WinUI 3 앱 프로젝트
- Create: `src/EzShot.App/App.xaml` - 앱 리소스와 폰트 지정
- Create: `src/EzShot.App/MainWindow.xaml` - 좌측 내비게이션 메인 창
- Create: `src/EzShot.App/MainWindow.xaml.cs` - 창 닫기와 트레이 흐름
- Create: `src/EzShot.App/Views/CapturePage.xaml` - 캡처 화면
- Create: `src/EzShot.App/Views/RecordingPage.xaml` - 녹화 화면
- Create: `src/EzShot.App/Views/HistoryPage.xaml` - 스크린샷 히스토리 화면
- Create: `src/EzShot.App/Views/SettingsPage.xaml` - 설정 화면
- Create: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml` - 영역 선택 오버레이
- Create: `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml` - 녹화 영역 표시 오버레이
- Create: `tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj` - 핵심 로직 테스트
- Create: `tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs` - 좌표 정규화 테스트
- Create: `tests/EzShot.Core.Tests/History/SessionHistoryStoreTests.cs` - 히스토리 테스트
- Create: `tests/EzShot.Core.Tests/Recording/RecordingSizeEstimatorTests.cs` - 용량 계산 테스트
- Create: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs` - FFmpeg 인자 테스트
- Create: `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs` - 단축키 모델 테스트

## Task 1: 개발 환경과 솔루션 생성

**Files:**
- Create: `global.json`
- Create: `.gitignore`
- Create: `Directory.Build.props`
- Create: `EzShot.sln`
- Create: `src/EzShot.Core/EzShot.Core.csproj`
- Create: `src/EzShot.Infrastructure/EzShot.Infrastructure.csproj`
- Create: `src/EzShot.App/EzShot.App.csproj`
- Create: `tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj`

- [ ] **Step 1: 개발 도구 설치 상태 확인**

Run:

```powershell
dotnet --list-sdks
dotnet --info
```

Expected: `.NET SDK 8.0.x`가 하나 이상 표시된다.

현재처럼 SDK가 없으면 관리자 PowerShell에서 실행한다.

```powershell
winget install --id Microsoft.DotNet.SDK.8 --source winget --accept-package-agreements --accept-source-agreements
```

Expected: .NET 8 SDK가 설치된다.

WinUI 템플릿이 없으면 실행한다.

```powershell
dotnet new install Microsoft.WindowsAppSDK.WinUI.CSharp.Templates
```

Expected: `dotnet new winui` 템플릿이 설치된다.

- [ ] **Step 2: Git 저장소 초기화**

Run:

```powershell
git init
git status --short
```

Expected: Git 저장소가 생성되고 추적 전 파일 목록이 표시된다.

- [ ] **Step 3: 공통 설정 파일 작성**

Create `global.json`:

```json
{
  "sdk": {
    "version": "8.0.400",
    "rollForward": "latestFeature"
  }
}
```

Create `.gitignore`:

```gitignore
bin/
obj/
.vs/
.vscode/
.superpowers/
*.user
*.suo
TestResults/
artifacts/
*.tmp
```

Create `Directory.Build.props`:

```xml
<Project>
  <PropertyGroup>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>latest</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
</Project>
```

- [ ] **Step 4: 솔루션과 테스트 가능한 프로젝트 생성**

Run:

```powershell
dotnet new sln -n EzShot
dotnet new classlib -n EzShot.Core -o src/EzShot.Core -f net8.0
dotnet new classlib -n EzShot.Infrastructure -o src/EzShot.Infrastructure -f net8.0-windows10.0.22621.0
dotnet new xunit -n EzShot.Core.Tests -o tests/EzShot.Core.Tests -f net8.0
dotnet sln EzShot.sln add src/EzShot.Core/EzShot.Core.csproj
dotnet sln EzShot.sln add src/EzShot.Infrastructure/EzShot.Infrastructure.csproj
dotnet sln EzShot.sln add tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj
dotnet add src/EzShot.Infrastructure/EzShot.Infrastructure.csproj reference src/EzShot.Core/EzShot.Core.csproj
dotnet add tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj reference src/EzShot.Core/EzShot.Core.csproj
```

Expected: 세 프로젝트가 솔루션에 포함된다.

- [ ] **Step 5: WinUI 앱 프로젝트 생성**

Microsoft 공식 WinUI 템플릿으로 앱 프로젝트를 만든다.

Run:

```powershell
dotnet new winui -n EzShot.App -o src/EzShot.App --dotnet-version net8.0 --target-platform-min-version 10.0.22621.0 --windowsAppSdkVersion 1.8.260529003 --no-update-check
```

Run:

```powershell
dotnet sln EzShot.sln add src/EzShot.App/EzShot.App.csproj
dotnet add src/EzShot.App/EzShot.App.csproj reference src/EzShot.Core/EzShot.Core.csproj
dotnet add src/EzShot.App/EzShot.App.csproj reference src/EzShot.Infrastructure/EzShot.Infrastructure.csproj
```

Expected: 앱 프로젝트가 솔루션에 포함된다.

- [ ] **Step 6: 첫 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj
```

Expected: 빌드와 기본 테스트가 통과한다.

- [ ] **Step 7: 커밋**

Run:

```powershell
git add .
git commit -m "chore: initialize EzShot solution"
```

Expected: 초기 솔루션 커밋이 생성된다.

## Task 2: 화면 사각형 값 객체

**Files:**
- Create: `src/EzShot.Core/Capture/ScreenRect.cs`
- Create: `tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs`:

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScreenRectTests
{
    [Fact]
    public void FromPoints_Normalizes_Dragged_Reverse_Direction()
    {
        var rect = ScreenRect.FromPoints(300, 220, 100, 80);

        Assert.Equal(100, rect.X);
        Assert.Equal(80, rect.Y);
        Assert.Equal(200, rect.Width);
        Assert.Equal(140, rect.Height);
    }

    [Fact]
    public void IsTooSmall_Returns_True_When_Size_Is_Below_Minimum()
    {
        var rect = new ScreenRect(10, 10, 4, 8);

        Assert.True(rect.IsTooSmall(8));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter ScreenRectTests
```

Expected: `ScreenRect` 형식이 없어 실패한다.

- [ ] **Step 3: 최소 구현 작성**

Create `src/EzShot.Core/Capture/ScreenRect.cs`:

```csharp
namespace EzShot.Core.Capture;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public static ScreenRect FromPoints(int startX, int startY, int endX, int endY)
    {
        var x = Math.Min(startX, endX);
        var y = Math.Min(startY, endY);
        var width = Math.Abs(endX - startX);
        var height = Math.Abs(endY - startY);

        return new ScreenRect(x, y, width, height);
    }

    public bool IsTooSmall(int minimumPixels)
    {
        return Width < minimumPixels || Height < minimumPixels;
    }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter ScreenRectTests
```

Expected: `ScreenRectTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/Capture/ScreenRect.cs tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs
git commit -m "feat: add screen rectangle model"
```

## Task 3: 앱 실행 중 스크린샷 히스토리

**Files:**
- Create: `src/EzShot.Core/History/ScreenshotHistoryItem.cs`
- Create: `src/EzShot.Core/History/SessionHistoryStore.cs`
- Create: `tests/EzShot.Core.Tests/History/SessionHistoryStoreTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/History/SessionHistoryStoreTests.cs`:

```csharp
using EzShot.Core.History;

namespace EzShot.Core.Tests.History;

public sealed class SessionHistoryStoreTests
{
    [Fact]
    public void Add_Stores_Item_In_Newest_First_Order()
    {
        var store = new SessionHistoryStore();
        var first = ScreenshotHistoryItem.Create("영역 캡처", new byte[] { 1 }, true, new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero));
        var second = ScreenshotHistoryItem.Create("전체 화면", new byte[] { 2 }, true, new DateTimeOffset(2026, 6, 17, 10, 1, 0, TimeSpan.Zero));

        store.Add(first);
        store.Add(second);

        Assert.Equal(second.Id, store.Items[0].Id);
        Assert.Equal(first.Id, store.Items[1].Id);
    }

    [Fact]
    public void Clear_Removes_All_Items()
    {
        var store = new SessionHistoryStore();
        store.Add(ScreenshotHistoryItem.Create("영역 캡처", new byte[] { 1 }, false, DateTimeOffset.UnixEpoch));

        store.Clear();

        Assert.Empty(store.Items);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter SessionHistoryStoreTests
```

Expected: 히스토리 형식이 없어 실패한다.

- [ ] **Step 3: 히스토리 모델 구현**

Create `src/EzShot.Core/History/ScreenshotHistoryItem.cs`:

```csharp
namespace EzShot.Core.History;

public sealed record ScreenshotHistoryItem(
    Guid Id,
    string CaptureMode,
    byte[] PngBytes,
    bool ClipboardCopied,
    DateTimeOffset CapturedAt)
{
    public static ScreenshotHistoryItem Create(
        string captureMode,
        byte[] pngBytes,
        bool clipboardCopied,
        DateTimeOffset capturedAt)
    {
        if (string.IsNullOrWhiteSpace(captureMode))
        {
            throw new ArgumentException("캡처 방식은 비어 있을 수 없습니다.", nameof(captureMode));
        }

        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("이미지 데이터는 비어 있을 수 없습니다.", nameof(pngBytes));
        }

        return new ScreenshotHistoryItem(Guid.NewGuid(), captureMode, pngBytes, clipboardCopied, capturedAt);
    }
}
```

Create `src/EzShot.Core/History/SessionHistoryStore.cs`:

```csharp
using System.Collections.ObjectModel;

namespace EzShot.Core.History;

public sealed class SessionHistoryStore
{
    private readonly ObservableCollection<ScreenshotHistoryItem> _items = new();

    public ReadOnlyObservableCollection<ScreenshotHistoryItem> Items { get; }

    public SessionHistoryStore()
    {
        Items = new ReadOnlyObservableCollection<ScreenshotHistoryItem>(_items);
    }

    public void Add(ScreenshotHistoryItem item)
    {
        _items.Insert(0, item);
    }

    public void Clear()
    {
        _items.Clear();
    }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter SessionHistoryStoreTests
```

Expected: `SessionHistoryStoreTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/History tests/EzShot.Core.Tests/History
git commit -m "feat: add session screenshot history"
```

## Task 4: 녹화 품질과 예상 용량 계산

**Files:**
- Create: `src/EzShot.Core/Recording/RecordingQuality.cs`
- Create: `src/EzShot.Core/Recording/RecordingSizeEstimator.cs`
- Create: `tests/EzShot.Core.Tests/Recording/RecordingSizeEstimatorTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/Recording/RecordingSizeEstimatorTests.cs`:

```csharp
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingSizeEstimatorTests
{
    [Fact]
    public void EstimateMp4Bytes_Uses_Video_And_Audio_Bitrate()
    {
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, true);

        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(quality, TimeSpan.FromSeconds(60));

        Assert.Equal(61_440_000, bytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Larger_Range_For_Higher_Fps()
    {
        var low = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);
        var high = new GifQuality(1280, 720, 20, GifPaletteQuality.Balanced);

        var lowRange = RecordingSizeEstimator.EstimateGifBytesRange(low, TimeSpan.FromSeconds(10));
        var highRange = RecordingSizeEstimator.EstimateGifBytesRange(high, TimeSpan.FromSeconds(10));

        Assert.True(highRange.MinBytes > lowRange.MinBytes);
        Assert.True(highRange.MaxBytes > lowRange.MaxBytes);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter RecordingSizeEstimatorTests
```

Expected: 녹화 품질 형식이 없어 실패한다.

- [ ] **Step 3: 품질 모델과 계산기 구현**

Create `src/EzShot.Core/Recording/RecordingQuality.cs`:

```csharp
namespace EzShot.Core.Recording;

public enum RecordingPreset
{
    SmallSize,
    Balanced,
    HighQuality
}

public enum GifPaletteQuality
{
    SmallSize,
    Balanced,
    HighQuality
}

public readonly record struct Mp4Quality(
    int Width,
    int Height,
    int Fps,
    int VideoBitrateBitsPerSecond,
    int AudioBitrateBitsPerSecond,
    bool IncludeSystemAudio);

public readonly record struct GifQuality(
    int Width,
    int Height,
    int Fps,
    GifPaletteQuality PaletteQuality);

public readonly record struct EstimatedByteRange(long MinBytes, long MaxBytes);
```

Create `src/EzShot.Core/Recording/RecordingSizeEstimator.cs`:

```csharp
namespace EzShot.Core.Recording;

public static class RecordingSizeEstimator
{
    public static long EstimateMp4Bytes(Mp4Quality quality, TimeSpan duration)
    {
        var audioBitrate = quality.IncludeSystemAudio ? quality.AudioBitrateBitsPerSecond : 0;
        var totalBits = (long)(quality.VideoBitrateBitsPerSecond + audioBitrate) * (long)Math.Ceiling(duration.TotalSeconds);
        return totalBits / 8;
    }

    public static EstimatedByteRange EstimateGifBytesRange(GifQuality quality, TimeSpan duration)
    {
        var seconds = Math.Max(1, (long)Math.Ceiling(duration.TotalSeconds));
        var pixelsPerFrame = (long)quality.Width * quality.Height;
        var frameCount = seconds * quality.Fps;
        var paletteFactor = quality.PaletteQuality switch
        {
            GifPaletteQuality.SmallSize => 0.08,
            GifPaletteQuality.Balanced => 0.14,
            GifPaletteQuality.HighQuality => 0.22,
            _ => 0.14
        };

        var midpoint = (long)(pixelsPerFrame * frameCount * paletteFactor);
        return new EstimatedByteRange(midpoint / 2, midpoint * 2);
    }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter RecordingSizeEstimatorTests
```

Expected: `RecordingSizeEstimatorTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/Recording tests/EzShot.Core.Tests/Recording/RecordingSizeEstimatorTests.cs
git commit -m "feat: add recording size estimation"
```

## Task 5: FFmpeg 명령 생성

**Files:**
- Create: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Create: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`:

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class FfmpegCommandBuilderTests
{
    [Fact]
    public void BuildMp4Args_Includes_Region_Size_Fps_And_Bitrate()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        Assert.Contains("-r 30", args);
        Assert.Contains("-s 1280x720", args);
        Assert.Contains("-b:v 4000000", args);
        Assert.Contains("\"out.mp4\"", args);
    }

    [Fact]
    public void BuildGifArgs_Uses_Palette_Filter()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        Assert.Contains("palettegen", args);
        Assert.Contains("paletteuse", args);
        Assert.Contains("-r 12", args);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: `FfmpegCommandBuilder`가 없어 실패한다.

- [ ] **Step 3: 명령 생성기 구현**

Create `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`:

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class FfmpegCommandBuilder
{
    public static string BuildMp4Args(string inputPath, string outputPath, ScreenRect sourceRect, Mp4Quality quality)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {quality.Fps}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset veryfast",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildGifArgs(string inputPath, string outputPath, ScreenRect sourceRect, GifQuality quality)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));

        var scale = $"scale={quality.Width}:{quality.Height}:flags=lanczos";
        var filter = $"fps={quality.Fps},{scale},split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse";

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {quality.Fps}",
            $"-i {Quote(inputPath)}",
            $"-filter_complex {Quote(filter)}",
            Quote(outputPath)
        });
    }

    private static void ValidatePath(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("파일 경로는 비어 있을 수 없습니다.", parameterName);
        }
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: `FfmpegCommandBuilderTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/Recording/FfmpegCommandBuilder.cs tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs
git commit -m "feat: add ffmpeg command builder"
```

## Task 6: 설정과 사용자 단축키 모델

**Files:**
- Create: `src/EzShot.Core/Settings/HotkeyGesture.cs`
- Create: `src/EzShot.Core/Settings/AppSettings.cs`
- Create: `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`:

```csharp
using EzShot.Core.Settings;

namespace EzShot.Core.Tests.Settings;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void Empty_Returns_No_Assigned_Hotkey()
    {
        Assert.False(HotkeyGesture.None.IsAssigned);
    }

    [Fact]
    public void DisplayText_Formats_Modifiers_And_Key()
    {
        var gesture = new HotkeyGesture(true, true, false, false, "S");

        Assert.Equal("Ctrl + Shift + S", gesture.DisplayText);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter HotkeyGestureTests
```

Expected: 설정 형식이 없어 실패한다.

- [ ] **Step 3: 단축키와 설정 구현**

Create `src/EzShot.Core/Settings/HotkeyGesture.cs`:

```csharp
namespace EzShot.Core.Settings;

public sealed record HotkeyGesture(bool Ctrl, bool Shift, bool Alt, bool Win, string Key)
{
    public static HotkeyGesture None { get; } = new(false, false, false, false, string.Empty);

    public bool IsAssigned => !string.IsNullOrWhiteSpace(Key);

    public string DisplayText
    {
        get
        {
            if (!IsAssigned)
            {
                return "없음";
            }

            var parts = new List<string>();
            if (Ctrl)
            {
                parts.Add("Ctrl");
            }

            if (Shift)
            {
                parts.Add("Shift");
            }

            if (Alt)
            {
                parts.Add("Alt");
            }

            if (Win)
            {
                parts.Add("Win");
            }

            parts.Add(Key.ToUpperInvariant());
            return string.Join(" + ", parts);
        }
    }
}
```

Create `src/EzShot.Core/Settings/AppSettings.cs`:

```csharp
using EzShot.Core.Recording;

namespace EzShot.Core.Settings;

public sealed record AppSettings
{
    public HotkeyGesture AreaCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture FullscreenCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture AreaRecordingHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture FullscreenRecordingHotkey { get; init; } = HotkeyGesture.None;
    public RecordingPreset RecordingPreset { get; init; } = RecordingPreset.Balanced;
    public bool CopyScreenshotToClipboard { get; init; } = true;
    public bool IncludeSystemAudio { get; init; }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter HotkeyGestureTests
```

Expected: `HotkeyGestureTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/Settings tests/EzShot.Core.Tests/Settings
git commit -m "feat: add settings and hotkey models"
```

## Task 7: 설정 JSON 저장소

**Files:**
- Create: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`
- Create: `tests/EzShot.Core.Tests/Settings/AppSettingsSerializationTests.cs`

- [ ] **Step 1: 직렬화 테스트 작성**

Create `tests/EzShot.Core.Tests/Settings/AppSettingsSerializationTests.cs`:

```csharp
using System.Text.Json;
using EzShot.Core.Recording;
using EzShot.Core.Settings;

namespace EzShot.Core.Tests.Settings;

public sealed class AppSettingsSerializationTests
{
    [Fact]
    public void AppSettings_RoundTrips_Through_Json()
    {
        var settings = new AppSettings
        {
            AreaCaptureHotkey = new HotkeyGesture(true, false, true, false, "A"),
            RecordingPreset = RecordingPreset.HighQuality,
            IncludeSystemAudio = true
        };

        var json = JsonSerializer.Serialize(settings);
        var restored = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(restored);
        Assert.Equal("Ctrl + Alt + A", restored.AreaCaptureHotkey.DisplayText);
        Assert.Equal(RecordingPreset.HighQuality, restored.RecordingPreset);
        Assert.True(restored.IncludeSystemAudio);
    }
}
```

- [ ] **Step 2: 테스트 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter AppSettingsSerializationTests
```

Expected: 테스트가 통과한다.

- [ ] **Step 3: 파일 저장소 구현**

Create `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`:

```csharp
using System.Text.Json;
using EzShot.Core.Settings;

namespace EzShot.Infrastructure.Settings;

public sealed class JsonSettingsStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public JsonSettingsStore(string settingsPath)
    {
        _settingsPath = settingsPath;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsPath))
        {
            return new AppSettings();
        }

        await using var stream = File.OpenRead(_settingsPath);
        var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, Options, cancellationToken);
        return settings ?? new AppSettings();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var stream = File.Create(_settingsPath);
        await JsonSerializer.SerializeAsync(stream, settings, Options, cancellationToken);
    }
}
```

- [ ] **Step 4: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter AppSettingsSerializationTests
```

Expected: 빌드와 테스트가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Infrastructure/Settings tests/EzShot.Core.Tests/Settings/AppSettingsSerializationTests.cs
git commit -m "feat: persist app settings as json"
```

## Task 8: 좌측 내비게이션 WinUI 셸

**Files:**
- Modify: `src/EzShot.App/App.xaml`
- Modify: `src/EzShot.App/MainWindow.xaml`
- Modify: `src/EzShot.App/MainWindow.xaml.cs`
- Create: `src/EzShot.App/Views/CapturePage.xaml`
- Create: `src/EzShot.App/Views/RecordingPage.xaml`
- Create: `src/EzShot.App/Views/HistoryPage.xaml`
- Create: `src/EzShot.App/Views/SettingsPage.xaml`

- [ ] **Step 1: 폰트 리소스 지정**

Modify `src/EzShot.App/App.xaml`:

```xml
<Application
    x:Class="EzShot.App.App"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Application.Resources>
        <ResourceDictionary>
            <FontFamily x:Key="AppFontFamily">Noto Sans, Segoe UI</FontFamily>
        </ResourceDictionary>
    </Application.Resources>
</Application>
```

- [ ] **Step 2: 메인 창 내비게이션 작성**

Modify `src/EzShot.App/MainWindow.xaml`:

```xml
<Window
    x:Class="EzShot.App.MainWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:views="using:EzShot.App.Views">
    <Grid FontFamily="{StaticResource AppFontFamily}" Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
        <NavigationView x:Name="RootNavigation"
                        PaneDisplayMode="Left"
                        IsBackButtonVisible="Collapsed"
                        SelectionChanged="RootNavigation_SelectionChanged">
            <NavigationView.MenuItems>
                <NavigationViewItem Content="캡처" Tag="capture" Icon="Camera"/>
                <NavigationViewItem Content="녹화" Tag="recording" Icon="Video"/>
                <NavigationViewItem Content="기록" Tag="history" Icon="Pictures"/>
                <NavigationViewItem Content="설정" Tag="settings" Icon="Setting"/>
            </NavigationView.MenuItems>
            <Frame x:Name="ContentFrame"/>
        </NavigationView>
    </Grid>
</Window>
```

- [ ] **Step 3: 페이지 이동 코드 작성**

Modify `src/EzShot.App/MainWindow.xaml.cs`:

```csharp
using EzShot.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ContentFrame.Navigate(typeof(CapturePage));
    }

    private void RootNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag)
        {
            return;
        }

        var pageType = tag switch
        {
            "capture" => typeof(CapturePage),
            "recording" => typeof(RecordingPage),
            "history" => typeof(HistoryPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(CapturePage)
        };

        ContentFrame.Navigate(pageType);
    }
}
```

- [ ] **Step 4: 기본 페이지 작성**

Create each page with this pattern. Replace title and buttons per page.

`src/EzShot.App/Views/CapturePage.xaml`:

```xml
<Page
    x:Class="EzShot.App.Views.CapturePage"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Grid Padding="24" RowSpacing="16">
        <StackPanel Spacing="12">
            <TextBlock Text="캡처" FontSize="24" FontWeight="SemiBold"/>
            <Button Content="영역 캡처"/>
            <Button Content="사각형 캡처"/>
            <Button Content="전체 화면 캡처"/>
        </StackPanel>
    </Grid>
</Page>
```

`RecordingPage.xaml`에는 `영역 녹화`, `전체 화면 녹화`, `품질 설정` 버튼을 둔다. `HistoryPage.xaml`에는 빈 히스토리 안내 문구를 둔다. `SettingsPage.xaml`에는 기본 단축키 없음 문구와 품질 프리셋 선택 영역을 둔다.

- [ ] **Step 5: 앱 실행 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다. Visual Studio에서 `EzShot.App`을 시작 프로젝트로 실행하면 좌측 메뉴 4개가 보인다.

- [ ] **Step 6: 커밋**

Run:

```powershell
git add src/EzShot.App
git commit -m "feat: add WinUI navigation shell"
```

## Task 9: 트레이 숨김과 실제 종료 흐름

**Files:**
- Create: `src/EzShot.App/Services/TrayService.cs`
- Modify: `src/EzShot.App/MainWindow.xaml.cs`

- [ ] **Step 1: 트레이 서비스 작성**

Create `src/EzShot.App/Services/TrayService.cs`:

```csharp
using System.Windows.Forms;
using Microsoft.UI.Xaml;

namespace EzShot.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Window _window;
    private bool _isExitRequested;

    public TrayService(Window window)
    {
        _window = window;
        _notifyIcon = new NotifyIcon
        {
            Text = "EzShot",
            Visible = true,
            Icon = System.Drawing.SystemIcons.Application,
            ContextMenuStrip = BuildMenu()
        };
        _notifyIcon.DoubleClick += (_, _) => ShowWindow();
    }

    public bool IsExitRequested => _isExitRequested;

    public void HideWindow()
    {
        _window.Hide();
    }

    public void ShowWindow()
    {
        _window.Show();
        _window.Activate();
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => ShowWindow());
        menu.Items.Add("종료", null, (_, _) =>
        {
            _isExitRequested = true;
            _notifyIcon.Visible = false;
            _window.Close();
        });
        return menu;
    }

    public void Dispose()
    {
        _notifyIcon.Dispose();
    }
}
```

- [ ] **Step 2: 창 닫기 동작 연결**

Modify `src/EzShot.App/MainWindow.xaml.cs` constructor:

```csharp
private readonly TrayService _trayService;

public MainWindow()
{
    InitializeComponent();
    _trayService = new TrayService(this);
    Closed += MainWindow_Closed;
    ContentFrame.Navigate(typeof(CapturePage));
}

private void MainWindow_Closed(object sender, WindowEventArgs args)
{
    if (!_trayService.IsExitRequested)
    {
        args.Handled = true;
        _trayService.HideWindow();
        return;
    }

    _trayService.Dispose();
}
```

- [ ] **Step 3: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다.

- [ ] **Step 4: 수동 검증**

Visual Studio에서 실행한다.

Expected:
- `X` 버튼을 누르면 창이 사라지고 앱은 종료되지 않는다.
- 숨겨진 아이콘 영역에서 EzShot 아이콘이 보인다.
- 트레이 아이콘 더블클릭으로 창이 다시 열린다.
- 트레이 우클릭 `종료`를 누르면 앱이 종료된다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.App/Services/TrayService.cs src/EzShot.App/MainWindow.xaml.cs
git commit -m "feat: hide main window to tray on close"
```

## Task 10: 영역 선택 오버레이 상태 모델

**Files:**
- Create: `src/EzShot.Core/Capture/SelectionSession.cs`
- Create: `tests/EzShot.Core.Tests/Capture/SelectionSessionTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/Capture/SelectionSessionTests.cs`:

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class SelectionSessionTests
{
    [Fact]
    public void Drag_Updates_Current_Rectangle()
    {
        var session = new SelectionSession();

        session.Begin(50, 60);
        session.Update(150, 180);

        Assert.Equal(new ScreenRect(50, 60, 100, 120), session.CurrentRect);
    }

    [Fact]
    public void Complete_Returns_Null_When_Rectangle_Is_Too_Small()
    {
        var session = new SelectionSession();

        session.Begin(10, 10);
        session.Update(12, 12);

        Assert.Null(session.Complete(8));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter SelectionSessionTests
```

Expected: `SelectionSession` 형식이 없어 실패한다.

- [ ] **Step 3: 선택 상태 구현**

Create `src/EzShot.Core/Capture/SelectionSession.cs`:

```csharp
namespace EzShot.Core.Capture;

public sealed class SelectionSession
{
    private int _startX;
    private int _startY;
    private bool _isDragging;

    public ScreenRect CurrentRect { get; private set; }

    public void Begin(int x, int y)
    {
        _startX = x;
        _startY = y;
        _isDragging = true;
        CurrentRect = new ScreenRect(x, y, 0, 0);
    }

    public void Update(int x, int y)
    {
        if (!_isDragging)
        {
            return;
        }

        CurrentRect = ScreenRect.FromPoints(_startX, _startY, x, y);
    }

    public ScreenRect? Complete(int minimumPixels)
    {
        if (!_isDragging)
        {
            return null;
        }

        _isDragging = false;
        return CurrentRect.IsTooSmall(minimumPixels) ? null : CurrentRect;
    }

    public void Cancel()
    {
        _isDragging = false;
        CurrentRect = default;
    }
}
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj --filter SelectionSessionTests
```

Expected: `SelectionSessionTests`가 통과한다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.Core/Capture/SelectionSession.cs tests/EzShot.Core.Tests/Capture/SelectionSessionTests.cs
git commit -m "feat: add capture selection state"
```

## Task 11: 캡처 오버레이 창

**Files:**
- Create: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml`
- Create: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`

- [ ] **Step 1: 오버레이 XAML 작성**

Create `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml`:

```xml
<Window
    x:Class="EzShot.App.Overlays.CaptureOverlayWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Canvas x:Name="OverlayCanvas"
            Background="#66000000"
            PointerPressed="OverlayCanvas_PointerPressed"
            PointerMoved="OverlayCanvas_PointerMoved"
            PointerReleased="OverlayCanvas_PointerReleased"
            KeyDown="OverlayCanvas_KeyDown">
        <Rectangle x:Name="SelectionRectangle"
                   Stroke="#2D8CFF"
                   StrokeThickness="2"
                   Fill="#22FFFFFF"
                   Visibility="Collapsed"/>
    </Canvas>
</Window>
```

- [ ] **Step 2: 오버레이 코드 작성**

Create `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`:

```csharp
using EzShot.Core.Capture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace EzShot.App.Overlays;

public sealed partial class CaptureOverlayWindow : Window
{
    private readonly SelectionSession _selectionSession = new();
    private readonly TaskCompletionSource<ScreenRect?> _completion = new();

    public CaptureOverlayWindow()
    {
        InitializeComponent();
        OverlayCanvas.Focus(FocusState.Programmatic);
    }

    public Task<ScreenRect?> SelectAsync()
    {
        Activate();
        return _completion.Task;
    }

    private void OverlayCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(OverlayCanvas).Position;
        _selectionSession.Begin((int)point.X, (int)point.Y);
        SelectionRectangle.Visibility = Visibility.Visible;
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (SelectionRectangle.Visibility != Visibility.Visible)
        {
            return;
        }

        var point = e.GetCurrentPoint(OverlayCanvas).Position;
        _selectionSession.Update((int)point.X, (int)point.Y);
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var rect = _selectionSession.Complete(8);
        _completion.TrySetResult(rect);
        Close();
    }

    private void OverlayCanvas_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            _selectionSession.Cancel();
            _completion.TrySetResult(null);
            Close();
        }
    }

    private void UpdateSelectionRectangle(ScreenRect rect)
    {
        Canvas.SetLeft(SelectionRectangle, rect.X);
        Canvas.SetTop(SelectionRectangle, rect.Y);
        SelectionRectangle.Width = rect.Width;
        SelectionRectangle.Height = rect.Height;
    }
}
```

- [ ] **Step 3: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다.

- [ ] **Step 4: 수동 검증**

캡처 페이지의 `영역 캡처` 버튼에서 `CaptureOverlayWindow.SelectAsync()`를 임시 연결해 실행한다.

Expected:
- 전체 화면 위에 어두운 오버레이가 표시된다.
- 드래그 중 파란 외곽선 사각형이 보인다.
- `Esc`를 누르면 오버레이가 닫힌다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.App/Overlays/CaptureOverlayWindow.xaml src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs
git commit -m "feat: add capture selection overlay"
```

## Task 12: 녹화 영역 표시 오버레이

**Files:**
- Create: `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml`
- Create: `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs`

- [ ] **Step 1: 녹화 외곽선 XAML 작성**

Create `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml`:

```xml
<Window
    x:Class="EzShot.App.Overlays.RecordingOverlayWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Canvas Background="Transparent" IsHitTestVisible="False">
        <Rectangle x:Name="RecordingRectangle"
                   Stroke="#E5484D"
                   StrokeThickness="3"
                   Fill="Transparent"/>
    </Canvas>
</Window>
```

- [ ] **Step 2: 녹화 외곽선 코드 작성**

Create `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs`:

```csharp
using EzShot.Core.Capture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Overlays;

public sealed partial class RecordingOverlayWindow : Window
{
    public RecordingOverlayWindow(ScreenRect rect)
    {
        InitializeComponent();
        SetRegion(rect);
    }

    public void SetRegion(ScreenRect rect)
    {
        Canvas.SetLeft(RecordingRectangle, rect.X);
        Canvas.SetTop(RecordingRectangle, rect.Y);
        RecordingRectangle.Width = rect.Width;
        RecordingRectangle.Height = rect.Height;
    }
}
```

- [ ] **Step 3: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다.

- [ ] **Step 4: 수동 검증**

영역 녹화 흐름에서 선택된 `ScreenRect`로 `RecordingOverlayWindow`를 띄운다.

Expected:
- 녹화 영역에 빨간 외곽선이 표시된다.
- 외곽선 창은 마우스 입력을 가로채지 않는다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.App/Overlays/RecordingOverlayWindow.xaml src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs
git commit -m "feat: show recording region overlay"
```

## Task 13: FFmpeg 프로세스 실행과 임시 녹화 파일 관리

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs`
- Create: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`

- [ ] **Step 1: FFmpeg 실행기 작성**

Create `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs`:

```csharp
using System.Diagnostics;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegProcessRunner
{
    private readonly string _ffmpegPath;

    public FfmpegProcessRunner(string ffmpegPath)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
    }

    public async Task RunAsync(string arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg 프로세스를 시작하지 못했습니다.");
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync(cancellationToken);
            throw new InvalidOperationException($"FFmpeg 실행 실패: {error}");
        }
    }
}
```

- [ ] **Step 2: 임시 파일 저장소 작성**

Create `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`:

```csharp
namespace EzShot.Infrastructure.Recording;

public sealed class TempRecordingStore
{
    private readonly string _directory;

    public TempRecordingStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(_directory);
    }

    public string CreateRawVideoPath()
    {
        return Path.Combine(_directory, $"{Guid.NewGuid():N}.raw");
    }

    public void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
```

- [ ] **Step 3: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다.

- [ ] **Step 4: 커밋**

Run:

```powershell
git add src/EzShot.Infrastructure/Recording
git commit -m "feat: add ffmpeg process and temp recording store"
```

## Task 14: 전역 단축키 서비스

**Files:**
- Create: `src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs`

- [ ] **Step 1: Win32 단축키 서비스 작성**

Create `src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs`:

```csharp
using System.Runtime.InteropServices;
using EzShot.Core.Settings;

namespace EzShot.Infrastructure.Hotkeys;

public sealed class Win32HotkeyService
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    public bool Register(IntPtr hwnd, int id, HotkeyGesture gesture)
    {
        if (!gesture.IsAssigned)
        {
            return false;
        }

        var modifiers = ModNoRepeat;
        if (gesture.Ctrl)
        {
            modifiers |= ModControl;
        }

        if (gesture.Shift)
        {
            modifiers |= ModShift;
        }

        if (gesture.Alt)
        {
            modifiers |= ModAlt;
        }

        if (gesture.Win)
        {
            modifiers |= ModWin;
        }

        var virtualKey = (uint)char.ToUpperInvariant(gesture.Key[0]);
        return RegisterHotKey(hwnd, id, modifiers, virtualKey);
    }

    public void Unregister(IntPtr hwnd, int id)
    {
        UnregisterHotKey(hwnd, id);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
```

- [ ] **Step 2: 빌드 확인**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: 빌드가 통과한다.

- [ ] **Step 3: 수동 검증**

설정 화면에서 단축키 등록 UI를 연결한 뒤 사용 중인 조합을 등록한다.

Expected:
- 등록 실패 시 사용자에게 이미 사용 중인 조합이라고 표시한다.
- 등록 성공 시 해당 단축키가 앱 창이 비활성 상태여도 동작한다.

- [ ] **Step 4: 커밋**

Run:

```powershell
git add src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs
git commit -m "feat: add global hotkey service"
```

## Task 15: 캡처, 클립보드, 히스토리 연결

**Files:**
- Create: `src/EzShot.App/Services/ClipboardService.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml`
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`

- [ ] **Step 1: 클립보드 서비스 작성**

Create `src/EzShot.App/Services/ClipboardService.cs`:

```csharp
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public sealed class ClipboardService
{
    public async Task<bool> CopyPngAsync(byte[] pngBytes)
    {
        try
        {
            var randomAccessStream = new InMemoryRandomAccessStream();
            await randomAccessStream.WriteAsync(pngBytes.AsBuffer());
            randomAccessStream.Seek(0);

            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(randomAccessStream));
            Clipboard.SetContent(package);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
```

- [ ] **Step 2: 캡처 페이지 버튼 연결**

`CapturePage.xaml` 버튼에 클릭 핸들러를 연결한다.

Expected:
- `영역 캡처`는 `CaptureOverlayWindow`를 띄운다.
- 선택된 영역이 최소 크기 이상이면 캡처 서비스를 호출한다.
- 캡처 결과 PNG를 클립보드에 복사한다.
- 결과를 `SessionHistoryStore`에 추가한다.

- [ ] **Step 3: 기록 페이지 저장 단축키 연결**

`HistoryPage.xaml`은 히스토리 목록과 선택된 항목을 표시한다. 선택된 항목에서 `Ctrl + S`를 누르면 `FileSavePicker`를 열고 PNG 파일로 저장한다.

Expected:
- 저장 대화상자 필터는 `PNG 이미지 (*.png)`이다.
- 저장 취소 시 히스토리 항목은 유지된다.

- [ ] **Step 4: 수동 검증**

Expected:
- 캡처 직후 다른 앱에 붙여넣기가 된다.
- 클립보드 실패 시 히스토리에는 남고 실패 알림이 표시된다.
- 앱이 트레이에 숨겨진 상태에서도 히스토리는 유지된다.

- [ ] **Step 5: 커밋**

Run:

```powershell
git add src/EzShot.App/Services/ClipboardService.cs src/EzShot.App/Views/CapturePage.xaml src/EzShot.App/Views/HistoryPage.xaml
git commit -m "feat: connect screenshot capture history and clipboard"
```

## Task 16: 녹화 저장 화면과 MP4/GIF 저장 흐름

**Files:**
- Create: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Create: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml`

- [ ] **Step 1: 저장 화면 작성**

Create `src/EzShot.App/Views/RecordingSaveDialog.xaml`:

```xml
<ContentDialog
    x:Class="EzShot.App.Views.RecordingSaveDialog"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="녹화 저장"
    PrimaryButtonText="저장"
    CloseButtonText="취소">
    <StackPanel Spacing="12">
        <ComboBox x:Name="FormatComboBox" Header="파일 형식" SelectedIndex="0">
            <ComboBoxItem Content="MP4 동영상 (*.mp4)"/>
            <ComboBoxItem Content="GIF 이미지 (*.gif)"/>
        </ComboBox>
        <ComboBox x:Name="PresetComboBox" Header="품질 프리셋" SelectedIndex="1">
            <ComboBoxItem Content="작은 용량"/>
            <ComboBoxItem Content="균형"/>
            <ComboBoxItem Content="고화질"/>
        </ComboBox>
        <TextBlock x:Name="EstimatedSizeText" Text="예상 용량을 계산 중입니다."/>
    </StackPanel>
</ContentDialog>
```

- [ ] **Step 2: 저장 화면 코드 작성**

Create `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`:

```csharp
using EzShot.Core.Recording;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class RecordingSaveDialog : ContentDialog
{
    public RecordingSaveDialog(TimeSpan duration, Mp4Quality mp4Quality)
    {
        InitializeComponent();
        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(mp4Quality, duration);
        EstimatedSizeText.Text = $"예상 용량: {bytes / 1024d / 1024d:F1} MB";
    }

    public bool SaveAsGif => FormatComboBox.SelectedIndex == 1;
}
```

- [ ] **Step 3: 저장 흐름 연결**

`RecordingPage.xaml` 녹화 중지 흐름에 연결한다.

Expected:
- 녹화 중에는 예상 용량을 표시하지 않는다.
- 녹화 중지 후 `RecordingSaveDialog`가 열린다.
- 사용자가 `저장`을 누르면 Windows 파일 저장 대화상자가 열린다.
- 사용자가 `취소`를 누르면 임시 녹화 파일을 삭제한다.

- [ ] **Step 4: FFmpeg 변환 연결**

Expected:
- MP4 선택 시 `FfmpegCommandBuilder.BuildMp4Args` 인자를 사용한다.
- GIF 선택 시 `FfmpegCommandBuilder.BuildGifArgs` 인자를 사용한다.
- GIF 저장에는 오디오 입력을 넣지 않는다.

- [ ] **Step 5: 수동 검증**

Expected:
- 영역 녹화와 전체 화면 녹화가 시작/중지된다.
- 저장 전 예상 용량이 표시된다.
- MP4 저장 파일이 재생된다.
- GIF 저장 파일이 이미지 뷰어에서 열린다.
- 저장 취소 시 임시 파일이 삭제된다.

- [ ] **Step 6: 커밋**

Run:

```powershell
git add src/EzShot.App/Views/RecordingSaveDialog.xaml src/EzShot.App/Views/RecordingSaveDialog.xaml.cs src/EzShot.App/Views/RecordingPage.xaml
git commit -m "feat: add recording save workflow"
```

## Task 17: 최종 통합 검증

**Files:**
- Modify: `docs/superpowers/specs/2026-06-17-ezshot-mvp-design.md`

- [ ] **Step 1: 자동 검증 실행**

Run:

```powershell
dotnet build EzShot.sln
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj
```

Expected: 빌드와 테스트가 모두 통과한다.

- [ ] **Step 2: 수동 검증 체크리스트 실행**

Expected:
- 영역 캡처에서 선택 사각형 외곽선과 반투명 마스크가 표시된다.
- 전체 화면 캡처 후 이미지가 클립보드에 복사된다.
- 기록 탭에서 항목 선택 후 `Ctrl + S`로 PNG 저장 대화상자가 열린다.
- 영역 녹화 중 녹화 영역 외곽선이 표시된다.
- 녹화 외곽선은 결과 영상에 포함되지 않는다.
- 전체 화면 녹화 중 상태 표시가 보인다.
- 녹화 중 예상 용량은 표시되지 않는다.
- 녹화 중지 후 저장 화면에 실제 녹화 시간 기준 예상 용량이 표시된다.
- MP4와 GIF 저장을 선택할 수 있다.
- GIF 저장 파일에는 오디오가 없다.
- `X` 버튼은 트레이 숨김으로 동작한다.
- 트레이 우클릭 `종료`에서만 앱이 종료된다.
- 앱 실제 종료 시 스크린샷 히스토리가 사라진다.
- 기본 전역 단축키는 없다.
- 사용자가 설정한 단축키만 동작한다.

- [ ] **Step 3: 검증 결과 문서화**

Modify `docs/superpowers/specs/2026-06-17-ezshot-mvp-design.md` 끝에 아래 섹션을 추가한다.

```markdown
## 구현 검증 결과

- 빌드: 통과
- 핵심 로직 테스트: 통과
- 캡처 수동 검증: 통과
- 녹화 수동 검증: 통과
- 트레이 종료 흐름 검증: 통과
```

- [ ] **Step 4: 최종 커밋**

Run:

```powershell
git add .
git commit -m "chore: verify EzShot MVP"
```

## 자체 검토

- 스펙의 Windows 11, WinUI 3, Windows.Graphics.Capture, FFmpeg 연동 기준을 계획에 반영했다.
- 좌측 내비게이션, 캡처 오버레이, 녹화 외곽선 오버레이, 트레이 종료 흐름, 기본 단축키 없음, 저장 직전 예상 용량 표시를 작업으로 분리했다.
- 테스트 가능한 계산/상태 로직은 `EzShot.Core`와 xUnit 테스트로 분리했다.
- 녹화본은 메모리에 누적하지 않고 임시 파일 기반으로 처리하도록 계획에 포함했다.
- 남은 네이티브 통합 검증은 수동 검증 항목으로 명시했다.
