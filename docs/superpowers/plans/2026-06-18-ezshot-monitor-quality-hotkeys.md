# EzShot Monitor Quality Hotkeys Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 모니터 선택 캡처/녹화, 원본 녹화 FPS 설정, 저장 시점 수동 품질 선택, 별도 캡처 기록 창, 사용자 지정 전역 단축키를 구현한다.

**Architecture:** 원본 녹화 품질과 저장 인코딩 품질을 분리한다. 모니터 좌표는 공통 디스플레이 서비스가 제공하고, 캡처/녹화 페이지는 같은 `ScreenRect` 값을 사용한다. 전역 단축키는 설정 저장소와 Win32 `RegisterHotKey`를 연결하고, 메인 창이 페이지 명령을 호출한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Win32 P/Invoke, FFmpeg `gdigrab`, xUnit, XAML 구조 테스트.

---

## 작업 전 주의사항

현재 작업 트리에는 이전 작업의 미커밋 변경이 있다. 구현 중 `git add .`를 사용하지 말고 각 태스크의 파일만 명시적으로 스테이징한다.

현재 이미 존재하는 변경은 다음 파일에 있다.

- `src/EzShot.App/Views/RecordingPage.xaml`
- `src/EzShot.App/Views/RecordingPage.xaml.cs`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

이번 구현에서 위 파일을 수정할 수는 있지만, 기존 변경을 되돌리지 않는다. 파일을 읽고 현재 내용을 기준으로 패치한다.

## 파일 구조

### 새로 만들 파일

- `src/EzShot.Core/Display/DisplayMonitor.cs`: 모니터 표시 모델.
- `src/EzShot.Core/Recording/RecordingSaveQualityFactory.cs`: 저장창 수동 품질 계산.
- `src/EzShot.App/Services/DisplayMonitorService.cs`: Win32 모니터 열거.
- `src/EzShot.App/Services/HotkeyRegistrationManager.cs`: 설정값을 Win32 전역 단축키 등록으로 변환.
- `src/EzShot.App/Services/AppCommandKind.cs`: 단축키와 UI 명령이 공유하는 명령 ID.
- `src/EzShot.App/Views/CaptureHistoryDialog.xaml`: 캡처 기록 별도 창.
- `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`: 기록 창에 `HistoryPage`를 호스팅.
- `src/EzShot.App/Views/HotkeyEditorDialog.xaml`: 단축키 편집 대화상자.
- `src/EzShot.App/Views/HotkeyEditorDialog.xaml.cs`: 수정자와 키를 선택해 `HotkeyGesture` 생성.
- `tests/EzShot.Core.Tests/Display/DisplayMonitorTests.cs`: 디스플레이 모델 테스트.
- `tests/EzShot.Core.Tests/Recording/RecordingSaveQualityFactoryTests.cs`: 수동 저장 품질 계산 테스트.
- `tests/EzShot.Core.Tests/App/RecordingPageLayoutTests.cs`: 녹화 페이지 레이아웃 테스트.
- `tests/EzShot.Core.Tests/App/RecordingSaveDialogLayoutTests.cs`: 저장창 레이아웃 테스트.
- `tests/EzShot.Core.Tests/App/SettingsPageLayoutTests.cs`: 설정 화면 레이아웃 테스트.
- `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`: 기록 창 레이아웃 테스트.

### 수정할 파일

- `src/EzShot.Core/Settings/AppSettings.cs`: 녹화 프리셋 제거, 원본 FPS와 새 단축키 슬롯 추가.
- `src/EzShot.Core/Settings/HotkeyGesture.cs`: 깨진 한글 메시지 수정, 표시 문자열 유지.
- `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`: `RecordingPreset` 저장 제거와 구설정 로딩 호환.
- `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`: 새 기본 설정 테스트.
- `tests/EzShot.Infrastructure.Tests/Settings/JsonSettingsStoreTests.cs`: 설정 마이그레이션 테스트.
- `src/EzShot.App/Services/AppServices.cs`: 설정 저장소, 현재 설정, 디스플레이 서비스 보관.
- `src/EzShot.App/App.xaml.cs`: 시작 시 설정 로딩.
- `src/EzShot.App/MainWindow.xaml`: 깨진 한글 메뉴 텍스트 수정.
- `src/EzShot.App/MainWindow.xaml.cs`: 단축키 등록, 페이지 명령 실행.
- `src/EzShot.App/Views/CapturePage.xaml`: 기록 프레임 제거, 모니터 선택 목록 추가.
- `src/EzShot.App/Views/CapturePage.xaml.cs`: 별도 기록 창, 선택 모니터 캡처, public 명령 메서드.
- `src/EzShot.App/Views/RecordingPage.xaml`: 중지 버튼 제거, 원본 FPS와 모니터 선택 목록 추가.
- `src/EzShot.App/Views/RecordingPage.xaml.cs`: 선택 FPS 사용, 선택 모니터 녹화, public 명령 메서드.
- `src/EzShot.App/Views/RecordingSaveDialog.xaml`: 프리셋 제거, 수동 품질 컨트롤 추가.
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`: 수동 품질 선택 모델 생성.
- `src/EzShot.App/Views/SettingsPage.xaml`: 단축키 편집 UI와 원본 FPS 설정 UI 추가.
- `src/EzShot.App/Views/SettingsPage.xaml.cs`: 설정 저장, 중복 단축키 검증, 단축키 재등록 요청.
- `tests/EzShot.Core.Tests/App/CapturePageLayoutTests.cs`: 내장 기록 프레임 제거 기대값으로 수정.
- `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`: 기존 문자열 기반 녹화 페이지/저장창 기대값 갱신.

---

### Task 1: Core 설정 모델과 저장 품질 계산

**Files:**
- Create: `src/EzShot.Core/Display/DisplayMonitor.cs`
- Create: `src/EzShot.Core/Recording/RecordingSaveQualityFactory.cs`
- Modify: `src/EzShot.Core/Settings/AppSettings.cs`
- Modify: `src/EzShot.Core/Settings/HotkeyGesture.cs`
- Test: `tests/EzShot.Core.Tests/Display/DisplayMonitorTests.cs`
- Test: `tests/EzShot.Core.Tests/Recording/RecordingSaveQualityFactoryTests.cs`
- Test: `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`

- [ ] **Step 1: 실패하는 디스플레이 모델 테스트 작성**

`tests/EzShot.Core.Tests/Display/DisplayMonitorTests.cs`를 만든다.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.Core.Tests.Display;

public sealed class DisplayMonitorTests
{
    [Fact]
    public void CreateDisplayName_Uses_One_Based_Index()
    {
        Assert.Equal("모니터 1", DisplayMonitor.CreateDisplayName(0));
        Assert.Equal("모니터 2", DisplayMonitor.CreateDisplayName(1));
    }

    [Fact]
    public void Constructor_Stores_Name_Bounds_And_Primary_Flag()
    {
        var rect = new ScreenRect(10, 20, 1920, 1080);

        var monitor = new DisplayMonitor("모니터 1", rect, true);

        Assert.Equal("모니터 1", monitor.Name);
        Assert.Equal(rect, monitor.Bounds);
        Assert.True(monitor.IsPrimary);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DisplayMonitorTests
```

Expected: `DisplayMonitor` 네임스페이스 또는 타입이 없어서 실패한다.

- [ ] **Step 3: 디스플레이 모델 구현**

`src/EzShot.Core/Display/DisplayMonitor.cs`를 만든다.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Display;

public sealed record DisplayMonitor(string Name, ScreenRect Bounds, bool IsPrimary)
{
    public static string CreateDisplayName(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedIndex), "모니터 인덱스는 0 이상이어야 합니다.");
        }

        return $"모니터 {zeroBasedIndex + 1}";
    }
}
```

- [ ] **Step 4: 저장 품질 계산 테스트 작성**

`tests/EzShot.Core.Tests/Recording/RecordingSaveQualityFactoryTests.cs`를 만든다.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingSaveQualityFactoryTests
{
    [Theory]
    [InlineData(RecordingResolutionScale.Full, 1920, 1080)]
    [InlineData(RecordingResolutionScale.ThreeQuarter, 1440, 810)]
    [InlineData(RecordingResolutionScale.Half, 960, 540)]
    public void CreateMp4Quality_Applies_Resolution_Scale(
        RecordingResolutionScale scale,
        int expectedWidth,
        int expectedHeight)
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var quality = RecordingSaveQualityFactory.CreateMp4Quality(
            rect,
            scale,
            requestedFps: 60,
            sourceFrameRate: 30,
            videoBitrateBitsPerSecond: 8_000_000,
            includeSystemAudio: false);

        Assert.Equal(expectedWidth, quality.Width);
        Assert.Equal(expectedHeight, quality.Height);
        Assert.Equal(30, quality.Fps);
    }

    [Fact]
    public void CreateMp4Quality_Makes_Odd_Dimensions_Even()
    {
        var rect = new ScreenRect(0, 0, 101, 55);

        var quality = RecordingSaveQualityFactory.CreateMp4Quality(
            rect,
            RecordingResolutionScale.Full,
            requestedFps: 30,
            sourceFrameRate: 30,
            videoBitrateBitsPerSecond: 1_000_000,
            includeSystemAudio: false);

        Assert.Equal(100, quality.Width);
        Assert.Equal(54, quality.Height);
    }

    [Fact]
    public void CreateGifQuality_Clamps_Fps_To_Source_Frame_Rate()
    {
        var rect = new ScreenRect(0, 0, 1280, 720);

        var quality = RecordingSaveQualityFactory.CreateGifQuality(
            rect,
            RecordingResolutionScale.Half,
            requestedFps: 30,
            sourceFrameRate: 12);

        Assert.Equal(640, quality.Width);
        Assert.Equal(360, quality.Height);
        Assert.Equal(12, quality.Fps);
        Assert.Equal(GifPaletteQuality.Balanced, quality.PaletteQuality);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ClampOutputFps_Throws_For_Invalid_Source_Frame_Rate(int sourceFrameRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingSaveQualityFactory.ClampOutputFps(30, sourceFrameRate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ClampBitrate_Throws_For_Invalid_Bitrate(int bitrate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingSaveQualityFactory.ClampBitrate(bitrate));
    }

    [Fact]
    public void RecommendBitrate_Grows_With_Pixel_Count_And_Fps()
    {
        var low = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(1280, 720, 30);
        var high = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(1920, 1080, 60);

        Assert.True(high > low);
    }
}
```

- [ ] **Step 5: 저장 품질 계산 구현**

`src/EzShot.Core/Recording/RecordingSaveQualityFactory.cs`를 만든다.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public enum RecordingResolutionScale
{
    Full,
    ThreeQuarter,
    Half
}

public static class RecordingSaveQualityFactory
{
    private const int MinBitrate = 1_000_000;
    private const int MaxBitrate = 50_000_000;

    public static Mp4Quality CreateMp4Quality(
        ScreenRect sourceRect,
        RecordingResolutionScale scale,
        int requestedFps,
        int sourceFrameRate,
        int videoBitrateBitsPerSecond,
        bool includeSystemAudio)
    {
        ValidateSourceRect(sourceRect);
        var (width, height) = ApplyScale(sourceRect.Width, sourceRect.Height, scale);
        width = MakeEven(width);
        height = MakeEven(height);

        return new Mp4Quality(
            width,
            height,
            ClampOutputFps(requestedFps, sourceFrameRate),
            ClampBitrate(videoBitrateBitsPerSecond),
            160_000,
            includeSystemAudio);
    }

    public static GifQuality CreateGifQuality(
        ScreenRect sourceRect,
        RecordingResolutionScale scale,
        int requestedFps,
        int sourceFrameRate)
    {
        ValidateSourceRect(sourceRect);
        var (width, height) = ApplyScale(sourceRect.Width, sourceRect.Height, scale);

        return new GifQuality(
            width,
            height,
            ClampOutputFps(requestedFps, sourceFrameRate),
            GifPaletteQuality.Balanced);
    }

    public static int ClampOutputFps(int requestedFps, int sourceFrameRate)
    {
        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "원본 FPS는 0보다 커야 합니다.");
        }

        if (requestedFps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedFps), "저장 FPS는 0보다 커야 합니다.");
        }

        return Math.Min(requestedFps, sourceFrameRate);
    }

    public static int ClampBitrate(int videoBitrateBitsPerSecond)
    {
        if (videoBitrateBitsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(videoBitrateBitsPerSecond), "비트레이트는 0보다 커야 합니다.");
        }

        return Math.Clamp(videoBitrateBitsPerSecond, MinBitrate, MaxBitrate);
    }

    public static int RecommendBitrateBitsPerSecond(int width, int height, int fps)
    {
        if (width <= 0 || height <= 0 || fps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "해상도와 FPS는 0보다 커야 합니다.");
        }

        var megapixels = (double)width * height / 1_000_000d;
        var recommended = (int)Math.Round(megapixels * fps * 120_000d);
        return Math.Clamp(recommended, MinBitrate, MaxBitrate);
    }

    public static double ToScaleFactor(RecordingResolutionScale scale)
    {
        return scale switch
        {
            RecordingResolutionScale.Full => 1d,
            RecordingResolutionScale.ThreeQuarter => 0.75d,
            RecordingResolutionScale.Half => 0.5d,
            _ => throw new ArgumentOutOfRangeException(nameof(scale), "지원하지 않는 해상도 배율입니다.")
        };
    }

    private static (int Width, int Height) ApplyScale(int sourceWidth, int sourceHeight, RecordingResolutionScale scale)
    {
        var factor = ToScaleFactor(scale);
        return (
            Math.Max(1, (int)Math.Round(sourceWidth * factor)),
            Math.Max(1, (int)Math.Round(sourceHeight * factor)));
    }

    private static int MakeEven(int value)
    {
        if (value <= 2)
        {
            return 2;
        }

        return value % 2 == 0 ? value : value - 1;
    }

    private static void ValidateSourceRect(ScreenRect sourceRect)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }
    }
}
```

- [ ] **Step 6: 설정 모델 테스트 갱신**

`tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`에서 기본 설정 테스트를 다음 기대값으로 바꾼다.

```csharp
[Fact]
public void AppSettings_Defaults_To_No_Global_Hotkeys()
{
    var settings = new AppSettings();

    Assert.Equal(HotkeyGesture.None, settings.DirectCaptureHotkey);
    Assert.Equal(HotkeyGesture.None, settings.RegionCaptureHotkey);
    Assert.Equal(HotkeyGesture.None, settings.FullscreenCaptureHotkey);
    Assert.Equal(HotkeyGesture.None, settings.MonitorCaptureHotkey);
    Assert.Equal(HotkeyGesture.None, settings.AreaRecordingHotkey);
    Assert.Equal(HotkeyGesture.None, settings.MonitorRecordingHotkey);
    Assert.Equal(HotkeyGesture.None, settings.CaptureHistoryHotkey);
}

[Fact]
public void AppSettings_Defaults_To_Copy_Screenshot_And_Thirty_Fps_Recording()
{
    var settings = new AppSettings();

    Assert.True(settings.CopyScreenshotToClipboard);
    Assert.Equal(30, settings.RecordingFrameRate);
}
```

- [ ] **Step 7: 설정 모델 구현**

`src/EzShot.Core/Settings/AppSettings.cs`를 다음 구조로 바꾼다.

```csharp
namespace EzShot.Core.Settings;

public sealed record AppSettings
{
    public HotkeyGesture DirectCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture RegionCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture FullscreenCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture MonitorCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture AreaRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture MonitorRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture CaptureHistoryHotkey { get; init; } = HotkeyGesture.None;

    public int RecordingFrameRate { get; init; } = 30;

    public bool CopyScreenshotToClipboard { get; init; } = true;

    public bool IncludeSystemAudio { get; init; }
}
```

`src/EzShot.Core/Settings/HotkeyGesture.cs`의 깨진 한글 문자열도 수정한다.

```csharp
if (!IsAssigned)
{
    return "없음";
}
```

```csharp
if (normalizedKey.Length > 1)
{
    throw new ArgumentException("단축키는 한 글자만 지원합니다.", nameof(key));
}
```

- [ ] **Step 8: Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "DisplayMonitorTests|RecordingSaveQualityFactoryTests|HotkeyGestureTests"
```

Expected: PASS.

- [ ] **Step 9: 커밋**

```powershell
git add -- src\EzShot.Core\Display\DisplayMonitor.cs src\EzShot.Core\Recording\RecordingSaveQualityFactory.cs src\EzShot.Core\Settings\AppSettings.cs src\EzShot.Core\Settings\HotkeyGesture.cs tests\EzShot.Core.Tests\Display\DisplayMonitorTests.cs tests\EzShot.Core.Tests\Recording\RecordingSaveQualityFactoryTests.cs tests\EzShot.Core.Tests\Settings\HotkeyGestureTests.cs
git commit -m "feat: add monitor and manual recording quality models"
```

---

### Task 2: 설정 저장소 마이그레이션

**Files:**
- Modify: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Settings/JsonSettingsStoreTests.cs`

- [ ] **Step 1: 실패하는 설정 저장소 테스트 작성**

`tests/EzShot.Infrastructure.Tests/Settings/JsonSettingsStoreTests.cs`의 기존 `RecordingPreset` 기대값을 제거하고 다음 테스트를 추가한다.

```csharp
[Fact]
public async Task SaveAsync_Does_Not_Write_Removed_RecordingPreset()
{
    var settingsPath = Path.Combine(_testDirectory, "settings.json");
    var store = new JsonSettingsStore(settingsPath);
    var settings = new AppSettings
    {
        DirectCaptureHotkey = new HotkeyGesture(true, false, false, false, "a"),
        RecordingFrameRate = 60
    };

    await store.SaveAsync(settings);
    var json = await File.ReadAllTextAsync(settingsPath);

    Assert.Contains("\"RecordingFrameRate\": 60", json);
    Assert.DoesNotContain("RecordingPreset", json);
    Assert.DoesNotContain(nameof(HotkeyGesture.IsAssigned), json);
    Assert.DoesNotContain(nameof(HotkeyGesture.DisplayText), json);
}

[Fact]
public async Task LoadAsync_Ignores_Legacy_RecordingPreset()
{
    var settingsPath = Path.Combine(_testDirectory, "settings.json");
    Directory.CreateDirectory(_testDirectory);
    await File.WriteAllTextAsync(settingsPath, """
    {
      "RecordingPreset": "HighQuality",
      "RecordingFrameRate": 24,
      "DirectCaptureHotkey": {
        "Ctrl": true,
        "Shift": false,
        "Alt": false,
        "Win": false,
        "Key": "d"
      }
    }
    """);
    var store = new JsonSettingsStore(settingsPath);

    var settings = await store.LoadAsync();

    Assert.Equal(24, settings.RecordingFrameRate);
    Assert.Equal("Ctrl + D", settings.DirectCaptureHotkey.DisplayText);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter JsonSettingsStoreTests
```

Expected: `RecordingPreset` 참조 또는 새 속성 기대값 때문에 실패한다.

- [ ] **Step 3: 저장소 구현 수정**

`src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`에서 `using EzShot.Core.Recording;`과 `JsonStringEnumConverter<RecordingPreset>()`를 제거한다. `Normalize`는 다음처럼 새 단축키 슬롯과 FPS를 보정한다.

```csharp
private static AppSettings Normalize(AppSettings? settings)
{
    if (settings is null)
    {
        return new AppSettings();
    }

    return settings with
    {
        DirectCaptureHotkey = settings.DirectCaptureHotkey ?? HotkeyGesture.None,
        RegionCaptureHotkey = settings.RegionCaptureHotkey ?? HotkeyGesture.None,
        FullscreenCaptureHotkey = settings.FullscreenCaptureHotkey ?? HotkeyGesture.None,
        MonitorCaptureHotkey = settings.MonitorCaptureHotkey ?? HotkeyGesture.None,
        AreaRecordingHotkey = settings.AreaRecordingHotkey ?? HotkeyGesture.None,
        MonitorRecordingHotkey = settings.MonitorRecordingHotkey ?? HotkeyGesture.None,
        CaptureHistoryHotkey = settings.CaptureHistoryHotkey ?? HotkeyGesture.None,
        RecordingFrameRate = settings.RecordingFrameRate <= 0 ? 30 : settings.RecordingFrameRate
    };
}
```

깨진 한글 예외 메시지도 다음으로 바꾼다.

```csharp
throw new ArgumentException("설정 파일 경로는 비어 있을 수 없습니다.", nameof(settingsPath));
```

- [ ] **Step 4: 설정 저장소 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter JsonSettingsStoreTests
```

Expected: PASS.

- [ ] **Step 5: 커밋**

```powershell
git add -- src\EzShot.Infrastructure\Settings\JsonSettingsStore.cs tests\EzShot.Infrastructure.Tests\Settings\JsonSettingsStoreTests.cs
git commit -m "feat: migrate settings to manual recording controls"
```

---

### Task 3: 디스플레이 열거 서비스와 모니터 선택 UI

**Files:**
- Create: `src/EzShot.App/Services/DisplayMonitorService.cs`
- Modify: `src/EzShot.App/Services/ScreenshotCaptureService.cs`
- Modify: `src/EzShot.App/Services/AppServices.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/CapturePageLayoutTests.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingPageLayoutTests.cs`

- [ ] **Step 1: 실패하는 캡처 레이아웃 테스트 작성**

`tests/EzShot.Core.Tests/App/CapturePageLayoutTests.cs`의 첫 테스트를 다음 의도로 수정한다.

```csharp
[Fact]
public void CapturePage_Uses_Control_Column_Without_Embedded_History_Frame()
{
    var xaml = XDocument.Load(FindCapturePageXamlPath());
    var layoutGrid = FindLayoutGrid(xaml);
    var controlColumn = FindElementByName(layoutGrid, "CaptureControlsPanel");

    Assert.NotNull(FindElementByName(controlColumn, "AreaCaptureButton"));
    Assert.NotNull(FindElementByName(controlColumn, "FixedRectangleCaptureButton"));
    Assert.NotNull(FindElementByName(controlColumn, "FullScreenCaptureButton"));
    Assert.NotNull(FindElementByName(controlColumn, "CaptureMonitorComboBox"));
    Assert.NotNull(FindElementByName(controlColumn, "MonitorCaptureButton"));
    Assert.NotNull(FindElementByName(controlColumn, "OpenCaptureHistoryButton"));
    Assert.NotNull(FindElementByName(controlColumn, "CaptureStatusText"));
    Assert.Empty(layoutGrid.Descendants().Where(element => (string?)element.Attribute(Xaml + "Name") == "HistoryFrame"));
}
```

`CapturePage_Uses_Minimum_Width_With_Horizontal_Scroll_For_Narrow_Screens`는 `HistoryFrame` 의존을 제거하고 `CaptureLayoutGrid.MinWidth`만 확인한다.

- [ ] **Step 2: 실패하는 녹화 레이아웃 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingPageLayoutTests.cs`를 만든다.

```csharp
using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class RecordingPageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void RecordingPage_Has_Source_Fps_And_Monitor_Selector_Without_Stop_Button()
    {
        var xaml = XDocument.Load(FindRecordingPageXamlPath());

        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingFrameRateComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingMonitorComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "MonitorRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "AreaRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "OpenSaveFolderButton"));

        Assert.Empty(xaml.Descendants().Where(element => (string?)element.Attribute(Xaml + "Name") == "StopRecordingButton"));
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static string FindRecordingPageXamlPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "src", "EzShot.App", "Views", "RecordingPage.xaml");
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("RecordingPage.xaml was not found.");
    }
}
```

- [ ] **Step 3: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CapturePageLayoutTests|RecordingPageLayoutTests"
```

Expected: 새 XAML 요소가 없어서 실패한다.

- [ ] **Step 4: 디스플레이 열거 서비스 구현**

`src/EzShot.App/Services/DisplayMonitorService.cs`를 만든다.

```csharp
using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.App.Services;

public sealed class DisplayMonitorService
{
    private const int MonitorInfoPrimary = 0x00000001;

    public IReadOnlyList<DisplayMonitor> GetMonitors()
    {
        var monitors = new List<DisplayMonitor>();
        var callback = new MonitorEnumProc((monitorHandle, _, monitorRect, _) =>
        {
            var info = new MonitorInfo
            {
                Size = Marshal.SizeOf<MonitorInfo>()
            };

            if (!GetMonitorInfo(monitorHandle, ref info))
            {
                return true;
            }

            var rect = new ScreenRect(
                info.Monitor.Left,
                info.Monitor.Top,
                info.Monitor.Right - info.Monitor.Left,
                info.Monitor.Bottom - info.Monitor.Top);

            monitors.Add(new DisplayMonitor(
                DisplayMonitor.CreateDisplayName(monitors.Count),
                rect,
                (info.Flags & MonitorInfoPrimary) == MonitorInfoPrimary));

            return true;
        });

        if (!EnumDisplayMonitors(nint.Zero, nint.Zero, callback, nint.Zero))
        {
            return Array.Empty<DisplayMonitor>();
        }

        return monitors;
    }

    private delegate bool MonitorEnumProc(nint monitorHandle, nint deviceContext, ref Rect monitorRect, nint data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clipRect, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitorHandle, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
```

`src/EzShot.App/Services/AppServices.cs`에 추가한다.

```csharp
public static DisplayMonitorService DisplayMonitors { get; } = new();
```

- [ ] **Step 5: 캡처 XAML 수정**

`src/EzShot.App/Views/CapturePage.xaml`에서 2열 구조와 `HistoryFrame`을 제거한다. 버튼 묶음 안에 다음 컨트롤을 추가한다.

```xml
<ComboBox
    x:Name="CaptureMonitorComboBox"
    MinWidth="220"
    Header="모니터 선택"
    DisplayMemberPath="Name" />
<Button
    x:Name="MonitorCaptureButton"
    MinWidth="180"
    Click="MonitorCaptureButton_Click"
    Content="선택 모니터 캡처" />
<Button
    x:Name="OpenCaptureHistoryButton"
    MinWidth="180"
    Click="OpenCaptureHistoryButton_Click"
    Content="기록 보기" />
```

상단 텍스트는 UTF-8 한글로 수정한다.

```xml
<TextBlock
    FontSize="28"
    FontWeight="SemiBold"
    Text="캡처" />
```

- [ ] **Step 6: 캡처 코드 수정**

`src/EzShot.App/Views/CapturePage.xaml.cs`에서 생성자의 `HistoryFrame.Navigate(typeof(HistoryPage));`를 제거하고 모니터 목록 초기화를 추가한다.

```csharp
public CapturePage()
{
    InitializeComponent();
    LoadMonitorList();
}

private void LoadMonitorList()
{
    var monitors = AppServices.DisplayMonitors.GetMonitors();
    CaptureMonitorComboBox.ItemsSource = monitors;
    CaptureMonitorComboBox.SelectedIndex = monitors.Count > 0 ? 0 : -1;
    MonitorCaptureButton.IsEnabled = monitors.Count > 0;
}

private async void MonitorCaptureButton_Click(object sender, RoutedEventArgs e)
{
    await ExecuteMonitorCaptureAsync();
}

private async void OpenCaptureHistoryButton_Click(object sender, RoutedEventArgs e)
{
    await OpenHistoryDialogAsync();
}

public Task ExecuteMonitorCaptureAsync()
{
    if (CaptureMonitorComboBox.SelectedItem is not DisplayMonitor monitor)
    {
        SetStatus("선택된 모니터가 없습니다.");
        return Task.CompletedTask;
    }

    return RunCaptureAsync(() => AddHistoryAsync($"{monitor.Name} 캡처", AppServices.ScreenshotCapture.CaptureRegionPng(monitor.Bounds)), hideMainWindowBeforeAction: true);
}

public async Task OpenHistoryDialogAsync()
{
    var dialog = new CaptureHistoryDialog
    {
        XamlRoot = XamlRoot
    };

    await dialog.ShowAsync();
}
```

`SetButtonsEnabled`에 새 버튼을 포함한다.

```csharp
MonitorCaptureButton.IsEnabled = isEnabled && CaptureMonitorComboBox.SelectedItem is not null;
OpenCaptureHistoryButton.IsEnabled = isEnabled;
```

- [ ] **Step 7: 녹화 XAML 수정**

`src/EzShot.App/Views/RecordingPage.xaml`에서 `StopRecordingButton`을 제거하고 다음 컨트롤을 추가한다.

```xml
<ComboBox
    x:Name="RecordingFrameRateComboBox"
    MinWidth="220"
    Header="원본 녹화 FPS"
    SelectedIndex="2">
    <ComboBoxItem Content="15" />
    <ComboBoxItem Content="24" />
    <ComboBoxItem Content="30" />
    <ComboBoxItem Content="60" />
</ComboBox>
<ComboBox
    x:Name="RecordingMonitorComboBox"
    MinWidth="220"
    Header="모니터 선택"
    DisplayMemberPath="Name" />
<Button
    x:Name="MonitorRecordingButton"
    MinWidth="180"
    Click="MonitorRecordingButton_Click"
    Content="선택 모니터 녹화" />
```

- [ ] **Step 8: 녹화 코드 수정**

`src/EzShot.App/Views/RecordingPage.xaml.cs`에서 `RawRecordingFrameRate` 상수를 제거하고 선택 FPS 메서드를 추가한다.

```csharp
private int SelectedRecordingFrameRate
{
    get
    {
        if (RecordingFrameRateComboBox.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Content?.ToString(), out var fps)
            && fps > 0)
        {
            return fps;
        }

        return AppServices.CurrentSettings.RecordingFrameRate;
    }
}
```

모니터 목록과 버튼 핸들러를 추가한다.

```csharp
private void LoadMonitorList()
{
    var monitors = AppServices.DisplayMonitors.GetMonitors();
    RecordingMonitorComboBox.ItemsSource = monitors;
    RecordingMonitorComboBox.SelectedIndex = monitors.Count > 0 ? 0 : -1;
    MonitorRecordingButton.IsEnabled = monitors.Count > 0 && AppServices.FfmpegPath is not null;
}

private async void MonitorRecordingButton_Click(object sender, RoutedEventArgs e)
{
    await StartMonitorRecordingAsync();
}

public Task StartMonitorRecordingAsync()
{
    if (RecordingMonitorComboBox.SelectedItem is not DisplayMonitor monitor)
    {
        SetStatus("선택된 모니터가 없습니다.");
        return Task.CompletedTask;
    }

    return StartMonitorRecordingAsync(monitor);
}

private async Task StartMonitorRecordingAsync(DisplayMonitor monitor)
{
    if (_isBusy || _recordingSession is not null)
    {
        return;
    }

    var mainWindow = AppServices.MainWindow;

    try
    {
        SetControls(isRecording: false, isBusy: true);
        MinimizeMainWindowForRecording(mainWindow);
        await Task.Delay(100);
        StartRecording(monitor.Bounds, $"{monitor.Name} 녹화");
    }
    catch (Exception ex)
    {
        SetStatus($"녹화를 시작하지 못했습니다. {ex.Message}");
        RestoreMainWindowIfNotRecording(mainWindow);
        SetControls(isRecording: false, isBusy: false);
    }
}
```

`StartRecording`에서 선택 FPS를 사용한다.

```csharp
var frameRate = SelectedRecordingFrameRate;
_recordingSession = recorder.StartRawVideoRecording(
    rawVideoPath,
    rect,
    frameRate,
    drawMouse: true);
```

`SetControls`에서 `StopRecordingButton` 참조를 제거한다.

- [ ] **Step 9: 레이아웃 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CapturePageLayoutTests|RecordingPageLayoutTests"
```

Expected: PASS.

- [ ] **Step 10: 커밋**

```powershell
git add -- src\EzShot.App\Services\DisplayMonitorService.cs src\EzShot.App\Services\AppServices.cs src\EzShot.App\Services\ScreenshotCaptureService.cs src\EzShot.App\Views\CapturePage.xaml src\EzShot.App\Views\CapturePage.xaml.cs src\EzShot.App\Views\RecordingPage.xaml src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\CapturePageLayoutTests.cs tests\EzShot.Core.Tests\App\RecordingPageLayoutTests.cs
git commit -m "feat: add monitor selection for capture and recording"
```

---

### Task 4: 캡처 기록 별도 창

**Files:**
- Create: `src/EzShot.App/Views/CaptureHistoryDialog.xaml`
- Create: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`

- [ ] **Step 1: 실패하는 기록 창 레이아웃 테스트 작성**

`tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`를 만든다.

```csharp
using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureHistoryDialogLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CaptureHistoryDialog_Hosts_HistoryPage_In_Dialog_Frame()
    {
        var xaml = XDocument.Load(FindAppFilePath("Views", "CaptureHistoryDialog.xaml"));

        var dialogFrame = xaml
            .Descendants(Presentation + "Frame")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "HistoryDialogFrame");

        Assert.Equal("캡처 기록", (string?)xaml.Root?.Attribute("Title"));
        Assert.NotNull(dialogFrame);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "src", "EzShot.App", directoryName, fileName);
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureHistoryDialogLayoutTests
```

Expected: XAML 파일이 없어서 실패한다.

- [ ] **Step 3: 기록 창 XAML 구현**

`src/EzShot.App/Views/CaptureHistoryDialog.xaml`를 만든다.

```xml
<?xml version="1.0" encoding="utf-8" ?>
<ContentDialog
    x:Class="EzShot.App.Views.CaptureHistoryDialog"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="캡처 기록"
    CloseButtonText="닫기"
    FontFamily="{StaticResource AppFontFamily}"
    MinHeight="680"
    MinWidth="1040"
    Width="1040">
    <ContentDialog.Resources>
        <x:Double x:Key="ContentDialogMaxWidth">1040</x:Double>
    </ContentDialog.Resources>

    <Frame
        x:Name="HistoryDialogFrame"
        MinHeight="560" />
</ContentDialog>
```

- [ ] **Step 4: 기록 창 코드 구현**

`src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`를 만든다.

```csharp
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class CaptureHistoryDialog : ContentDialog
{
    public CaptureHistoryDialog()
    {
        InitializeComponent();
        Loaded += CaptureHistoryDialog_Loaded;
    }

    private void CaptureHistoryDialog_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= CaptureHistoryDialog_Loaded;
        HistoryDialogFrame.Navigate(typeof(HistoryPage));
    }
}
```

- [ ] **Step 5: 기록 창 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureHistoryDialogLayoutTests
```

Expected: PASS.

- [ ] **Step 6: 커밋**

```powershell
git add -- src\EzShot.App\Views\CaptureHistoryDialog.xaml src\EzShot.App\Views\CaptureHistoryDialog.xaml.cs src\EzShot.App\Views\CapturePage.xaml.cs tests\EzShot.Core.Tests\App\CaptureHistoryDialogLayoutTests.cs
git commit -m "feat: open capture history in a dialog"
```

---

### Task 5: 녹화 저장창 수동 품질 UI

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingSaveDialogLayoutTests.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- Test: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패하는 저장창 레이아웃 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingSaveDialogLayoutTests.cs`를 만든다.

```csharp
namespace EzShot.Core.Tests.App;

public sealed class RecordingSaveDialogLayoutTests
{
    [Fact]
    public void RecordingSaveDialog_Uses_Manual_Quality_Controls()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));

        Assert.Contains("ResolutionScaleComboBox", xaml);
        Assert.Contains("OutputFpsComboBox", xaml);
        Assert.Contains("BitrateSlider", xaml);
        Assert.Contains("RecommendedBitrateText", xaml);
        Assert.Contains("BitratePanel", xaml);
        Assert.Contains("FontSize=\"13\"", xaml);
        Assert.DoesNotContain("PresetComboBox", xaml);
        Assert.DoesNotContain("용량 프리셋", xaml);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "src", "EzShot.App", directoryName, fileName);
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }
}
```

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`의 저장창 관련 테스트도 `PresetComboBox` 부재와 새 컨트롤 존재를 확인하도록 갱신한다.

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RecordingSaveDialogLayoutTests|RecordingOverlayWindowVisualTests"
```

Expected: 새 컨트롤이 없어서 실패한다.

- [ ] **Step 3: 저장창 XAML 수정**

`src/EzShot.App/Views/RecordingSaveDialog.xaml`에서 `PresetComboBox`를 제거하고 다음 컨트롤을 추가한다.

```xml
<ComboBox
    x:Name="ResolutionScaleComboBox"
    MinWidth="280"
    Header="해상도 배율"
    SelectedIndex="0">
    <ComboBoxItem Content="x1.0" />
    <ComboBoxItem Content="x0.75" />
    <ComboBoxItem Content="x0.5" />
</ComboBox>

<ComboBox
    x:Name="OutputFpsComboBox"
    MinWidth="280"
    Header="저장 FPS" />

<StackPanel
    x:Name="BitratePanel"
    Spacing="6">
    <TextBlock Text="MP4 비트레이트" />
    <Slider
        x:Name="BitrateSlider"
        Minimum="1"
        Maximum="50"
        StepFrequency="0.5" />
    <TextBlock
        x:Name="RecommendedBitrateText"
        Foreground="{ThemeResource TextFillColorSecondaryBrush}"
        TextWrapping="Wrap" />
</StackPanel>

<TextBlock
    x:Name="EstimatedSizeText"
    FontSize="13"
    Foreground="{ThemeResource TextFillColorSecondaryBrush}"
    TextWrapping="Wrap" />
```

- [ ] **Step 4: 저장창 코드 수정**

`src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`의 생성자에 `sourceFrameRate`를 추가한다.

```csharp
private readonly int _sourceFrameRate;

public RecordingSaveDialog(
    TimeSpan duration,
    ScreenRect sourceRect,
    bool includeSystemAudio,
    int sourceFrameRate,
    Func<CancellationToken, Task<string>> createPreviewAsync)
{
    if (sourceFrameRate <= 0)
    {
        throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "원본 FPS는 0보다 커야 합니다.");
    }

    InitializeComponent();

    _duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
    _sourceRect = sourceRect;
    _includeSystemAudio = includeSystemAudio;
    _sourceFrameRate = sourceFrameRate;
    _createPreviewAsync = createPreviewAsync ?? throw new ArgumentNullException(nameof(createPreviewAsync));

    InitializeOutputFpsOptions();
    InitializeRecommendedBitrate();
    FormatComboBox.SelectionChanged += SaveOption_SelectionChanged;
    ResolutionScaleComboBox.SelectionChanged += SaveOption_SelectionChanged;
    OutputFpsComboBox.SelectionChanged += SaveOption_SelectionChanged;
    BitrateSlider.ValueChanged += SaveOption_ValueChanged;
    Loaded += RecordingSaveDialog_Loaded;
    Closed += RecordingSaveDialog_Closed;
    UpdateEstimate();
}
```

다음 헬퍼를 추가한다.

```csharp
private RecordingResolutionScale SelectedResolutionScale => ResolutionScaleComboBox.SelectedIndex switch
{
    1 => RecordingResolutionScale.ThreeQuarter,
    2 => RecordingResolutionScale.Half,
    _ => RecordingResolutionScale.Full
};

private int SelectedOutputFps => OutputFpsComboBox.SelectedItem is ComboBoxItem item
    && int.TryParse(item.Content?.ToString(), out var fps)
        ? fps
        : Math.Min(30, _sourceFrameRate);

private int SelectedVideoBitrateBitsPerSecond => (int)Math.Round(BitrateSlider.Value * 1_000_000d);

private void InitializeOutputFpsOptions()
{
    OutputFpsComboBox.Items.Clear();
    foreach (var fps in new[] { 8, 12, 15, 24, 30, 60 }.Where(value => value <= _sourceFrameRate))
    {
        OutputFpsComboBox.Items.Add(new ComboBoxItem { Content = fps.ToString(CultureInfo.InvariantCulture) });
    }

    OutputFpsComboBox.SelectedIndex = Math.Max(0, OutputFpsComboBox.Items.Count - 1);
}

private void InitializeRecommendedBitrate()
{
    var (width, height) = CalculateScaledSize();
    var recommended = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(width, height, SelectedOutputFps);
    BitrateSlider.Value = recommended / 1_000_000d;
}

private (int Width, int Height) CalculateScaledSize()
{
    var factor = RecordingSaveQualityFactory.ToScaleFactor(SelectedResolutionScale);
    return (
        Math.Max(1, (int)Math.Round(_sourceRect.Width * factor)),
        Math.Max(1, (int)Math.Round(_sourceRect.Height * factor)));
}
```

`CreateSelection`은 프리셋 없이 수동 품질을 만든다.

```csharp
public RecordingSaveSelection CreateSelection()
{
    return SelectedFormat == RecordingSaveFormat.Gif
        ? RecordingSaveSelection.ForGif(
            RecordingSaveQualityFactory.CreateGifQuality(
                _sourceRect,
                SelectedResolutionScale,
                SelectedOutputFps,
                _sourceFrameRate))
        : RecordingSaveSelection.ForMp4(
            RecordingSaveQualityFactory.CreateMp4Quality(
                _sourceRect,
                SelectedResolutionScale,
                SelectedOutputFps,
                _sourceFrameRate,
                SelectedVideoBitrateBitsPerSecond,
                _includeSystemAudio));
}
```

`RecordingSaveSelection`에서 `RecordingPreset Preset`을 제거한다.

```csharp
public sealed record RecordingSaveSelection(
    RecordingSaveFormat Format,
    Mp4Quality Mp4Quality,
    GifQuality GifQuality)
{
    public string FileExtension => Format == RecordingSaveFormat.Gif ? ".gif" : ".mp4";

    public string FileTypeDescription => Format == RecordingSaveFormat.Gif
        ? "GIF 이미지"
        : "MP4 동영상";

    public static RecordingSaveSelection ForMp4(Mp4Quality quality)
    {
        return new RecordingSaveSelection(RecordingSaveFormat.Mp4, quality, default);
    }

    public static RecordingSaveSelection ForGif(GifQuality quality)
    {
        return new RecordingSaveSelection(RecordingSaveFormat.Gif, default, quality);
    }
}
```

`UpdateEstimate`에서 GIF일 때 `BitratePanel.Visibility = Visibility.Collapsed`, MP4일 때 `Visibility.Visible`을 적용한다.

- [ ] **Step 5: 녹화 페이지에서 sourceFrameRate 전달**

`src/EzShot.App/Views/RecordingPage.xaml.cs`의 저장창 생성부를 다음처럼 수정한다.

```csharp
var dialog = new RecordingSaveDialog(
    actualDuration,
    sourceRect,
    includeSystemAudio,
    sourceFrameRate,
    cancellationToken => CreateRecordingPreviewAsync(
        rawVideoPath,
        sourceRect,
        sourceFrameRate,
        cancellationToken))
{
    XamlRoot = XamlRoot
};
```

- [ ] **Step 6: 저장창 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RecordingSaveDialogLayoutTests|RecordingOverlayWindowVisualTests|FfmpegCommandBuilderTests|RecordingSaveQualityFactoryTests"
```

Expected: PASS.

- [ ] **Step 7: 커밋**

```powershell
git add -- src\EzShot.App\Views\RecordingSaveDialog.xaml src\EzShot.App\Views\RecordingSaveDialog.xaml.cs src\EzShot.App\Views\RecordingPage.xaml.cs src\EzShot.Core\Recording\FfmpegCommandBuilder.cs tests\EzShot.Core.Tests\App\RecordingSaveDialogLayoutTests.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs
git commit -m "feat: use manual recording save controls"
```

---

### Task 6: 설정 화면과 단축키 편집

**Files:**
- Create: `src/EzShot.App/Services/AppCommandKind.cs`
- Create: `src/EzShot.App/Views/HotkeyEditorDialog.xaml`
- Create: `src/EzShot.App/Views/HotkeyEditorDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/SettingsPage.xaml`
- Modify: `src/EzShot.App/Views/SettingsPage.xaml.cs`
- Modify: `src/EzShot.App/Services/AppServices.cs`
- Modify: `src/EzShot.App/App.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/SettingsPageLayoutTests.cs`

- [ ] **Step 1: 실패하는 설정 화면 레이아웃 테스트 작성**

`tests/EzShot.Core.Tests/App/SettingsPageLayoutTests.cs`를 만든다.

```csharp
namespace EzShot.Core.Tests.App;

public sealed class SettingsPageLayoutTests
{
    [Fact]
    public void SettingsPage_Has_FrameRate_And_Hotkey_Editors_Without_Quality_Preset()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));

        Assert.Contains("RecordingFrameRateComboBox", xaml);
        Assert.Contains("DirectCaptureHotkeyButton", xaml);
        Assert.Contains("RegionCaptureHotkeyButton", xaml);
        Assert.Contains("FullscreenCaptureHotkeyButton", xaml);
        Assert.Contains("MonitorCaptureHotkeyButton", xaml);
        Assert.Contains("AreaRecordingHotkeyButton", xaml);
        Assert.Contains("MonitorRecordingHotkeyButton", xaml);
        Assert.Contains("CaptureHistoryHotkeyButton", xaml);
        Assert.DoesNotContain("품질 프리셋", xaml);
        Assert.DoesNotContain("RecordingPreset", xaml);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "src", "EzShot.App", directoryName, fileName);
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter SettingsPageLayoutTests
```

Expected: 새 컨트롤이 없어서 실패한다.

- [ ] **Step 3: 앱 설정 로딩 추가**

`src/EzShot.App/Services/AppServices.cs`에 설정 저장소와 현재 설정을 추가한다.

```csharp
using EzShot.Core.Settings;
using EzShot.Infrastructure.Settings;

public static JsonSettingsStore SettingsStore { get; } = new(
    Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EzShot",
        "settings.json"));

public static AppSettings CurrentSettings { get; private set; } = new();

public static async Task LoadSettingsAsync()
{
    CurrentSettings = await SettingsStore.LoadAsync();
}

public static async Task SaveSettingsAsync(AppSettings settings)
{
    CurrentSettings = settings;
    await SettingsStore.SaveAsync(settings);
}
```

`src/EzShot.App/App.xaml.cs`에서 시작 시 설정을 로딩한다.

```csharp
protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
{
    await AppServices.LoadSettingsAsync();
    _window = new MainWindow();
    _window.Activate();
}
```

- [ ] **Step 4: 명령 ID 추가**

`src/EzShot.App/Services/AppCommandKind.cs`를 만든다.

```csharp
namespace EzShot.App.Services;

public enum AppCommandKind
{
    DirectCapture = 1,
    RegionCapture = 2,
    FullscreenCapture = 3,
    MonitorCapture = 4,
    AreaRecording = 5,
    MonitorRecording = 6,
    CaptureHistory = 7
}
```

- [ ] **Step 5: 단축키 편집 대화상자 추가**

`src/EzShot.App/Views/HotkeyEditorDialog.xaml`를 만든다.

```xml
<?xml version="1.0" encoding="utf-8" ?>
<ContentDialog
    x:Class="EzShot.App.Views.HotkeyEditorDialog"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="단축키 설정"
    CloseButtonText="취소"
    DefaultButton="Primary"
    FontFamily="{StaticResource AppFontFamily}"
    PrimaryButtonText="저장">
    <StackPanel Spacing="12">
        <StackPanel Orientation="Horizontal" Spacing="12">
            <CheckBox x:Name="CtrlCheckBox" Content="Ctrl" />
            <CheckBox x:Name="ShiftCheckBox" Content="Shift" />
            <CheckBox x:Name="AltCheckBox" Content="Alt" />
            <CheckBox x:Name="WinCheckBox" Content="Win" />
        </StackPanel>
        <ComboBox
            x:Name="KeyComboBox"
            MinWidth="180"
            Header="키" />
        <Button
            x:Name="ClearHotkeyButton"
            Click="ClearHotkeyButton_Click"
            Content="없음으로 설정" />
    </StackPanel>
</ContentDialog>
```

`src/EzShot.App/Views/HotkeyEditorDialog.xaml.cs`를 만든다.

```csharp
using EzShot.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class HotkeyEditorDialog : ContentDialog
{
    public HotkeyEditorDialog(HotkeyGesture currentGesture)
    {
        InitializeComponent();
        PopulateKeys();
        ApplyGesture(currentGesture);
    }

    public HotkeyGesture SelectedGesture { get; private set; } = HotkeyGesture.None;

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        PrimaryButtonClick += HotkeyEditorDialog_PrimaryButtonClick;
    }

    private void HotkeyEditorDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (KeyComboBox.SelectedItem is not string key)
        {
            SelectedGesture = HotkeyGesture.None;
            return;
        }

        SelectedGesture = new HotkeyGesture(
            CtrlCheckBox.IsChecked == true,
            ShiftCheckBox.IsChecked == true,
            AltCheckBox.IsChecked == true,
            WinCheckBox.IsChecked == true,
            key);
    }

    private void ClearHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedGesture = HotkeyGesture.None;
        Hide();
    }

    private void PopulateKeys()
    {
        foreach (var key in Enumerable.Range('A', 26).Select(value => ((char)value).ToString()))
        {
            KeyComboBox.Items.Add(key);
        }

        foreach (var key in Enumerable.Range('0', 10).Select(value => ((char)value).ToString()))
        {
            KeyComboBox.Items.Add(key);
        }
    }

    private void ApplyGesture(HotkeyGesture gesture)
    {
        CtrlCheckBox.IsChecked = gesture.Ctrl;
        ShiftCheckBox.IsChecked = gesture.Shift;
        AltCheckBox.IsChecked = gesture.Alt;
        WinCheckBox.IsChecked = gesture.Win;
        KeyComboBox.SelectedItem = gesture.IsAssigned ? gesture.Key : null;
        SelectedGesture = gesture;
    }
}
```

- [ ] **Step 6: 설정 페이지 XAML 구현**

`src/EzShot.App/Views/SettingsPage.xaml`의 깨진 한글을 수정하고 품질 프리셋 콤보박스를 제거한다. 원본 FPS와 단축키 버튼을 추가한다.

```xml
<ComboBox
    x:Name="RecordingFrameRateComboBox"
    MinWidth="220"
    Header="원본 녹화 FPS"
    SelectionChanged="RecordingFrameRateComboBox_SelectionChanged">
    <ComboBoxItem Content="15" />
    <ComboBoxItem Content="24" />
    <ComboBoxItem Content="30" />
    <ComboBoxItem Content="60" />
</ComboBox>
```

단축키 버튼은 다음 이름을 사용한다.

```xml
<Button x:Name="DirectCaptureHotkeyButton" Click="DirectCaptureHotkeyButton_Click" />
<Button x:Name="RegionCaptureHotkeyButton" Click="RegionCaptureHotkeyButton_Click" />
<Button x:Name="FullscreenCaptureHotkeyButton" Click="FullscreenCaptureHotkeyButton_Click" />
<Button x:Name="MonitorCaptureHotkeyButton" Click="MonitorCaptureHotkeyButton_Click" />
<Button x:Name="AreaRecordingHotkeyButton" Click="AreaRecordingHotkeyButton_Click" />
<Button x:Name="MonitorRecordingHotkeyButton" Click="MonitorRecordingHotkeyButton_Click" />
<Button x:Name="CaptureHistoryHotkeyButton" Click="CaptureHistoryHotkeyButton_Click" />
```

- [ ] **Step 7: 설정 페이지 코드 구현**

`src/EzShot.App/Views/SettingsPage.xaml.cs`를 다음 구조로 확장한다.

```csharp
using EzShot.App.Services;
using EzShot.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class SettingsPage : Page
{
    private AppSettings _settings;
    private bool _isLoading;

    public SettingsPage()
    {
        InitializeComponent();
        _settings = AppServices.CurrentSettings;
        LoadSettingsToControls();
    }

    private void LoadSettingsToControls()
    {
        _isLoading = true;
        SelectFrameRate(_settings.RecordingFrameRate);
        RefreshHotkeyButtons();
        _isLoading = false;
    }

    private async void RecordingFrameRateComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        if (RecordingFrameRateComboBox.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Content?.ToString(), out var fps))
        {
            await SaveSettingsAsync(_settings with { RecordingFrameRate = fps });
        }
    }

    private async Task EditHotkeyAsync(AppCommandKind commandKind)
    {
        var current = GetHotkey(commandKind);
        var dialog = new HotkeyEditorDialog(current)
        {
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary && dialog.SelectedGesture != HotkeyGesture.None)
        {
            return;
        }

        var updated = SetHotkey(_settings, commandKind, dialog.SelectedGesture);
        if (HasDuplicateHotkeys(updated))
        {
            SettingsStatusText.Text = "같은 단축키가 이미 설정되어 있습니다.";
            return;
        }

        await SaveSettingsAsync(updated);
    }

    private async Task SaveSettingsAsync(AppSettings settings)
    {
        _settings = settings;
        await AppServices.SaveSettingsAsync(settings);
        RefreshHotkeyButtons();
        SettingsStatusText.Text = "설정이 저장되었습니다.";
        (AppServices.MainWindow as MainWindow)?.RefreshGlobalHotkeys();
    }
}
```

각 버튼 클릭 핸들러는 `EditHotkeyAsync`를 호출한다.

```csharp
private async void DirectCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
{
    await EditHotkeyAsync(AppCommandKind.DirectCapture);
}
```

나머지 버튼도 같은 패턴으로 `AppCommandKind`만 바꾼다.

- [ ] **Step 8: 설정 화면 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter SettingsPageLayoutTests
```

Expected: PASS.

- [ ] **Step 9: 커밋**

```powershell
git add -- src\EzShot.App\Services\AppCommandKind.cs src\EzShot.App\Services\AppServices.cs src\EzShot.App\App.xaml.cs src\EzShot.App\Views\HotkeyEditorDialog.xaml src\EzShot.App\Views\HotkeyEditorDialog.xaml.cs src\EzShot.App\Views\SettingsPage.xaml src\EzShot.App\Views\SettingsPage.xaml.cs tests\EzShot.Core.Tests\App\SettingsPageLayoutTests.cs
git commit -m "feat: add user configurable hotkeys settings"
```

---

### Task 7: 전역 단축키 등록과 명령 실행

**Files:**
- Create: `src/EzShot.App/Services/HotkeyRegistrationManager.cs`
- Modify: `src/EzShot.App/MainWindow.xaml`
- Modify: `src/EzShot.App/MainWindow.xaml.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Hotkeys/Win32HotkeyServiceTests.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 단축키 서비스 테스트 보강**

`tests/EzShot.Infrastructure.Tests/Hotkeys/Win32HotkeyServiceTests.cs`에 실패 메시지가 깨지지 않도록 예외 타입만 보던 테스트를 메시지까지 확인하게 추가한다.

```csharp
[Fact]
public void BuildVirtualKey_Throws_Korean_Message_For_Unassigned_Gesture()
{
    var exception = Assert.Throws<ArgumentException>(() => Win32HotkeyService.BuildVirtualKey(HotkeyGesture.None));

    Assert.Contains("할당되지 않은 단축키", exception.Message);
}
```

- [ ] **Step 2: Win32HotkeyService 메시지 수정**

`src/EzShot.Infrastructure/Hotkeys/Win32HotkeyService.cs`의 깨진 메시지를 수정한다.

```csharp
throw new ArgumentException("할당되지 않은 단축키는 가상 키로 변환할 수 없습니다.", nameof(gesture));
```

```csharp
throw new ArgumentException("전역 단축키는 A-Z 또는 0-9 키만 지원합니다.", nameof(gesture));
```

- [ ] **Step 3: 단축키 등록 매니저 구현**

`src/EzShot.App/Services/HotkeyRegistrationManager.cs`를 만든다.

```csharp
using EzShot.Core.Settings;
using EzShot.Infrastructure.Hotkeys;

namespace EzShot.App.Services;

public sealed class HotkeyRegistrationManager : IDisposable
{
    private readonly Win32HotkeyService _hotkeyService = new();
    private readonly Dictionary<int, AppCommandKind> _commandsById = new();
    private nint _windowHandle;

    public IReadOnlyDictionary<int, AppCommandKind> CommandsById => _commandsById;

    public void RegisterAll(nint windowHandle, AppSettings settings)
    {
        UnregisterAll();
        _windowHandle = windowHandle;

        Register(AppCommandKind.DirectCapture, settings.DirectCaptureHotkey);
        Register(AppCommandKind.RegionCapture, settings.RegionCaptureHotkey);
        Register(AppCommandKind.FullscreenCapture, settings.FullscreenCaptureHotkey);
        Register(AppCommandKind.MonitorCapture, settings.MonitorCaptureHotkey);
        Register(AppCommandKind.AreaRecording, settings.AreaRecordingHotkey);
        Register(AppCommandKind.MonitorRecording, settings.MonitorRecordingHotkey);
        Register(AppCommandKind.CaptureHistory, settings.CaptureHistoryHotkey);
    }

    public bool TryGetCommand(int id, out AppCommandKind commandKind)
    {
        return _commandsById.TryGetValue(id, out commandKind);
    }

    public void UnregisterAll()
    {
        if (_windowHandle == nint.Zero)
        {
            _commandsById.Clear();
            return;
        }

        foreach (var id in _commandsById.Keys.ToArray())
        {
            _hotkeyService.Unregister(_windowHandle, id);
        }

        _commandsById.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
    }

    private void Register(AppCommandKind commandKind, HotkeyGesture gesture)
    {
        if (!gesture.IsAssigned)
        {
            return;
        }

        var id = (int)commandKind;
        if (_hotkeyService.Register(_windowHandle, id, gesture))
        {
            _commandsById[id] = commandKind;
        }
    }
}
```

- [ ] **Step 4: 메인 창 한글 메뉴 수정**

`src/EzShot.App/MainWindow.xaml`의 깨진 텍스트를 다음으로 바꾼다.

```xml
<NavigationViewItem
    x:Name="CaptureNavigationItem"
    Content="캡처"
    Icon="Camera"
    Tag="capture" />
<NavigationViewItem
    Content="녹화"
    Icon="Video"
    Tag="recording" />
<NavigationViewItem
    Content="설정"
    Icon="Setting"
    Tag="settings" />
```

- [ ] **Step 5: MainWindow 전역 단축키 연결**

`src/EzShot.App/MainWindow.xaml.cs`에 `HotkeyRegistrationManager`를 추가하고 `WM_HOTKEY` 메시지를 처리한다. WinUI 3에서 창 메시지를 받기 위해 `SetWindowSubclass`를 사용한다.

```csharp
private const int WmHotkey = 0x0312;
private readonly HotkeyRegistrationManager _hotkeyRegistrationManager = new();
private readonly SubclassProc _subclassProc;
private nint _windowHandle;

public MainWindow()
{
    InitializeComponent();
    AppServices.MainWindow = this;
    _subclassProc = WindowSubclassProc;
    _windowHandle = WindowNative.GetWindowHandle(this);
    SetWindowSubclass(_windowHandle, _subclassProc, 1, nint.Zero);
    RefreshGlobalHotkeys();
}

public void RefreshGlobalHotkeys()
{
    if (_windowHandle != nint.Zero)
    {
        _hotkeyRegistrationManager.RegisterAll(_windowHandle, AppServices.CurrentSettings);
    }
}

private nint WindowSubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint subclassId, nint refData)
{
    if (message == WmHotkey
        && _hotkeyRegistrationManager.TryGetCommand(wParam.ToInt32(), out var commandKind))
    {
        _ = DispatcherQueue.TryEnqueue(async () => await ExecuteCommandAsync(commandKind));
        return nint.Zero;
    }

    return DefSubclassProc(hwnd, message, wParam, lParam);
}
```

명령 실행 메서드를 추가한다.

```csharp
private async Task ExecuteCommandAsync(AppCommandKind commandKind)
{
    switch (commandKind)
    {
        case AppCommandKind.DirectCapture:
            await ExecuteCaptureCommandAsync(page => page.ExecuteDirectCaptureAsync());
            break;
        case AppCommandKind.RegionCapture:
            await ExecuteCaptureCommandAsync(page => page.ExecuteRegionCaptureAsync());
            break;
        case AppCommandKind.FullscreenCapture:
            await ExecuteCaptureCommandAsync(page => page.ExecuteFullScreenCaptureAsync());
            break;
        case AppCommandKind.MonitorCapture:
            await ExecuteCaptureCommandAsync(page => page.ExecuteMonitorCaptureAsync());
            break;
        case AppCommandKind.AreaRecording:
            await ExecuteRecordingCommandAsync(page => page.StartAreaRecordingAsync());
            break;
        case AppCommandKind.MonitorRecording:
            await ExecuteRecordingCommandAsync(page => page.StartMonitorRecordingAsync());
            break;
        case AppCommandKind.CaptureHistory:
            await ExecuteCaptureCommandAsync(page => page.OpenHistoryDialogAsync());
            break;
    }
}

private async Task ExecuteCaptureCommandAsync(Func<CapturePage, Task> action)
{
    NavigateToPage(typeof(CapturePage));
    if (ContentFrame.Content is CapturePage page)
    {
        await action(page);
    }
}

private async Task ExecuteRecordingCommandAsync(Func<RecordingPage, Task> action)
{
    NavigateToPage(typeof(RecordingPage));
    if (ContentFrame.Content is RecordingPage page)
    {
        await action(page);
    }
}
```

P/Invoke 선언을 추가한다.

```csharp
private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint subclassId, nint refData);

[DllImport("comctl32.dll", SetLastError = true)]
private static extern bool SetWindowSubclass(nint hwnd, SubclassProc subclassProc, nuint subclassId, nint refData);

[DllImport("comctl32.dll", SetLastError = true)]
private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc subclassProc, nuint subclassId);

[DllImport("comctl32.dll")]
private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
```

`MainWindow_Closed`에서 해제한다.

```csharp
_hotkeyRegistrationManager.Dispose();
if (_windowHandle != nint.Zero)
{
    RemoveWindowSubclass(_windowHandle, _subclassProc, 1);
    _windowHandle = nint.Zero;
}
```

- [ ] **Step 6: 페이지 public 명령 메서드 추가**

`CapturePage.xaml.cs`의 기존 클릭 핸들러를 public 메서드 호출로 바꾼다.

```csharp
private async void AreaCaptureButton_Click(object sender, RoutedEventArgs e)
{
    await ExecuteDirectCaptureAsync();
}

public Task ExecuteDirectCaptureAsync()
{
    return RunCaptureAsync(async () =>
    {
        var rect = await SelectCaptureRectAsync();
        if (rect is null)
        {
            SetStatus("직접 지정이 취소되었습니다.");
            return;
        }

        AppServices.LastCaptureRect = rect.Value;
        await Task.Delay(120);
        await CaptureAndStoreAsync("직접 지정", rect.Value);
    });
}
```

`FixedRectangleCaptureButton_Click`, `FullScreenCaptureButton_Click`도 각각 `ExecuteRegionCaptureAsync`, `ExecuteFullScreenCaptureAsync`로 분리한다.

`RecordingPage.xaml.cs`의 `StartAreaRecordingAsync`와 `StartMonitorRecordingAsync`는 public으로 유지한다.

- [ ] **Step 7: 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter Win32HotkeyServiceTests
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingOverlayWindowVisualTests
```

Expected: PASS.

- [ ] **Step 8: 커밋**

```powershell
git add -- src\EzShot.App\Services\HotkeyRegistrationManager.cs src\EzShot.App\MainWindow.xaml src\EzShot.App\MainWindow.xaml.cs src\EzShot.App\Views\CapturePage.xaml.cs src\EzShot.App\Views\RecordingPage.xaml.cs src\EzShot.Infrastructure\Hotkeys\Win32HotkeyService.cs tests\EzShot.Infrastructure.Tests\Hotkeys\Win32HotkeyServiceTests.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: wire global hotkeys to app commands"
```

---

### Task 8: 전체 검증과 앱 빌드

**Files:**
- Verify only.

- [ ] **Step 1: 전체 Core 테스트 실행**

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 테스트 PASS.

- [ ] **Step 2: 전체 Infrastructure 테스트 실행**

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 테스트 PASS.

- [ ] **Step 3: 앱 빌드**

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected: `Build succeeded.` 및 오류 0개.

- [ ] **Step 4: 수동 실행 확인**

Visual Studio 또는 다음 명령으로 앱을 실행한다.

```powershell
dotnet run --project src\EzShot.App\EzShot.App.csproj
```

수동 확인 항목:

- 캡처 화면에서 기록이 내장되어 있지 않고 `기록 보기` 버튼이 별도 창을 연다.
- 캡처 화면에서 모니터 선택 목록이 현재 모니터 개수만큼 표시된다.
- 선택 모니터 캡처가 해당 모니터만 캡처한다.
- 녹화 화면에 중지 버튼이 없다.
- 녹화 화면에서 원본 FPS를 선택한 뒤 영역 녹화와 선택 모니터 녹화가 시작된다.
- 녹화 중 Esc를 누르면 녹화가 중지되고 저장/미리보기 창이 열린다.
- 저장창에서 MP4/GIF를 전환하면 GIF에서 비트레이트 슬라이더가 숨겨진다.
- 예상 용량이 작은 회색 텍스트로 표시된다.
- 설정 화면에서 단축키를 지정하고 앱을 재시작해도 유지된다.
- 지정한 전역 단축키가 해당 기능을 실행한다.

- [ ] **Step 5: 최종 상태 확인**

```powershell
git status --short
```

Expected: 구현 파일 변경만 남아 있거나, 모든 태스크 커밋을 완료했다면 작업 트리가 기존 미커밋 파일 외에는 깨끗하다.

