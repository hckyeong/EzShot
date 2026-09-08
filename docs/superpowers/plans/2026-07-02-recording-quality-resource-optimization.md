# Recording Quality Resource Optimization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 게임처럼 움직임과 색 변화가 큰 화면 녹화에서 깨짐을 줄이면서 CPU, GPU, 디스크 사용량을 사용자가 예측 가능한 범위로 제어한다.

**Architecture:** 현재 배포된 `gdigrab -> H.264 MKV 임시 저장 -> MP4/GIF 저장` 구조는 유지하고, 실시간 인코딩 옵션을 프로필과 인코더 전략으로 분리한다. FFmpeg 인코더는 `ffmpeg -encoders`와 짧은 dry-run을 모두 통과한 경우에만 선택하고, 실패하면 안전한 하위 인코더로 내려간다. Windows Graphics Capture와 Desktop Duplication 전환은 이번 계획에서 측정과 격리 레이어까지만 만들고, 실제 네이티브 캡처 파이프라인은 별도 구현 계획으로 분리한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Windows App SDK, FFmpeg `gdigrab`, FFmpeg `h264_mf`/`h264_nvenc`/`h264_qsv`/`h264_amf`, MKV, WASAPI loopback WAV, xUnit, Inno Setup.

---

## 근거

- 현재 `FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs()`는 `h264_mf`, `-rate_control cbr`, 단일 비트레이트 정책에 고정되어 있다. 게임 화면처럼 장면 변화가 심한 경우 CBR 고정값은 순간 품질이 무너질 수 있다.
- FFmpeg 공식 문서는 `gdigrab`이 Windows 화면 영역 캡처를 제공한다고 설명하며, 현재 구조를 유지하는 근거가 된다. 단, 이는 Win32 GDI 기반이므로 GPU surface 기반 캡처와 비교하면 고모션 화면에서 비용과 품질 한계가 있다.
- FFmpeg MediaFoundation 문서는 `h264_mf`, `hevc_mf`, `av1_mf`가 소프트웨어와 하드웨어 인코딩을 모두 지원하고, `rate_control`에 `cbr`, `pc_vbr`, `quality` 같은 모드가 있음을 명시한다. 따라서 CBR 하나만 쓰는 현재 구조는 개선 여지가 있다.
- Microsoft Windows Graphics Capture는 `Direct3D11CaptureFramePool`과 `Direct3D11CaptureFrame`을 통해 D3D surface 기반 프레임을 제공한다. Desktop Duplication API도 DXGI surface로 데스크톱 프레임 업데이트를 받기 때문에, 장기적으로는 GDI 캡처보다 네이티브 GPU 경로가 맞다.
- NVIDIA Video Codec SDK는 NVENC가 CUDA core와 분리된 하드웨어 인코더이며 H.264, HEVC, AV1 인코딩을 지원한다고 설명한다. EzShot은 특정 GPU에 종속되면 안 되므로 NVENC는 자동 선택 후보 중 하나로만 둔다.

## 참고 자료

- FFmpeg `gdigrab`: https://ffmpeg.org/ffmpeg-devices.html#gdigrab
- FFmpeg MediaFoundation encoder: https://ffmpeg.org/ffmpeg-codecs.html#MediaFoundation
- Windows Graphics Capture: https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture
- Desktop Duplication API: https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api
- NVIDIA Video Codec SDK: https://developer.nvidia.com/video-codec-sdk

## 범위

이번 계획에서 구현하는 범위:

- 녹화 중 임시 MKV 인코딩용 품질 프로필을 추가한다.
- 프로필별 비트레이트, 최대 비트레이트, rate control, 인코더 선호도를 계산한다.
- `h264_mf`, `h264_nvenc`, `h264_qsv`, `h264_amf`를 감지하고 dry-run으로 실제 사용 가능성을 검증한다.
- 실시간 녹화 FFmpeg 인자를 인코더 전략별 builder로 분리한다.
- 설정 화면에 "녹화 인코딩 프로필"을 추가하되, 기존 저장창의 최종 MP4/GIF 품질 선택과 섞지 않는다.
- FFmpeg 녹화 실패 시 프로필, 선택 인코더, rate control, stderr tail을 최근 10개 제품 진단 기록으로 남긴다.
- 테스트, Release 빌드, portable/installer 패키징, 1080p/1440p 수동 녹화 점검을 수행한다.

이번 계획에서 직접 구현하지 않는 범위:

- Windows Graphics Capture 또는 Desktop Duplication 기반 네이티브 캡처 엔진.
- HEVC/AV1을 임시 녹화 기본 코덱으로 전환.
- 최종 MP4 저장창의 비트레이트 슬라이더 정책 변경.
- 녹화 중 시스템 오디오를 FFmpeg에 실시간 mux하는 구조.

## 프로필 정책

| 프로필 | 목적 | 임시 MKV 비트레이트 | rate control | 인코더 우선순위 |
| --- | --- | --- | --- | --- |
| `Standard` | 현재 기본 사용감 유지 | `pixelsPerSecond * 0.14`, 4-50 Mbps | `PeakConstrainedVbr` | `h264_mf`, `h264_nvenc`, `h264_qsv`, `h264_amf` |
| `Game` | 고모션/색 변화 화면 안정성 | `pixelsPerSecond * 0.24`, 8-120 Mbps | `PeakConstrainedVbr` | `h264_nvenc`, `h264_qsv`, `h264_amf`, `h264_mf` |
| `StorageSaver` | 긴 녹화와 작은 용량 | `pixelsPerSecond * 0.08`, 3-20 Mbps | `PeakConstrainedVbr` | `h264_mf`, `h264_qsv`, `h264_nvenc`, `h264_amf` |
| `HighQuality` | 용량보다 품질 우선 | `pixelsPerSecond * 0.32`, 12-160 Mbps | `Quality` | `h264_nvenc`, `h264_qsv`, `h264_amf`, `h264_mf` |

프로필은 녹화 중 임시 MKV 품질만 바꾼다. 최종 저장창의 MP4 해상도, FPS, 비트레이트, GIF 옵션은 기존 UI 정책을 유지한다.

## 파일 구조

- Create: `src/EzShot.Core/Recording/RecordingQualityProfile.cs`
  - 실시간 임시 녹화 품질 프로필 enum.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingRateControlMode.cs`
  - FFmpeg 인코더별 rate control 의도를 표현하는 enum.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingEncoderKind.cs`
  - 실시간 녹화 후보 인코더 enum.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingProfilePolicy.cs`
  - 프로필, 영역, FPS, 지원 인코더 목록을 받아 `RealtimeRecordingEncodingOptions`를 만든다.
- Modify: `src/EzShot.Core/Recording/RealtimeRecordingEncodingOptions.cs`
  - 프로필, 인코더 종류, rate control, 최대 비트레이트, 품질값을 추가한다.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingFfmpegArgsBuilder.cs`
  - 실시간 녹화용 FFmpeg 인자 생성을 인코더별로 분리한다.
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
  - `BuildGdiGrabEncodedVideoArgs()`가 새 builder를 호출하게 한다.
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegEncoderCapabilityProbe.cs`
  - 후보 인코더를 감지하고 각 후보 dry-run 결과를 반환한다.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegRecordingDiagnostics.cs`
  - FFmpeg 녹화 실패 진단 record.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegRecordingDiagnosticsStore.cs`
  - 최근 10개 실패 진단을 LocalAppData에 저장한다.
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegScreenRecorder.cs`
  - 시작 인자와 stop 실패 정보를 진단 store에 전달할 수 있게 한다.
- Modify: `src/EzShot.Core/Settings/AppSettings.cs`
  - 녹화 인코딩 프로필 설정 추가.
- Modify: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`
  - 프로필 기본값 normalize.
- Modify: `src/EzShot.App/Services/AppServices.cs`
  - capability probe 결과를 profile policy에 연결한다.
- Modify: `src/EzShot.App/Views/SettingsPage.xaml`
  - 녹화 설정 섹션에 프로필 ComboBox 추가.
- Modify: `src/EzShot.App/Views/SettingsPage.xaml.cs`
  - 프로필 선택 저장 로직 추가.
- Modify tests under `tests/EzShot.Core.Tests` and `tests/EzShot.Infrastructure.Tests`
  - 정책, 인자, probe, 설정 저장, 진단 store 회귀 테스트.

## 서브에이전트 분할

- Agent A: Task 1-2, Core 모델과 정책.
- Agent B: Task 3-4, FFmpeg 인코더 probe와 인자 builder.
- Agent C: Task 5-6, AppServices 연결과 설정 UI.
- Agent D: Task 7, 제품 진단 기록.
- Main agent: Task 8, 리뷰, 테스트, Release 빌드, portable/installer 패키징, 수동 검증 보고.

### Task 1: 녹화 인코딩 프로필 설정 모델 추가

**Files:**
- Create: `src/EzShot.Core/Recording/RecordingQualityProfile.cs`
- Modify: `src/EzShot.Core/Settings/AppSettings.cs`
- Modify: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Settings/JsonSettingsStoreTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests\EzShot.Infrastructure.Tests\Settings\JsonSettingsStoreTests.cs`에 추가한다.

```csharp
[Fact]
public async Task SaveAsync_And_LoadAsync_Preserves_RecordingQualityProfile()
{
    var settingsPath = Path.Combine(_testDirectory, "settings.json");
    var store = new JsonSettingsStore(settingsPath);
    var settings = new AppSettings
    {
        RecordingFrameRate = 60,
        RecordingQualityProfile = RecordingQualityProfile.Game
    };

    await store.SaveAsync(settings);
    var loaded = await store.LoadAsync();

    Assert.Equal(RecordingQualityProfile.Game, loaded.RecordingQualityProfile);
}

[Fact]
public async Task LoadAsync_Normalizes_Default_RecordingQualityProfile()
{
    var settingsPath = Path.Combine(_testDirectory, "settings.json");
    Directory.CreateDirectory(_testDirectory);
    await File.WriteAllTextAsync(settingsPath, """
    {
      "RecordingFrameRate": 30
    }
    """);
    var store = new JsonSettingsStore(settingsPath);

    var settings = await store.LoadAsync();

    Assert.Equal(RecordingQualityProfile.Standard, settings.RecordingQualityProfile);
}
```

파일 상단에 `using EzShot.Core.Recording;`을 추가한다.

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "RecordingQualityProfile"
```

Expected: `RecordingQualityProfile` 타입 또는 `AppSettings.RecordingQualityProfile` 속성이 없어 실패한다.

- [ ] **Step 3: Core enum과 설정 속성 추가**

Create `src\EzShot.Core\Recording\RecordingQualityProfile.cs`.

```csharp
namespace EzShot.Core.Recording;

public enum RecordingQualityProfile
{
    Standard,
    Game,
    StorageSaver,
    HighQuality
}
```

Modify `src\EzShot.Core\Settings\AppSettings.cs`.

```csharp
using EzShot.Core.Recording;

namespace EzShot.Core.Settings;

public sealed record AppSettings
{
    public HotkeyGesture DirectCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture RegionCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture FullscreenCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture MonitorCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture UnitRegionCaptureHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture AreaRecordingHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture UnitRegionRecordingHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture MonitorRecordingHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture CaptureHistoryHotkey { get; init; } = HotkeyGesture.None;
    public HotkeyGesture ShowMainWindowHotkey { get; init; } = HotkeyGesture.None;
    public int RecordingFrameRate { get; init; } = 30;
    public RecordingQualityProfile RecordingQualityProfile { get; init; } = RecordingQualityProfile.Standard;
    public bool CopyScreenshotToClipboard { get; init; } = true;
    public bool IncludeSystemAudio { get; init; }
    public bool StartWithWindows { get; init; }
}
```

- [ ] **Step 4: 설정 normalize 추가**

Modify `src\EzShot.Infrastructure\Settings\JsonSettingsStore.cs`.

```csharp
using System.Text.Json;
using EzShot.Core.Recording;
using EzShot.Core.Settings;

namespace EzShot.Infrastructure.Settings;
```

`Normalize()`의 `return settings with`에 추가한다.

```csharp
RecordingFrameRate = settings.RecordingFrameRate > 0 ? settings.RecordingFrameRate : 30,
RecordingQualityProfile = Enum.IsDefined(settings.RecordingQualityProfile)
    ? settings.RecordingQualityProfile
    : RecordingQualityProfile.Standard
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "RecordingQualityProfile|JsonSettingsStoreTests"
```

Expected: 설정 저장소 테스트가 통과한다.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.Core\Recording\RecordingQualityProfile.cs src\EzShot.Core\Settings\AppSettings.cs src\EzShot.Infrastructure\Settings\JsonSettingsStore.cs tests\EzShot.Infrastructure.Tests\Settings\JsonSettingsStoreTests.cs
git commit -m "feat: add recording encoding profile setting"
```

### Task 2: 프로필 기반 실시간 인코딩 옵션 정책 추가

**Files:**
- Create: `src/EzShot.Core/Recording/RealtimeRecordingRateControlMode.cs`
- Create: `src/EzShot.Core/Recording/RealtimeRecordingEncoderKind.cs`
- Create: `src/EzShot.Core/Recording/RealtimeRecordingProfilePolicy.cs`
- Modify: `src/EzShot.Core/Recording/RealtimeRecordingEncodingOptions.cs`
- Test: `tests/EzShot.Core.Tests/Recording/RealtimeRecordingProfilePolicyTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests\EzShot.Core.Tests\Recording\RealtimeRecordingProfilePolicyTests.cs`.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingProfilePolicyTests
{
    [Fact]
    public void CreateOptions_Standard_Uses_Mf_With_PeakConstrainedVbr()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Standard,
            supported);

        Assert.Equal(RecordingQualityProfile.Standard, options.Profile);
        Assert.Equal(RealtimeRecordingEncoderKind.MediaFoundationH264, options.EncoderKind);
        Assert.Equal(RealtimeRecordingRateControlMode.PeakConstrainedVbr, options.RateControlMode);
        Assert.InRange(options.VideoBitrateBitsPerSecond, 10_000_000, 30_000_000);
        Assert.Equal(50_000_000, options.MaxVideoBitrateBitsPerSecond);
        Assert.Equal(120, options.KeyFrameInterval);
    }

    [Fact]
    public void CreateOptions_Game_Prefers_Nvidia_When_Available_And_Raises_Bitrate()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264
        };

        var standard = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Standard,
            supported);
        var game = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Game,
            supported);

        Assert.Equal(RealtimeRecordingEncoderKind.NvidiaH264, game.EncoderKind);
        Assert.True(game.VideoBitrateBitsPerSecond > standard.VideoBitrateBitsPerSecond);
        Assert.Equal(120_000_000, game.MaxVideoBitrateBitsPerSecond);
    }

    [Fact]
    public void CreateOptions_StorageSaver_Lowers_Bitrate_Without_Changing_User_Fps()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 2560, 1440),
            60,
            RecordingQualityProfile.StorageSaver,
            supported);

        Assert.Equal(60, options.FrameRate);
        Assert.Equal(20_000_000, options.MaxVideoBitrateBitsPerSecond);
        Assert.InRange(options.VideoBitrateBitsPerSecond, 3_000_000, 20_000_000);
    }

    [Fact]
    public void CreateOptions_Throws_When_No_Usable_H264_Encoder_Exists()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RealtimeRecordingProfilePolicy.CreateOptions(
                new ScreenRect(0, 0, 1280, 720),
                30,
                RecordingQualityProfile.Standard,
                new HashSet<RealtimeRecordingEncoderKind>()));

        Assert.Contains("사용 가능한 H.264 인코더를 찾을 수 없습니다.", exception.Message);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RealtimeRecordingProfilePolicyTests
```

Expected: 새 enum과 policy가 없어 실패한다.

- [ ] **Step 3: enum과 options 확장**

Create `src\EzShot.Core\Recording\RealtimeRecordingRateControlMode.cs`.

```csharp
namespace EzShot.Core.Recording;

public enum RealtimeRecordingRateControlMode
{
    ConstantBitrate,
    PeakConstrainedVbr,
    Quality
}
```

Create `src\EzShot.Core\Recording\RealtimeRecordingEncoderKind.cs`.

```csharp
namespace EzShot.Core.Recording;

public enum RealtimeRecordingEncoderKind
{
    MediaFoundationH264,
    NvidiaH264,
    IntelQuickSyncH264,
    AmdH264
}
```

Modify `src\EzShot.Core\Recording\RealtimeRecordingEncodingOptions.cs`.

```csharp
namespace EzShot.Core.Recording;

public sealed record RealtimeRecordingEncodingOptions(
    int FrameRate,
    int VideoBitrateBitsPerSecond,
    bool UseHardwareEncoding,
    int KeyFrameInterval,
    RecordingQualityProfile Profile,
    RealtimeRecordingEncoderKind EncoderKind,
    RealtimeRecordingRateControlMode RateControlMode,
    int MaxVideoBitrateBitsPerSecond,
    int Quality);
```

- [ ] **Step 4: policy 구현**

Create `src\EzShot.Core\Recording\RealtimeRecordingProfilePolicy.cs`.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingProfilePolicy
{
    public static RealtimeRecordingEncodingOptions CreateOptions(
        ScreenRect sourceRect,
        int frameRate,
        RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "FPS는 0보다 커야 합니다.");
        }

        ArgumentNullException.ThrowIfNull(supportedEncoders);

        var encoder = SelectEncoder(profile, supportedEncoders);
        var rule = GetRule(profile);
        var pixelsPerSecond = (double)sourceRect.Width * sourceRect.Height * frameRate;
        var bitrate = (int)Math.Round(pixelsPerSecond * rule.BitsPerPixelFrame, MidpointRounding.AwayFromZero);
        bitrate = Math.Clamp(bitrate, rule.MinimumBitrate, rule.MaximumBitrate);

        return new RealtimeRecordingEncodingOptions(
            frameRate,
            bitrate,
            UseHardwareEncoding: encoder == RealtimeRecordingEncoderKind.MediaFoundationH264,
            KeyFrameInterval: frameRate * 2,
            profile,
            encoder,
            rule.RateControlMode,
            rule.MaximumBitrate,
            rule.Quality);
    }

    private static RealtimeRecordingEncoderKind SelectEncoder(
        RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders)
    {
        var order = profile switch
        {
            RecordingQualityProfile.Game => new[]
            {
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264,
                RealtimeRecordingEncoderKind.MediaFoundationH264
            },
            RecordingQualityProfile.HighQuality => new[]
            {
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264,
                RealtimeRecordingEncoderKind.MediaFoundationH264
            },
            RecordingQualityProfile.StorageSaver => new[]
            {
                RealtimeRecordingEncoderKind.MediaFoundationH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.AmdH264
            },
            _ => new[]
            {
                RealtimeRecordingEncoderKind.MediaFoundationH264,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264
            }
        };

        foreach (var candidate in order)
        {
            if (supportedEncoders.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("사용 가능한 H.264 인코더를 찾을 수 없습니다.");
    }

    private static ProfileRule GetRule(RecordingQualityProfile profile)
    {
        return profile switch
        {
            RecordingQualityProfile.Game => new ProfileRule(
                MinimumBitrate: 8_000_000,
                MaximumBitrate: 120_000_000,
                BitsPerPixelFrame: 0.24d,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 82),
            RecordingQualityProfile.StorageSaver => new ProfileRule(
                MinimumBitrate: 3_000_000,
                MaximumBitrate: 20_000_000,
                BitsPerPixelFrame: 0.08d,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 65),
            RecordingQualityProfile.HighQuality => new ProfileRule(
                MinimumBitrate: 12_000_000,
                MaximumBitrate: 160_000_000,
                BitsPerPixelFrame: 0.32d,
                RealtimeRecordingRateControlMode.Quality,
                Quality: 90),
            _ => new ProfileRule(
                MinimumBitrate: 4_000_000,
                MaximumBitrate: 50_000_000,
                BitsPerPixelFrame: 0.14d,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 75)
        };
    }

    private sealed record ProfileRule(
        int MinimumBitrate,
        int MaximumBitrate,
        double BitsPerPixelFrame,
        RealtimeRecordingRateControlMode RateControlMode,
        int Quality);
}
```

- [ ] **Step 5: 기존 생성자 호출부 컴파일 오류 수정**

`new RealtimeRecordingEncodingOptions(...)`를 직접 호출하는 테스트와 코드가 있으면 새 인자를 추가한다. 기존 동작을 보존하는 기본값은 다음 조합으로 맞춘다.

```csharp
new RealtimeRecordingEncodingOptions(
    frameRate,
    videoBitrate,
    useHardwareEncoding,
    keyFrameInterval,
    RecordingQualityProfile.Standard,
    RealtimeRecordingEncoderKind.MediaFoundationH264,
    RealtimeRecordingRateControlMode.ConstantBitrate,
    videoBitrate,
    Quality: 75)
```

- [ ] **Step 6: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RealtimeRecordingProfilePolicyTests|RealtimeRecordingBitratePolicyTests"
```

Expected: Core 녹화 정책 테스트가 통과한다.

- [ ] **Step 7: 커밋**

```powershell
git add src\EzShot.Core\Recording tests\EzShot.Core.Tests\Recording
git commit -m "feat: add realtime recording profile policy"
```

### Task 3: FFmpeg 인코더 capability probe 확장

**Files:**
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegEncoderCapabilityProbe.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegEncoderCapabilityProbeTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests\EzShot.Infrastructure.Tests\Recording\FfmpegEncoderCapabilityProbeTests.cs`에 추가한다.

```csharp
[Fact]
public async Task DetectAsync_Returns_All_DryRun_Successful_H264_Encoders()
{
    var runner = new FakeProbeRunner(
        encodersExitCode: 0,
        encodersOutput: """
         V....D h264_mf H264 via MediaFoundation
         V....D h264_nvenc NVIDIA NVENC H.264 encoder
         V..... h264_qsv H.264 Intel Quick Sync Video
         V....D h264_amf AMD AMF H.264 Encoder
        """,
        hardwareExitCode: 0);
    runner.SetDryRunExitCode("h264_mf", 0);
    runner.SetDryRunExitCode("h264_nvenc", 0);
    runner.SetDryRunExitCode("h264_qsv", 1);
    runner.SetDryRunExitCode("h264_amf", 0);
    var probe = new FfmpegEncoderCapabilityProbe(runner);

    var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

    Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, result.SupportedEncoders);
    Assert.Contains(RealtimeRecordingEncoderKind.NvidiaH264, result.SupportedEncoders);
    Assert.DoesNotContain(RealtimeRecordingEncoderKind.IntelQuickSyncH264, result.SupportedEncoders);
    Assert.Contains(RealtimeRecordingEncoderKind.AmdH264, result.SupportedEncoders);
    Assert.True(result.SupportsH264MediaFoundation);
}
```

기존 `FakeProbeRunner`에 dry-run exit code dictionary를 추가한다.

```csharp
private readonly Dictionary<string, int> _dryRunExitCodes = new(StringComparer.OrdinalIgnoreCase);

public void SetDryRunExitCode(string encoderName, int exitCode)
{
    _dryRunExitCodes[encoderName] = exitCode;
}
```

`RunAsync()`의 dry-run branch는 인자에 포함된 인코더 이름을 보고 exit code를 반환한다.

```csharp
foreach (var pair in _dryRunExitCodes)
{
    if (arguments.Contains(pair.Key, StringComparison.OrdinalIgnoreCase))
    {
        return Task.FromResult(new FfmpegEncoderProbeResult(pair.Value, string.Empty));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegEncoderCapabilityProbeTests
```

Expected: `SupportedEncoders` 속성이 없어 실패한다.

- [ ] **Step 3: capability record 확장**

Modify `src\EzShot.Infrastructure\Recording\FfmpegEncoderCapabilityProbe.cs`.

```csharp
using EzShot.Core.Recording;
using System.ComponentModel;
using System.Diagnostics;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegEncoderCapabilities(
    bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding,
    IReadOnlySet<RealtimeRecordingEncoderKind> SupportedEncoders);
```

기존 반환부는 다음처럼 바꾼다.

```csharp
return new FfmpegEncoderCapabilities(
    SupportsH264MediaFoundation: supportedEncoders.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264),
    SupportsHardwareEncoding: supportedEncoders.Count > 0,
    SupportedEncoders: supportedEncoders);
```

- [ ] **Step 4: 후보 인코더와 dry-run 구현**

같은 파일에 후보 정의를 추가한다.

```csharp
private static readonly CandidateEncoder[] CandidateEncoders =
[
    new("h264_mf", RealtimeRecordingEncoderKind.MediaFoundationH264,
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_mf -hw_encoding 1 -f null -"),
    new("h264_nvenc", RealtimeRecordingEncoderKind.NvidiaH264,
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_nvenc -preset p4 -rc vbr -cq 23 -f null -"),
    new("h264_qsv", RealtimeRecordingEncoderKind.IntelQuickSyncH264,
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_qsv -preset medium -global_quality 23 -f null -"),
    new("h264_amf", RealtimeRecordingEncoderKind.AmdH264,
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_amf -usage high_quality -rc vbr_peak -f null -")
];

private sealed record CandidateEncoder(
    string FfmpegName,
    RealtimeRecordingEncoderKind Kind,
    string DryRunArguments);
```

`DetectAsync()`는 `-encoders` 출력에서 후보 이름이 있는 항목만 dry-run한다.

```csharp
var supportedEncoders = new HashSet<RealtimeRecordingEncoderKind>();
foreach (var candidate in CandidateEncoders)
{
    if (!encoders.Output.Contains(candidate.FfmpegName, StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }

    var dryRun = await _runner.RunAsync(
        ffmpegPath,
        candidate.DryRunArguments,
        cancellationToken).ConfigureAwait(false);
    if (dryRun.ExitCode == 0)
    {
        supportedEncoders.Add(candidate.Kind);
    }
}
```

- [ ] **Step 5: 기존 호환 테스트 수정**

`DetectAsync_Returns_Unsupported_When_H264_Mf_Is_Missing`는 `SupportedEncoders`가 비어 있음을 검증한다.

```csharp
Assert.Empty(result.SupportedEncoders);
```

- [ ] **Step 6: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegEncoderCapabilityProbeTests
```

Expected: 인코더 probe 테스트가 통과한다.

- [ ] **Step 7: 커밋**

```powershell
git add src\EzShot.Infrastructure\Recording\FfmpegEncoderCapabilityProbe.cs tests\EzShot.Infrastructure.Tests\Recording\FfmpegEncoderCapabilityProbeTests.cs
git commit -m "feat: probe realtime recording encoders"
```

### Task 4: 실시간 FFmpeg 인자 builder 분리

**Files:**
- Create: `src/EzShot.Core/Recording/RealtimeRecordingFfmpegArgsBuilder.cs`
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
- Test: `tests/EzShot.Core.Tests/Recording/RealtimeRecordingFfmpegArgsBuilderTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests\EzShot.Core.Tests\Recording\RealtimeRecordingFfmpegArgsBuilderTests.cs`.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingFfmpegArgsBuilderTests
{
    [Fact]
    public void Build_Uses_MediaFoundation_PcVbr()
    {
        var options = new RealtimeRecordingEncodingOptions(
            60,
            20_000_000,
            true,
            120,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            50_000_000,
            75);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-hw_encoding 1", args);
        Assert.Contains("-rate_control pc_vbr", args);
        Assert.Contains("-b:v 20000000", args);
        Assert.Contains("-maxrate 50000000", args);
        Assert.Contains("-f matroska", args);
    }

    [Fact]
    public void Build_Uses_Nvenc_Vbr_With_Cq_For_Game_Profile()
    {
        var options = new RealtimeRecordingEncodingOptions(
            60,
            36_000_000,
            false,
            120,
            RecordingQualityProfile.Game,
            RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            120_000_000,
            82);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_nvenc", args);
        Assert.Contains("-preset p5", args);
        Assert.Contains("-tune hq", args);
        Assert.Contains("-rc vbr", args);
        Assert.Contains("-cq 19", args);
        Assert.Contains("-spatial-aq 1", args);
        Assert.Contains("-temporal-aq 1", args);
    }

    [Fact]
    public void Build_Uses_Amf_HighQuality_For_Quality_Mode()
    {
        var options = new RealtimeRecordingEncodingOptions(
            30,
            50_000_000,
            false,
            60,
            RecordingQualityProfile.HighQuality,
            RealtimeRecordingEncoderKind.AmdH264,
            RealtimeRecordingRateControlMode.Quality,
            160_000_000,
            90);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: false,
            options);

        Assert.Contains("-draw_mouse 0", args);
        Assert.Contains("-c:v h264_amf", args);
        Assert.Contains("-usage high_quality", args);
        Assert.Contains("-rc qvbr", args);
        Assert.Contains("-qvbr_quality_level 18", args);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RealtimeRecordingFfmpegArgsBuilderTests
```

Expected: `RealtimeRecordingFfmpegArgsBuilder`가 없어 실패한다.

- [ ] **Step 3: builder 구현**

Create `src\EzShot.Core\Recording\RealtimeRecordingFfmpegArgsBuilder.cs`.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingFfmpegArgsBuilder
{
    private const string RealtimeH264VideoFilter = "pad=ceil(iw/2)*2:ceil(ih/2)*2,format=nv12";

    public static string Build(
        string outputPath,
        ScreenRect sourceRect,
        bool drawMouse,
        RealtimeRecordingEncodingOptions options)
    {
        Validate(outputPath, sourceRect, options);

        var parts = new List<string>
        {
            "-y",
            "-f gdigrab",
            $"-framerate {options.FrameRate}",
            $"-offset_x {sourceRect.X}",
            $"-offset_y {sourceRect.Y}",
            $"-video_size {sourceRect.Width}x{sourceRect.Height}",
            $"-draw_mouse {(drawMouse ? 1 : 0)}",
            "-i desktop",
            $"-vf {Quote(RealtimeH264VideoFilter)}"
        };

        parts.AddRange(BuildEncoderParts(options));
        parts.AddRange(new[]
        {
            $"-r {options.FrameRate}",
            $"-g {options.KeyFrameInterval}",
            "-an",
            "-f matroska",
            Quote(outputPath)
        });

        return string.Join(' ', parts);
    }

    private static IEnumerable<string> BuildEncoderParts(RealtimeRecordingEncodingOptions options)
    {
        return options.EncoderKind switch
        {
            RealtimeRecordingEncoderKind.NvidiaH264 => BuildNvencParts(options),
            RealtimeRecordingEncoderKind.IntelQuickSyncH264 => BuildQsvParts(options),
            RealtimeRecordingEncoderKind.AmdH264 => BuildAmfParts(options),
            _ => BuildMediaFoundationParts(options)
        };
    }

    private static IEnumerable<string> BuildMediaFoundationParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_mf";
        if (options.UseHardwareEncoding)
        {
            yield return "-hw_encoding 1";
        }

        yield return $"-rate_control {ToMediaFoundationRateControl(options.RateControlMode)}";
        if (options.RateControlMode == RealtimeRecordingRateControlMode.Quality)
        {
            yield return $"-quality {options.Quality}";
        }

        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static IEnumerable<string> BuildNvencParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_nvenc";
        yield return options.Profile == RecordingQualityProfile.HighQuality ? "-preset p6" : "-preset p5";
        yield return "-tune hq";
        yield return "-rc vbr";
        yield return $"-cq {ToQuantizer(options.Quality)}";
        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
        yield return "-spatial-aq 1";
        yield return "-temporal-aq 1";
    }

    private static IEnumerable<string> BuildQsvParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_qsv";
        yield return options.Profile == RecordingQualityProfile.HighQuality ? "-preset slow" : "-preset medium";
        yield return options.Profile == RecordingQualityProfile.Game ? "-scenario gamestreaming" : "-scenario archive";
        yield return $"-global_quality {ToQuantizer(options.Quality)}";
        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static IEnumerable<string> BuildAmfParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_amf";
        yield return options.Profile == RecordingQualityProfile.HighQuality ? "-usage high_quality" : "-usage lowlatency_high_quality";
        yield return options.RateControlMode == RealtimeRecordingRateControlMode.Quality ? "-rc qvbr" : "-rc vbr_peak";
        yield return options.RateControlMode == RealtimeRecordingRateControlMode.Quality
            ? $"-qvbr_quality_level {ToQuantizer(options.Quality)}"
            : $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static string ToMediaFoundationRateControl(RealtimeRecordingRateControlMode mode)
    {
        return mode switch
        {
            RealtimeRecordingRateControlMode.ConstantBitrate => "cbr",
            RealtimeRecordingRateControlMode.Quality => "quality",
            _ => "pc_vbr"
        };
    }

    private static int ToQuantizer(int quality)
    {
        return Math.Clamp(51 - (int)Math.Round(quality * 0.4d, MidpointRounding.AwayFromZero), 16, 30);
    }

    private static void Validate(string outputPath, ScreenRect sourceRect, RealtimeRecordingEncodingOptions options)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("파일 경로는 비어 있을 수 없습니다.", nameof(outputPath));
        }

        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        ArgumentNullException.ThrowIfNull(options);
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
```

- [ ] **Step 4: FfmpegCommandBuilder 연결**

Modify `src\EzShot.Core\Recording\FfmpegCommandBuilder.cs`.

```csharp
public static string BuildGdiGrabEncodedVideoArgs(
    string outputPath,
    ScreenRect sourceRect,
    bool drawMouse,
    RealtimeRecordingEncodingOptions options)
{
    return RealtimeRecordingFfmpegArgsBuilder.Build(
        outputPath,
        sourceRect,
        drawMouse,
        options);
}
```

기존 `private const string RealtimeH264VideoFilter`는 새 builder로 이동했으므로 제거한다.

- [ ] **Step 5: 기존 테스트 갱신**

기존 `BuildGdiGrabEncodedVideoArgs` 테스트에서 `-rate_control cbr` 고정을 기대하는 부분은 `-rate_control pc_vbr` 또는 프로필에 맞는 값을 기대하게 수정한다.

```csharp
Assert.Contains("-rate_control pc_vbr", args);
Assert.Contains("-maxrate 50000000", args);
```

- [ ] **Step 6: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RealtimeRecordingFfmpegArgsBuilderTests|FfmpegCommandBuilderTests"
```

Expected: FFmpeg 인자 테스트가 통과한다.

- [ ] **Step 7: 커밋**

```powershell
git add src\EzShot.Core\Recording tests\EzShot.Core.Tests\Recording
git commit -m "feat: build profile aware realtime recording args"
```

### Task 5: AppServices에 프로필 정책 연결

**Files:**
- Modify: `src/EzShot.App/Services/AppServices.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 구조 테스트 작성**

`tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs`에 추가한다.

```csharp
[Fact]
public void AppServices_Creates_Realtime_Options_From_Profile_Policy()
{
    var code = File.ReadAllText(FindAppFilePath("Services", "AppServices.cs"));

    Assert.Contains("CurrentSettings.RecordingQualityProfile", code);
    Assert.Contains("RealtimeRecordingProfilePolicy.CreateOptions", code);
    Assert.Contains("capabilities.SupportedEncoders", code);
    Assert.DoesNotContain("RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter AppServices_Creates_Realtime_Options_From_Profile_Policy
```

Expected: `AppServices`가 아직 기존 비트레이트 정책을 직접 호출하므로 실패한다.

- [ ] **Step 3: AppServices 수정**

Modify `src\EzShot.App\Services\AppServices.cs`.

```csharp
public static async Task<RealtimeRecordingEncodingOptions> CreateRealtimeEncodingOptionsAsync(
    ScreenRect sourceRect,
    int frameRate,
    CancellationToken cancellationToken)
{
    if (FfmpegPath is null)
    {
        throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없어 화면 녹화를 시작할 수 없습니다.");
    }

    var capabilities = await GetEncoderCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
    if (capabilities.SupportedEncoders.Count == 0)
    {
        throw new InvalidOperationException("현재 FFmpeg에서 사용 가능한 H.264 인코더를 찾을 수 없어 화면 녹화를 시작할 수 없습니다. 설치 폴더의 tools\\ffmpeg\\ffmpeg.exe를 확인해 주세요.");
    }

    return RealtimeRecordingProfilePolicy.CreateOptions(
        sourceRect,
        frameRate,
        CurrentSettings.RecordingQualityProfile,
        capabilities.SupportedEncoders);
}
```

`GetEncoderCapabilitiesAsync()`의 `FfmpegPath is null` branch를 새 record 생성자로 수정한다.

```csharp
return Task.FromResult(new FfmpegEncoderCapabilities(
    SupportsH264MediaFoundation: false,
    SupportsHardwareEncoding: false,
    SupportedEncoders: new HashSet<RealtimeRecordingEncoderKind>()));
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter AppServices_Creates_Realtime_Options_From_Profile_Policy
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegEncoderCapabilityProbeTests
```

Expected: AppServices 구조 테스트와 probe 테스트가 통과한다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.App\Services\AppServices.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: select realtime encoding options from profile"
```

### Task 6: 설정 화면에 녹화 인코딩 프로필 UI 추가

**Files:**
- Modify: `src/EzShot.App/Views/SettingsPage.xaml`
- Modify: `src/EzShot.App/Views/SettingsPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs`에 추가한다.

```csharp
[Fact]
public void SettingsPage_Contains_Recording_Encoding_Profile_Selector()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

    Assert.Contains("RecordingQualityProfileComboBox", xaml);
    Assert.Contains("녹화 인코딩 프로필", xaml);
    Assert.Contains("표준", xaml);
    Assert.Contains("게임", xaml);
    Assert.Contains("저용량", xaml);
    Assert.Contains("고화질", xaml);
    Assert.Contains("RecordingQualityProfileComboBox_SelectionChanged", xaml);
    Assert.Contains("SelectRecordingQualityProfile", code);
    Assert.Contains("RecordingQualityProfileComboBox_SelectionChanged", code);
    Assert.Contains("RecordingQualityProfile.Game", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter SettingsPage_Contains_Recording_Encoding_Profile_Selector
```

Expected: XAML과 code-behind에 프로필 UI가 없어 실패한다.

- [ ] **Step 3: XAML 추가**

Modify `src\EzShot.App\Views\SettingsPage.xaml`. `RecordingFrameRateComboBox` 아래에 추가한다.

```xml
<ComboBox
    x:Name="RecordingQualityProfileComboBox"
    MinWidth="220"
    Header="녹화 인코딩 프로필"
    SelectionChanged="RecordingQualityProfileComboBox_SelectionChanged">
    <ComboBoxItem Content="표준" Tag="Standard" />
    <ComboBoxItem Content="게임" Tag="Game" />
    <ComboBoxItem Content="저용량" Tag="StorageSaver" />
    <ComboBoxItem Content="고화질" Tag="HighQuality" />
</ComboBox>
```

- [ ] **Step 4: code-behind 저장 로직 추가**

Modify `src\EzShot.App\Views\SettingsPage.xaml.cs`.

상단 using 추가:

```csharp
using EzShot.Core.Recording;
```

`LoadSettingsToControls()`에 추가:

```csharp
SelectRecordingQualityProfile(_settings.RecordingQualityProfile);
```

이벤트 핸들러 추가:

```csharp
private async void RecordingQualityProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
    if (_isLoading)
    {
        return;
    }

    if (RecordingQualityProfileComboBox.SelectedItem is ComboBoxItem item
        && item.Tag is string tag
        && Enum.TryParse<RecordingQualityProfile>(tag, out var profile))
    {
        await SaveSettingsAsync(_settings with { RecordingQualityProfile = profile });
    }
}
```

`SaveSettingsAsync()`에 추가:

```csharp
SelectRecordingQualityProfile(_settings.RecordingQualityProfile);
```

helper 추가:

```csharp
private void SelectRecordingQualityProfile(RecordingQualityProfile profile)
{
    _isLoading = true;
    for (var index = 0; index < RecordingQualityProfileComboBox.Items.Count; index++)
    {
        if (RecordingQualityProfileComboBox.Items[index] is ComboBoxItem item
            && item.Tag is string tag
            && Enum.TryParse<RecordingQualityProfile>(tag, out var itemProfile)
            && itemProfile == profile)
        {
            RecordingQualityProfileComboBox.SelectedIndex = index;
            _isLoading = false;
            return;
        }
    }

    RecordingQualityProfileComboBox.SelectedIndex = 0;
    _isLoading = false;
}
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter SettingsPage_Contains_Recording_Encoding_Profile_Selector
```

Expected: 설정 UI 구조 테스트가 통과한다.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.App\Views\SettingsPage.xaml src\EzShot.App\Views\SettingsPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: add recording encoding profile selector"
```

### Task 7: FFmpeg 녹화 실패 진단 기록 추가

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegRecordingDiagnostics.cs`
- Create: `src/EzShot.Infrastructure/Recording/FfmpegRecordingDiagnosticsStore.cs`
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegScreenRecorder.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegRecordingDiagnosticsStoreTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests\EzShot.Infrastructure.Tests\Recording\FfmpegRecordingDiagnosticsStoreTests.cs`.

```csharp
using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegRecordingDiagnosticsStoreTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(
        Path.GetTempPath(),
        "EzShot.Tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task AddAsync_Keeps_Only_Last_Ten_Entries_And_Truncates_Stderr()
    {
        var path = Path.Combine(_testDirectory, "recording-diagnostics.json");
        var store = new FfmpegRecordingDiagnosticsStore(path);

        for (var index = 0; index < 12; index++)
        {
            await store.AddAsync(new FfmpegRecordingDiagnostics(
                DateTimeOffset.UtcNow.AddSeconds(index),
                RecordingQualityProfile.Game,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                60,
                36_000_000,
                120_000_000,
                1920,
                1080,
                ExitCode: -22,
                StderrTail: new string('x', 5000)));
        }

        var entries = await store.ReadAsync();

        Assert.Equal(10, entries.Count);
        Assert.All(entries, entry => Assert.True(entry.StderrTail.Length <= 2000));
        Assert.Equal(2, entries[0].CreatedAtUtc.Second);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegRecordingDiagnosticsStoreTests
```

Expected: 진단 타입과 store가 없어 실패한다.

- [ ] **Step 3: 진단 record와 store 구현**

Create `src\EzShot.Infrastructure\Recording\FfmpegRecordingDiagnostics.cs`.

```csharp
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegRecordingDiagnostics(
    DateTimeOffset CreatedAtUtc,
    RecordingQualityProfile Profile,
    RealtimeRecordingEncoderKind EncoderKind,
    RealtimeRecordingRateControlMode RateControlMode,
    int FrameRate,
    int VideoBitrateBitsPerSecond,
    int MaxVideoBitrateBitsPerSecond,
    int Width,
    int Height,
    int ExitCode,
    string StderrTail);
```

Create `src\EzShot.Infrastructure\Recording\FfmpegRecordingDiagnosticsStore.cs`.

```csharp
using System.Text.Json;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegRecordingDiagnosticsStore
{
    private const int MaximumEntries = 10;
    private const int MaximumStderrTailLength = 2000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _path;

    public FfmpegRecordingDiagnosticsStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("진단 기록 경로는 비어 있을 수 없습니다.", nameof(path));
        }

        _path = path;
    }

    public async Task<IReadOnlyList<FfmpegRecordingDiagnostics>> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await using var stream = File.OpenRead(_path);
        var entries = await JsonSerializer.DeserializeAsync<List<FfmpegRecordingDiagnostics>>(
            stream,
            JsonOptions,
            cancellationToken).ConfigureAwait(false);

        return entries ?? [];
    }

    public async Task AddAsync(
        FfmpegRecordingDiagnostics diagnostics,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var entries = (await ReadAsync(cancellationToken).ConfigureAwait(false)).ToList();
        entries.Add(diagnostics with
        {
            StderrTail = TruncateTail(diagnostics.StderrTail)
        });

        entries = entries
            .OrderBy(entry => entry.CreatedAtUtc)
            .TakeLast(MaximumEntries)
            .ToList();

        await using var stream = File.Create(_path);
        await JsonSerializer.SerializeAsync(stream, entries, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string TruncateTail(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= MaximumStderrTailLength)
        {
            return value ?? string.Empty;
        }

        return value[^MaximumStderrTailLength..];
    }
}
```

- [ ] **Step 4: FfmpegScreenRecorder 연결**

`FfmpegScreenRecorder` 생성자 overload를 추가한다.

```csharp
private readonly FfmpegRecordingDiagnosticsStore? _diagnosticsStore;

public FfmpegScreenRecorder(string ffmpegPath, FfmpegRecordingDiagnosticsStore? diagnosticsStore = null)
{
    if (string.IsNullOrWhiteSpace(ffmpegPath))
    {
        throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
    }

    _ffmpegPath = ffmpegPath;
    _diagnosticsStore = diagnosticsStore;
}
```

`StartEncodedVideoRecording()`에서 session에 `options`와 store를 넘긴다.

```csharp
return new FfmpegRecordingSession(
    process,
    encodedVideoPath,
    sourceRect,
    options.FrameRate,
    DateTimeOffset.UtcNow,
    options,
    _diagnosticsStore);
```

`FfmpegRecordingSession` 생성자와 필드를 확장한다.

```csharp
private readonly RealtimeRecordingEncodingOptions? _encodingOptions;
private readonly FfmpegRecordingDiagnosticsStore? _diagnosticsStore;
```

stop 실패 branch에 추가한다.

```csharp
if (_process.ExitCode != 0)
{
    await WriteFailureDiagnosticsAsync(_process.ExitCode, standardError).ConfigureAwait(false);
    throw new InvalidOperationException(BuildFailureMessage(_process.ExitCode, standardError));
}
```

helper를 추가한다.

```csharp
private async Task WriteFailureDiagnosticsAsync(int exitCode, string standardError)
{
    if (_diagnosticsStore is null || _encodingOptions is null)
    {
        return;
    }

    await _diagnosticsStore.AddAsync(new FfmpegRecordingDiagnostics(
        DateTimeOffset.UtcNow,
        _encodingOptions.Profile,
        _encodingOptions.EncoderKind,
        _encodingOptions.RateControlMode,
        _encodingOptions.FrameRate,
        _encodingOptions.VideoBitrateBitsPerSecond,
        _encodingOptions.MaxVideoBitrateBitsPerSecond,
        _sourceRect.Width,
        _sourceRect.Height,
        exitCode,
        standardError)).ConfigureAwait(false);
}
```

raw 녹화 생성 경로는 `encodingOptions: null`과 `diagnosticsStore: null`을 전달한다.

- [ ] **Step 5: AppServices에서 store 주입**

Modify `src\EzShot.App\Services\AppServices.cs`.

```csharp
private static readonly FfmpegRecordingDiagnosticsStore RecordingDiagnosticsStore = new(
    Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EzShot",
        "recording-diagnostics.json"));

public static FfmpegScreenRecorder? CreateScreenRecorder()
{
    return FfmpegPath is null ? null : new FfmpegScreenRecorder(FfmpegPath, RecordingDiagnosticsStore);
}
```

- [ ] **Step 6: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "FfmpegRecordingDiagnosticsStoreTests|FfmpegScreenRecorderTests"
```

Expected: 진단 store와 recorder 테스트가 통과한다.

- [ ] **Step 7: 커밋**

```powershell
git add src\EzShot.Infrastructure\Recording src\EzShot.App\Services\AppServices.cs tests\EzShot.Infrastructure.Tests\Recording
git commit -m "feat: store recording failure diagnostics"
```

### Task 8: 전체 검증, 패키징, 수동 점검

**Files:**
- Verify only.

- [ ] **Step 1: Core 테스트**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 Core 테스트가 통과한다.

- [ ] **Step 2: Infrastructure 테스트**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 Infrastructure 테스트가 통과한다.

- [ ] **Step 3: Release 빌드**

Run:

```powershell
dotnet build EzShot.sln -c Release
```

Expected: 오류 없이 Release 빌드가 통과한다.

- [ ] **Step 4: portable 폴더 재생성**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-PortableFolder.ps1
```

Expected:

```text
Portable folder created: C:\Users\gksru\Dev\MyDev\EzShot\artifacts\publish\EzShot-win-x64-portable
```

- [ ] **Step 5: installer 재생성**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-SelfContainedInstaller.ps1
```

Expected:

```text
Self-contained installer created: C:\Users\gksru\Dev\MyDev\EzShot\artifacts\installer\EzShotSetup.exe
```

- [ ] **Step 6: FFmpeg LGPL 검증**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Verify-FfmpegLgpl.ps1
```

Expected: GPL/nonfree 차단, `h264_mf`, `palettegen`, `paletteuse` 검증이 통과한다.

- [ ] **Step 7: 수동 녹화 점검**

다음 시나리오를 Windows 11에서 수행하고 결과를 보고서에 기록한다.

```text
1. 표준 프로필, 1920x1080, 30 FPS, 1분 녹화
   - 예상: 임시 MKV가 수백 MB 이하이고, 최종 MP4 저장이 성공한다.
2. 게임 프로필, 1920x1080 또는 2560x1440, 60 FPS, 색 변화가 큰 게임 화면 3분 녹화
   - 예상: 녹화 실패가 없고, 같은 장면에서 표준보다 블록 깨짐이 줄어든다.
3. 저용량 프로필, 1920x1080, 30 FPS, 5분 녹화
   - 예상: 게임 프로필보다 임시 MKV 크기가 명확히 작고, 움직임이 적은 화면 품질이 사용 가능하다.
4. 고화질 프로필, 1920x1080, 60 FPS, 1분 녹화
   - 예상: 파일 크기는 가장 크고, 고모션 장면에서 가장 깨짐이 적다.
5. 지원되지 않는 vendor encoder dry-run 실패를 재현한다.
   - 예상: 앱이 실패한 vendor encoder를 선택하지 않고 다른 인코더로 녹화를 시작한다.
6. FFmpeg 녹화 실패를 강제로 발생시킨다.
   - 예상: `%LOCALAPPDATA%\EzShot\recording-diagnostics.json`에 최근 실패 진단 1개가 추가되고, stderr tail이 2000자 이하로 저장된다.
```

- [ ] **Step 8: 최종 커밋**

```powershell
git status --short
git add src tests
git commit -m "feat: optimize recording quality profiles"
```

## 위험과 대응

- **배포 용량:** 이번 계획은 새 외부 바이너리를 추가하지 않는다. installer와 portable 크기는 코드 증가분만 늘어난다.
- **GPU별 실패:** vendor 인코더는 dry-run 성공 시에만 사용한다. 실패한 vendor 인코더는 자동 선택 목록에서 제외한다.
- **MediaFoundation 호환성:** `h264_mf`는 계속 기본 호환 경로로 유지한다. 기존 시스템에서 vendor encoder가 없어도 표준 프로필로 녹화가 가능해야 한다.
- **파일 용량 증가:** `Game`과 `HighQuality`는 파일이 커지는 프로필이다. UI label과 수동 점검 보고서에서 이 특성을 명확히 기록한다.
- **최종 저장 품질과 혼동:** 설정 화면의 label은 "녹화 인코딩 프로필"로 고정한다. 저장창의 MP4/GIF 품질 컨트롤은 변경하지 않는다.
- **진단 기록 개인정보:** 진단 기록은 프레임 데이터, 영상 파일명, 사용자 경로를 저장하지 않는다. 인코더, 프로필, 해상도, FPS, 비트레이트, exit code, stderr tail만 저장한다.
- **네이티브 캡처 전환:** WGC/Desktop Duplication은 capture backend가 바뀌는 별도 서브시스템이다. 이번 계획 완료 후 수동 점검 결과를 바탕으로 `docs/superpowers/plans/YYYY-MM-DD-native-capture-backend.md` 형식의 독립 계획서를 작성한다.

## Self-Review

- Spec coverage: 품질, 컴퓨팅 자원, 용량 자원, 인코더 자동 선택, FFmpeg 실패 진단, 배포 영향, 테스트와 패키징까지 각 Task에 배정했다.
- Placeholder scan: 계획서에 미완성 표식, 빈 구현 지시, 반복 생략 지시를 넣지 않았다.
- Type consistency: `RecordingQualityProfile`, `RealtimeRecordingRateControlMode`, `RealtimeRecordingEncoderKind`, `RealtimeRecordingEncodingOptions`, `RealtimeRecordingProfilePolicy`, `FfmpegEncoderCapabilities`, `FfmpegRecordingDiagnostics` 명칭을 모든 Task에서 동일하게 사용했다.
- Existing-doc compatibility: 기존 문서의 "최종 저장 품질은 저장창에서 선택" 결정을 유지하고, 새 프로필은 실시간 임시 MKV 인코딩에만 적용하도록 제한했다.
