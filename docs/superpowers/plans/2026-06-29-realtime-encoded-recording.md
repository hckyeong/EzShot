# OBS Style Realtime Encoded Recording Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:subagent-driven-development` (recommended) or `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 현재 `.raw` 임시 녹화 구조를 OBS처럼 녹화 중 즉시 H.264로 압축하는 구조로 바꿔 1-2시간 녹화가 가능한 임시 파일 크기와 안정성을 확보한다.

**Architecture:** FFmpeg `gdigrab` 입력은 유지하되 출력은 BGRA rawvideo가 아니라 H.264가 들어간 임시 MKV 컨테이너로 바로 기록한다. 저장 단계는 임시 MKV를 입력으로 받아 MP4/GIF/미리보기 MP4를 생성하며, 시스템 오디오는 현재 WASAPI WAV 경로를 1차로 유지해 위험을 낮춘다. 인코더는 `h264_mf`를 기본으로 쓰고, 하드웨어 인코딩은 지원 여부를 감지한 뒤 성공할 때만 사용한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, FFmpeg `gdigrab`, FFmpeg `h264_mf`, Matroska/MKV temp container, WASAPI loopback WAV, xUnit, Inno Setup.

---

## 근거와 결정

- 현재 원인: `FfmpegCommandBuilder.BuildGdiGrabRawVideoArgs()`가 `-pix_fmt bgra -f rawvideo`로 `.raw` 파일을 계속 쓰기 때문에 4K/고 FPS 녹화에서 분당 수십 GB가 발생한다.
- OBS식 핵심: 캡처 프레임을 녹화 중 바로 인코더에 넣고, 컨테이너 파일로 지속 기록한다. OBS 공식 문서도 녹화 포맷으로 MKV를 권장하고, 필요 시 remux하는 흐름을 안내한다.
- 임시 컨테이너: `.capture.mkv`를 사용한다. MP4는 정상 종료 전 헤더/인덱스 손상 위험이 더 크고, MKV는 비정상 종료에 더 강하다.
- 최종 저장: 사용자가 MP4를 선택하면 `.capture.mkv`에서 최종 `.mp4`를 생성한다. GIF는 `.capture.mkv`에서 팔레트 필터를 거쳐 생성한다.
- 배포 정책: 현재 `Verify-FfmpegLgpl.ps1`가 GPL/nonfree 빌드를 차단하고 `h264_mf`를 요구하므로 `libx264`를 도입하지 않는다.
- GPU 가속: 좋지만 기본 전제 조건은 아니다. 기본값은 `Auto`로 두고 `h264_mf -hw_encoding 1` dry-run이 성공할 때만 GPU 경로를 사용한다. 실패하면 `h264_mf` 소프트웨어 경로로 자동 fallback한다.

## 예상 용량

현재 raw 구조:

```text
임시 영상 크기 = width * height * fps * 4 bytes * seconds
1920x1080 60fps ≒ 28 GB/min
2560x1440 60fps ≒ 50 GB/min
3840x2160 60fps ≒ 110 GB/min
```

변경 후 H.264 임시 MKV:

```text
10 Mbps ≒ 75 MB/min ≒ 4.5 GB/hour
20 Mbps ≒ 150 MB/min ≒ 9 GB/hour
50 Mbps ≒ 375 MB/min ≒ 22.5 GB/hour
```

시스템 오디오 WAV는 48kHz 32-bit float stereo 기준 약 22 MB/min 이하라서 영상 raw에 비하면 작다. 1차 변경에서는 WAV를 유지해도 장시간 녹화 문제의 대부분이 해결된다.

## 파일 구조

- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
  - raw 녹화 인자 대신 실시간 H.264 MKV 녹화 인자를 추가한다.
  - 최종 MP4/GIF/미리보기 인자를 raw input이 아닌 encoded input 기준으로 추가한다.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingEncodingOptions.cs`
  - 임시 녹화 비트레이트, FPS, 하드웨어 인코딩 사용 여부, keyframe 간격을 담는다.
- Create: `src/EzShot.Core/Recording/RealtimeRecordingBitratePolicy.cs`
  - 녹화 영역과 FPS 기준으로 임시 MKV 비트레이트를 계산한다.
- Modify: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`
  - `.raw` 대신 `.capture.mkv` 임시 경로를 생성한다.
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegScreenRecorder.cs`
  - `StartRawVideoRecording`을 `StartEncodedVideoRecording` 흐름으로 대체한다.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegEncoderCapabilityProbe.cs`
  - 번들 FFmpeg에서 `h264_mf`와 `-hw_encoding 1` 사용 가능 여부를 검사한다.
- Modify: `src/EzShot.Infrastructure/Recording/RecordingPreviewService.cs`
  - encoded input MKV에서 미리보기 MP4를 생성한다.
- Modify: `src/EzShot.App/Services/AppServices.cs`
  - capability probe와 encoding options factory를 제공한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 녹화 시작/중지/저장/정리 흐름에서 raw path를 encoded path로 교체한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 최종 저장 인자 생성 시 encoded input을 사용한다.
- Modify: recording 관련 테스트 파일들
  - raw 인자를 기대하는 테스트를 encoded input 기준으로 교체한다.

---

### Task 1: 실시간 인코딩 옵션과 비트레이트 정책 추가

**Files:**
- Create: `src/EzShot.Core/Recording/RealtimeRecordingEncodingOptions.cs`
- Create: `src/EzShot.Core/Recording/RealtimeRecordingBitratePolicy.cs`
- Test: `tests/EzShot.Core.Tests/Recording/RealtimeRecordingBitratePolicyTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`RealtimeRecordingBitratePolicyTests`를 추가한다.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingBitratePolicyTests
{
    [Fact]
    public void RecommendVideoBitrateBitsPerSecond_Returns_LongRecording_Friendly_Bitrate()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var bitrate = RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, 60);

        Assert.InRange(bitrate, 8_000_000, 30_000_000);
    }

    [Fact]
    public void RecommendVideoBitrateBitsPerSecond_Clamps_4K60_To_Maximum()
    {
        var rect = new ScreenRect(0, 0, 3840, 2160);

        var bitrate = RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, 60);

        Assert.Equal(50_000_000, bitrate);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RealtimeRecordingBitratePolicyTests
```

Expected: `RealtimeRecordingBitratePolicy` 타입이 없어 실패한다.

- [ ] **Step 3: 구현**

`RealtimeRecordingEncodingOptions`:

```csharp
namespace EzShot.Core.Recording;

public sealed record RealtimeRecordingEncodingOptions(
    int FrameRate,
    int VideoBitrateBitsPerSecond,
    bool UseHardwareEncoding,
    int KeyFrameInterval);
```

`RealtimeRecordingBitratePolicy`:

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingBitratePolicy
{
    private const int MinimumBitrate = 4_000_000;
    private const int MaximumBitrate = 50_000_000;

    public static int RecommendVideoBitrateBitsPerSecond(ScreenRect sourceRect, int frameRate)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "FPS는 0보다 커야 합니다.");
        }

        var pixelsPerSecond = (double)sourceRect.Width * sourceRect.Height * frameRate;
        var recommended = (int)Math.Round(pixelsPerSecond * 0.14d, MidpointRounding.AwayFromZero);
        return Math.Clamp(recommended, MinimumBitrate, MaximumBitrate);
    }
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RealtimeRecordingBitratePolicyTests
```

Expected: 테스트 통과.

---

### Task 2: FFmpeg 실시간 MKV 녹화 인자 추가

**Files:**
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`FfmpegCommandBuilderTests`에 추가한다.

```csharp
[Fact]
public void BuildGdiGrabEncodedVideoArgs_Writes_H264_Mkv_Instead_Of_RawVideo()
{
    var rect = new ScreenRect(-100, 20, 1280, 720);
    var options = new RealtimeRecordingEncodingOptions(
        FrameRate: 30,
        VideoBitrateBitsPerSecond: 12_000_000,
        UseHardwareEncoding: true,
        KeyFrameInterval: 60);

    var args = FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
        "temp.capture.mkv",
        rect,
        drawMouse: true,
        options);

    Assert.Contains("-f gdigrab", args);
    Assert.Contains("-framerate 30", args);
    Assert.Contains("-offset_x -100", args);
    Assert.Contains("-video_size 1280x720", args);
    Assert.Contains("-draw_mouse 1", args);
    Assert.Contains("-i desktop", args);
    Assert.Contains("-vf \"format=nv12\"", args);
    Assert.Contains("-c:v h264_mf", args);
    Assert.Contains("-hw_encoding 1", args);
    Assert.Contains("-rate_control cbr", args);
    Assert.Contains("-b:v 12000000", args);
    Assert.Contains("-g 60", args);
    Assert.Contains("-f matroska", args);
    Assert.Contains("\"temp.capture.mkv\"", args);
    Assert.DoesNotContain("-f rawvideo", args);
    Assert.DoesNotContain(".raw", args);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter BuildGdiGrabEncodedVideoArgs
```

Expected: `BuildGdiGrabEncodedVideoArgs`가 없어 실패한다.

- [ ] **Step 3: 구현**

`FfmpegCommandBuilder`에 추가한다.

```csharp
public static string BuildGdiGrabEncodedVideoArgs(
    string outputPath,
    ScreenRect sourceRect,
    bool drawMouse,
    RealtimeRecordingEncodingOptions options)
{
    ValidatePath(outputPath, nameof(outputPath));
    ValidateSourceRect(sourceRect, nameof(sourceRect));
    ValidateFrameRate(options.FrameRate, nameof(options.FrameRate));

    var hardwareFlag = options.UseHardwareEncoding ? "-hw_encoding 1" : string.Empty;

    return string.Join(' ', new[]
    {
        "-y",
        "-f gdigrab",
        $"-framerate {options.FrameRate}",
        $"-offset_x {sourceRect.X}",
        $"-offset_y {sourceRect.Y}",
        $"-video_size {sourceRect.Width}x{sourceRect.Height}",
        $"-draw_mouse {(drawMouse ? 1 : 0)}",
        "-i desktop",
        "-vf \"format=nv12\"",
        "-c:v h264_mf",
        hardwareFlag,
        "-rate_control cbr",
        $"-b:v {options.VideoBitrateBitsPerSecond}",
        $"-r {options.FrameRate}",
        $"-g {options.KeyFrameInterval}",
        "-an",
        "-f matroska",
        Quote(outputPath)
    }.Where(part => !string.IsNullOrWhiteSpace(part)));
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: `FfmpegCommandBuilderTests` 통과. 기존 raw 테스트는 이 단계에서 제거하지 않고 Task 4에서 녹화 흐름 교체와 함께 제거한다.

---

### Task 3: encoded input 기반 MP4/GIF/Preview 인자 추가

**Files:**
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

새 테스트는 raw demux 옵션이 없어야 함을 검증한다.

```csharp
[Fact]
public void BuildMp4FromEncodedInputArgs_Does_Not_Use_RawVideo_Input_Options()
{
    var rect = new ScreenRect(0, 0, 1920, 1080);
    var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 160_000, false);
    var trimRange = RecordingTrimRange.Create(
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(10));

    var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
        "temp.capture.mkv",
        "out.mp4",
        rect,
        quality,
        trimRange);

    Assert.Contains("-i \"temp.capture.mkv\"", args);
    Assert.Contains("trim=start=2:duration=6", args);
    Assert.Contains("scale=1280:720", args);
    Assert.Contains("-c:v h264_mf", args);
    Assert.Contains("-b:v 8000000", args);
    Assert.Contains("\"out.mp4\"", args);
    Assert.DoesNotContain("-f rawvideo", args);
    Assert.DoesNotContain("-pix_fmt bgra", args);
    Assert.DoesNotContain("-s 1920x1080", args);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter BuildMp4FromEncodedInputArgs
```

Expected: 새 builder가 없어 실패한다.

- [ ] **Step 3: 구현**

다음 builder를 추가한다.

```csharp
public static string BuildMp4FromEncodedInputArgs(
    string inputPath,
    string outputPath,
    ScreenRect sourceRect,
    Mp4Quality quality,
    RecordingTrimRange trimRange,
    string? systemAudioPath = null,
    TimeSpan systemAudioStartOffset = default)
```

구현 규칙:

- 입력은 `-i "{inputPath}"`만 사용한다.
- raw 전용 옵션인 `-f rawvideo`, `-pix_fmt bgra`, `-s`, 입력 전 `-r`는 사용하지 않는다.
- 영상 필터는 기존 `trim,setpts,scale,pad` 규칙을 재사용한다.
- 오디오 포함 시 기존 `BuildMp4AudioFilter()`와 `-map "[v]"`, `-map "[a]"`, `-c:a aac`, `-shortest` 규칙을 유지한다.
- 영상 인코더는 `-c:v h264_mf`, `-b:v`, `-r`, `-pix_fmt yuv420p`를 유지한다.

GIF와 preview도 같은 방향으로 추가한다.

```csharp
public static string BuildGifFromEncodedInputArgs(...)
public static string BuildPreviewMp4FromEncodedInputArgs(...)
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: 모든 command builder 테스트 통과.

---

### Task 4: 임시 파일 store를 encoded container 기준으로 변경

**Files:**
- Modify: `src/EzShot.Infrastructure/Recording/TempRecordingStore.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/TempRecordingStoreTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`CreateEncodedVideoPath_Creates_Mkv_Capture_Path`를 추가한다.

```csharp
[Fact]
public void CreateEncodedVideoPath_Creates_Mkv_Capture_Path()
{
    var directory = Path.Combine(_testDirectory, "recordings");
    var store = new TempRecordingStore(directory);

    var path = store.CreateEncodedVideoPath();

    Assert.True(Directory.Exists(directory));
    Assert.EndsWith(".capture.mkv", path, StringComparison.OrdinalIgnoreCase);
    Assert.StartsWith(Path.GetFullPath(directory), path, StringComparison.OrdinalIgnoreCase);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter CreateEncodedVideoPath
```

Expected: 메서드가 없어 실패한다.

- [ ] **Step 3: 구현**

```csharp
public string CreateEncodedVideoPath()
{
    var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.capture.mkv");
    DeleteIfExists(path);

    return path;
}
```

- [ ] **Step 4: raw path 제거 판단**

Task 7까지 모든 호출이 encoded path로 이동하면 `CreateRawVideoPath()`와 raw path 테스트를 제거한다. 단, 다른 브랜치 병합 위험이 크면 한 릴리스 동안 unused 상태로 남기고 다음 정리 커밋에서 제거한다.

---

### Task 5: FFmpeg 하드웨어 인코딩 capability probe 추가

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegEncoderCapabilityProbe.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegEncoderCapabilityProbeTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

프로세스 실행을 직접 테스트하기 어렵기 때문에 probe runner 인터페이스를 주입한다.

```csharp
[Fact]
public async Task DetectAsync_Returns_Hardware_When_HwEncoding_DryRun_Succeeds()
{
    var runner = new FakeProbeRunner(exitCode: 0, output: "ok");
    var probe = new FfmpegEncoderCapabilityProbe(runner);

    var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

    Assert.True(result.SupportsH264MediaFoundation);
    Assert.True(result.SupportsHardwareEncoding);
    Assert.Contains("-hw_encoding 1", runner.LastArguments);
}
```

- [ ] **Step 2: 구현**

새 타입을 추가한다.

```csharp
public sealed record FfmpegEncoderCapabilities(
    bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding);

public sealed class FfmpegEncoderCapabilityProbe
{
    public Task<FfmpegEncoderCapabilities> DetectAsync(string ffmpegPath, CancellationToken cancellationToken);
}
```

probe 규칙:

- `ffmpeg -hide_banner -encoders`에 `h264_mf`가 없으면 녹화 시작을 실패시킨다.
- `h264_mf`가 있으면 다음 dry-run을 실행한다.

```powershell
ffmpeg -hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_mf -hw_encoding 1 -f null -
```

- exit code 0이면 hardware enabled.
- 실패하면 hardware disabled로 두고 `h264_mf` software path를 사용한다.
- probe 결과는 앱 실행 중 캐시한다.

---

### Task 6: FfmpegScreenRecorder를 encoded recording session으로 교체

**Files:**
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegScreenRecorder.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegScreenRecorderTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

기존 `StartRawVideoRecording` 입력 검증 테스트를 encoded API 기준으로 교체한다.

```csharp
[Theory]
[InlineData(null)]
[InlineData("")]
[InlineData("   ")]
public void StartEncodedVideoRecording_Throws_When_Output_Path_Is_Blank(string? outputPath)
{
    var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
    var rect = new ScreenRect(0, 0, 1280, 720);
    var options = new RealtimeRecordingEncodingOptions(30, 8_000_000, false, 60);

    Assert.Throws<ArgumentException>(
        () => recorder.StartEncodedVideoRecording(outputPath!, rect, options));
}
```

- [ ] **Step 2: 구현**

새 API:

```csharp
public FfmpegRecordingSession StartEncodedVideoRecording(
    string encodedVideoPath,
    ScreenRect sourceRect,
    RealtimeRecordingEncodingOptions options,
    bool drawMouse = true)
```

`FfmpegRecordingSession`와 `FfmpegRecordedSegment`의 path 의미를 변경한다.

```csharp
public string VideoPath => _videoPath;

public sealed record FfmpegRecordedSegment(
    string VideoPath,
    ScreenRect SourceRect,
    int FrameRate,
    TimeSpan Duration);
```

정지 방식은 기존처럼 stdin에 `q`를 보내고, 종료 코드가 0이 아니면 stderr를 포함해 실패한다.

- [ ] **Step 3: raw 명칭 제거**

`RawVideoPath` 프로퍼티와 `_rawVideoPath` 필드는 앱 전체 교체 후 제거한다. 테스트는 `VideoPath`를 기준으로 갱신한다.

---

### Task 7: RecordingPage 저장 흐름을 encoded input으로 전환

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 구조 테스트 작성**

```csharp
[Fact]
public void RecordingPage_Uses_Encoded_Temp_Video_Instead_Of_RawVideo()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

    Assert.Contains("CreateEncodedVideoPath()", code);
    Assert.Contains("StartEncodedVideoRecording", code);
    Assert.Contains("BuildMp4FromEncodedInputArgs", code);
    Assert.Contains("BuildGifFromEncodedInputArgs", code);
    Assert.DoesNotContain("CreateRawVideoPath()", code);
    Assert.DoesNotContain("StartRawVideoRecording", code);
}
```

- [ ] **Step 2: 녹화 시작 교체**

`StartRecordingAsync()`에서:

```csharp
var encodedVideoPath = AppServices.RecordingStore.CreateEncodedVideoPath();
var encodingOptions = AppServices.CreateRealtimeEncodingOptions(
    rect,
    AppServices.CurrentSettings.RecordingFrameRate);

_recordingSession = recorder.StartEncodedVideoRecording(
    encodedVideoPath,
    rect,
    encodingOptions,
    drawMouse: true);
```

- [ ] **Step 3: 저장 준비 교체**

`PrepareRecordingSaveAsync()` 인자 이름을 `rawVideoPath`에서 `videoPath`로 바꾸고, preview 생성도 encoded input으로 바꾼다.

```csharp
cancellationToken => CreateRecordingPreviewAsync(
    videoPath,
    sourceRect,
    sourceFrameRate,
    cancellationToken)
```

- [ ] **Step 4: 최종 FFmpeg 인자 교체**

```csharp
return FfmpegCommandBuilder.BuildGifFromEncodedInputArgs(
    videoPath,
    outputPath,
    sourceRect,
    selection.GifQuality,
    selection.TrimRange);
```

MP4는 시스템 오디오 포함 여부에 따라:

```csharp
return FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
    videoPath,
    outputPath,
    sourceRect,
    selection.Mp4Quality,
    selection.TrimRange,
    systemAudioPath,
    systemAudioStartOffset);
```

- [ ] **Step 5: 정리 함수 교체**

`TryDeleteRawVideo`를 `TryDeleteTempVideo`로 바꾸고 모든 성공/취소/실패 경로에서 `.capture.mkv`, `.system.wav`, `.preview.mp4`를 삭제한다.

---

### Task 8: 미리보기 서비스를 encoded input으로 변경

**Files:**
- Modify: `src/EzShot.Infrastructure/Recording/RecordingPreviewService.cs`
- Modify: `tests/EzShot.Infrastructure.Tests/Recording/RecordingPreviewServiceTests.cs`

- [ ] **Step 1: 테스트 갱신**

테스트 입력을 `capture.raw`에서 `capture.capture.mkv`로 바꾸고, runner arguments에 raw demux 옵션이 없어야 함을 검증한다.

```csharp
Assert.DoesNotContain("-f rawvideo", runner.Arguments);
Assert.DoesNotContain("-pix_fmt bgra", runner.Arguments);
Assert.Contains("\"capture.capture.mkv\"", runner.Arguments);
```

- [ ] **Step 2: 구현**

`CreatePreviewAsync()`의 첫 번째 인자를 `videoPath`로 바꾸고 `BuildPreviewMp4FromEncodedInputArgs()`를 호출한다.

---

### Task 9: 저장 최적화 fast path 추가

**Files:**
- Modify: `src\EzShot.Core\Recording\FfmpegCommandBuilder.cs`
- Modify: `src\EzShot.App\Views\RecordingPage.xaml.cs`
- Modify: `tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: stream copy 테스트 작성**

전체 구간, 원본 해상도, 원본 FPS, 시스템 오디오 없음 조건이면 재인코딩 대신 MP4 remux를 허용한다.

```csharp
[Fact]
public void BuildMp4RemuxFromEncodedInputArgs_Uses_Stream_Copy()
{
    var args = FfmpegCommandBuilder.BuildMp4RemuxFromEncodedInputArgs(
        "temp.capture.mkv",
        "out.mp4");

    Assert.Contains("-i \"temp.capture.mkv\"", args);
    Assert.Contains("-c:v copy", args);
    Assert.Contains("-an", args);
    Assert.Contains("\"out.mp4\"", args);
}
```

- [ ] **Step 2: 구현**

```csharp
public static string BuildMp4RemuxFromEncodedInputArgs(string inputPath, string outputPath)
```

사용 조건은 `RecordingPage`에서 명시적으로 판단한다.

- trim이 전체 구간이다.
- 출력 해상도와 FPS가 원본과 같다.
- 시스템 오디오를 포함하지 않는다.

조건이 하나라도 다르면 Task 3의 transcode path를 사용한다.

---

### Task 10: 테스트와 빌드 검증

**Files:**
- Verify only.

- [ ] **Step 1: Core 테스트**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: all pass.

- [ ] **Step 2: Infrastructure 테스트**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: all pass.

- [ ] **Step 3: Release 빌드**

Run:

```powershell
dotnet build EzShot.sln -c Release
```

Expected: build succeeds.

- [ ] **Step 4: portable/installer 패키징**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-PortableFolder.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-SelfContainedInstaller.ps1
```

Expected: portable folder and `artifacts\installer\EzShotSetup.exe` are regenerated.

- [ ] **Step 5: 수동 smoke test**

1. 1920x1080 30fps로 2분 녹화 후 `%TEMP%\EzShot\Recordings`에서 `.capture.mkv` 크기가 raw 계산보다 현저히 작은지 확인한다.
2. 시스템 오디오 ON 상태로 MP4 저장 후 영상과 소리가 같이 재생되는지 확인한다.
3. GIF 저장이 성공하고 오디오가 포함되지 않는지 확인한다.
4. 저장 취소, 저장 실패, 앱 정상 종료 후 임시 `.capture.mkv`, `.preview.mp4`, `.system.wav`가 삭제되는지 확인한다.
5. FFmpeg hardware probe 실패를 강제로 흉내 낸 테스트 빌드에서 software fallback으로 녹화가 시작되는지 확인한다.

---

## 위험과 대응

- **GPU 인코딩 실패:** 하드웨어 인코딩은 GPU/드라이버/원격 데스크톱 환경에 따라 실패할 수 있다. probe 후 성공할 때만 `-hw_encoding 1`을 넣고, 실패하면 같은 `h264_mf`의 software path를 사용한다.
- **이중 인코딩 품질 저하:** 임시 MKV도 H.264이고 최종 MP4도 H.264라서 trim/scale/bitrate 변경 시 재인코딩이 발생한다. 임시 비트레이트를 최종 추천값보다 약간 높게 잡고, 전체 구간/원본 품질 저장은 stream copy fast path를 사용한다.
- **MediaPlayerElement MKV 재생:** WinUI의 기본 재생기는 MKV 지원이 환경별로 다를 수 있다. 미리보기는 계속 `.preview.mp4`를 생성해 재생 안정성을 유지한다.
- **오디오 WAV 임시 용량:** 1차 구조에서는 WASAPI WAV를 유지한다. 장시간 녹화에서 수백 MB 수준이 될 수 있으나 raw video에 비하면 작다. 2차 개선에서 WASAPI PCM을 named pipe로 FFmpeg에 넣어 영상과 오디오를 한 MKV에 live mux하는 구조를 검토한다.
- **라이선스:** `libx264`를 사용하지 않는다. 현재 LGPL 검증 정책과 번들 FFmpeg의 `h264_mf` 요구 조건을 유지한다.

## GPU 가속 결론

GPU 가속은 사용하는 쪽이 좋다. 다만 EzShot의 1차 목표는 “디스크 폭발 방지와 장시간 녹화 안정화”이므로 GPU 가속을 필수 조건으로 삼으면 안 된다. 권장 정책은 다음과 같다.

1. 기본 설정은 `인코더: Auto`.
2. 앱 시작 후 또는 첫 녹화 직전 `h264_mf -hw_encoding 1` dry-run을 실행한다.
3. 성공하면 실시간 녹화 인자에 `-hw_encoding 1`을 넣는다.
4. 실패하면 같은 `h264_mf`에서 `-hw_encoding 1`만 빼고 소프트웨어 인코딩으로 녹화한다.
5. 사용자가 원하면 설정에 `Auto / GPU 우선 / 소프트웨어 고정`을 추가하되, 첫 구현에서는 `Auto`만으로 충분하다.

## 참고 자료

- OBS Standard Recording Output Guide: https://obsproject.com/kb/standard-recording-output-guide
- OBS Advanced Recording Settings Guide: https://obsproject.com/kb/advanced-recording-settings-guide
- FFmpeg Codecs Documentation, MediaFoundation encoder: https://ffmpeg.org/ffmpeg-codecs.html#MediaFoundation
- FFmpeg Formats Documentation, MOV/MP4 muxer: https://ffmpeg.org/ffmpeg-formats.html#mov_002c-mp4_002c-ismv

## Self-Review

- Spec coverage: raw 임시 파일 제거, 실시간 H.264 임시 MKV, MP4/GIF/preview 변환, 시스템 오디오 유지, GPU 감지/fallback, cleanup, 테스트/빌드/패키징 검증을 포함했다.
- 미완성 표식 검사: 미완성 표식이나 우회성 구현 지시가 없다.
- Type consistency: `RealtimeRecordingEncodingOptions`, `RealtimeRecordingBitratePolicy`, `CreateEncodedVideoPath`, `StartEncodedVideoRecording`, `Build*FromEncodedInputArgs` 명칭을 계획 전체에서 일관되게 사용했다.
