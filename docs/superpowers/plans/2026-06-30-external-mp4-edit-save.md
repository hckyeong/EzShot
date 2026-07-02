# External MP4 Edit Save Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 이미 저장된 EzShot MP4와 사용자가 가진 일반 MP4 파일을 열어 기존 녹화 저장창의 미리보기, 트림, 품질 선택, MP4/GIF 저장 기능을 사용할 수 있게 만든다.

**Architecture:** 녹화 완료 흐름과 외부 파일 편집 흐름을 `VideoEditSource` 입력 모델로 합친다. 저장창은 녹화 세션 여부를 모르고 입력 영상의 경로, 길이, 해상도, FPS, 오디오 여부만 받아 편집 UI를 제공한다. 외부 MP4는 원본을 절대 수정하지 않고, FFmpeg 메타데이터 probe와 기존 변환 파이프라인을 통해 새 파일로 저장한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Windows App SDK file pickers, FFmpeg bundled `ffmpeg.exe`, `h264_mf`, AAC, xUnit, Inno Setup.

---

## Scope

1차 구현 범위:

- 녹화 페이지에 `영상 파일 편집` 버튼을 추가한다.
- `.mp4` 파일만 선택할 수 있게 한다.
- 선택한 MP4의 길이, 해상도, FPS, 오디오 포함 여부를 FFmpeg 출력에서 읽는다.
- 기존 `RecordingSaveDialog`의 미리보기, 트림, 해상도 배율, FPS, 비트레이트, GIF 저장 UI를 재사용한다.
- MP4 저장 시 원본에 오디오가 있으면 오디오를 트림 구간에 맞춰 유지한다.
- GIF 저장 시 오디오는 포함하지 않는다.
- 저장 경로 기본 파일명은 `원본파일명_edited`로 제안한다.
- 원본 파일과 같은 경로로 저장하지 못하게 막는다.
- 원본 MP4는 어떤 실패 경로에서도 삭제하거나 덮어쓰지 않는다.

명시적 제외 범위:

- `.mov`, `.mkv`, `.avi`, `.webm` 등 MP4 외부 컨테이너 지원
- 프레임 정확도 보장을 위한 stream copy 트림
- 원본 파일 덮어쓰기
- 다중 오디오 트랙 선택 UI
- 자막 트랙 보존
- 회전 메타데이터 보정 UI
- `ffprobe.exe` 추가 번들

## Existing Constraints

- 현재 번들에는 `third_party/ffmpeg/bin/ffmpeg.exe`만 있고 `ffprobe.exe`는 없다.
- `RecordingSaveDialog`는 현재 `duration`, `sourceRect`, `sourceFrameRate`, `includeSystemAudio`, `createPreviewAsync`를 직접 받는다.
- 현재 저장 경로는 녹화 임시 `.capture.mkv`를 입력으로 처리한다.
- 기존 `BuildMp4FromEncodedInputArgs`는 외부 MP4의 입력 오디오를 유지하지 않는다. 시스템 오디오 WAV를 두 번째 입력으로 받는 경로만 있다.
- 기존 미리보기는 입력 영상을 720p 이하 MP4로 만들어 `MediaPlayerElement`에 연결한다.

## File Structure

- Create: `src/EzShot.Core/Recording/VideoEditSource.cs`
  - 저장창이 사용하는 공통 입력 모델이다.
  - 녹화 임시 영상과 외부 MP4를 같은 방식으로 표현한다.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadata.cs`
  - FFmpeg 출력에서 읽은 영상 메타데이터 값이다.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataParser.cs`
  - FFmpeg stderr 텍스트에서 duration, width, height, fps, audio 존재 여부를 파싱한다.
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataProbe.cs`
  - `ffmpeg -hide_banner -i "<path>"`를 실행하고 parser로 메타데이터를 만든다.
- Create: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataParserTests.cs`
  - FFmpeg 출력 파싱 테스트를 담당한다.
- Create: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataProbeTests.cs`
  - probe가 runner 출력과 parser를 연결하는지 검증한다.
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
  - 외부 MP4 입력 오디오를 같은 입력의 `[0:a]`에서 트림/매핑하는 MP4 저장 명령을 추가한다.
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
  - 외부 MP4 오디오 유지 명령 테스트를 추가한다.
- Modify: `src/EzShot.App/Services/AppServices.cs`
  - media metadata probe factory를 제공한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 생성자를 `VideoEditSource` 기반으로 일반화한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml`
  - `영상 파일 편집` 버튼을 추가한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 외부 MP4 열기, 저장창 표시, FFmpeg 저장 실행 흐름을 추가한다.
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
  - UI 버튼, 외부 MP4 흐름, 원본 삭제 금지 구조를 문자열 기반으로 검증한다.

## Data Flow

녹화 완료:

```text
FfmpegRecordingSession.StopAsync()
  -> FfmpegRecordedSegment
  -> VideoEditSource.FromRecording(...)
  -> RecordingSaveDialog
  -> preview mp4 생성
  -> 저장 경로 선택
  -> FFmpeg MP4/GIF 변환
  -> 임시 .capture.mkv, .preview.mp4 삭제
```

외부 MP4 편집:

```text
영상 파일 편집 버튼
  -> FileOpenPicker(.mp4)
  -> FfmpegMediaMetadataProbe.ReadAsync()
  -> VideoEditSource.FromExternalFile(...)
  -> RecordingSaveDialog
  -> preview mp4 생성
  -> 저장 경로 선택
  -> FFmpeg MP4/GIF 변환
  -> .preview.mp4만 삭제
  -> 원본 MP4 유지
```

---

### Task 1: 공통 입력 모델 추가

**Files:**
- Create: `src/EzShot.Core/Recording/VideoEditSource.cs`
- Test: `tests/EzShot.Core.Tests/Recording/VideoEditSourceTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests/EzShot.Core.Tests/Recording/VideoEditSourceTests.cs`.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class VideoEditSourceTests
{
    [Fact]
    public void FromExternalFile_Creates_Source_That_Does_Not_Delete_Input_After_Workflow()
    {
        var source = VideoEditSource.FromExternalFile(
            @"C:\Videos\sample.mp4",
            TimeSpan.FromSeconds(12),
            width: 1920,
            height: 1080,
            sourceFrameRate: 30,
            includeAudio: true);

        Assert.Equal(@"C:\Videos\sample.mp4", source.VideoPath);
        Assert.Equal(new ScreenRect(0, 0, 1920, 1080), source.SourceRect);
        Assert.Equal(TimeSpan.FromSeconds(12), source.Duration);
        Assert.Equal(30, source.SourceFrameRate);
        Assert.True(source.IncludeAudio);
        Assert.False(source.DeleteVideoAfterWorkflow);
        Assert.Equal("sample_edited", source.SuggestedFileName);
    }

    [Fact]
    public void FromRecording_Creates_Source_That_Deletes_Temp_Input_After_Workflow()
    {
        var source = VideoEditSource.FromRecording(
            @"C:\Temp\capture.capture.mkv",
            TimeSpan.FromSeconds(5),
            new ScreenRect(10, 20, 1280, 720),
            sourceFrameRate: 60,
            includeAudio: false);

        Assert.True(source.DeleteVideoAfterWorkflow);
        Assert.Equal("EzShot_" + source.CreatedAtLocal.ToString("yyyyMMdd_HHmmss"), source.SuggestedFileName);
    }

    [Fact]
    public void FromExternalFile_Rejects_Duration_Shorter_Than_Minimum_Trim_Range()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VideoEditSource.FromExternalFile(
                "short.mp4",
                TimeSpan.FromMilliseconds(50),
                1920,
                1080,
                30,
                includeAudio: false));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter VideoEditSourceTests
```

Expected: `VideoEditSource` 타입이 없어 실패한다.

- [ ] **Step 3: 구현**

Create `src/EzShot.Core/Recording/VideoEditSource.cs`.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public sealed record VideoEditSource(
    string VideoPath,
    TimeSpan Duration,
    ScreenRect SourceRect,
    int SourceFrameRate,
    bool IncludeAudio,
    bool DeleteVideoAfterWorkflow,
    string SuggestedFileName,
    DateTimeOffset CreatedAtLocal)
{
    public static VideoEditSource FromRecording(
        string videoPath,
        TimeSpan duration,
        ScreenRect sourceRect,
        int sourceFrameRate,
        bool includeAudio)
    {
        Validate(videoPath, duration, sourceRect.Width, sourceRect.Height, sourceFrameRate);
        var createdAtLocal = DateTimeOffset.Now;
        return new VideoEditSource(
            videoPath,
            duration,
            sourceRect,
            sourceFrameRate,
            includeAudio,
            DeleteVideoAfterWorkflow: true,
            SuggestedFileName: $"EzShot_{createdAtLocal:yyyyMMdd_HHmmss}",
            createdAtLocal);
    }

    public static VideoEditSource FromExternalFile(
        string videoPath,
        TimeSpan duration,
        int width,
        int height,
        int sourceFrameRate,
        bool includeAudio)
    {
        Validate(videoPath, duration, width, height, sourceFrameRate);
        var createdAtLocal = DateTimeOffset.Now;
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "video";
        }

        return new VideoEditSource(
            videoPath,
            duration,
            new ScreenRect(0, 0, width, height),
            sourceFrameRate,
            includeAudio,
            DeleteVideoAfterWorkflow: false,
            SuggestedFileName: $"{baseName}_edited",
            createdAtLocal);
    }

    private static void Validate(
        string videoPath,
        TimeSpan duration,
        int width,
        int height,
        int sourceFrameRate)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            throw new ArgumentException("영상 파일 경로는 비어 있을 수 없습니다.", nameof(videoPath));
        }

        if (duration < RecordingTrimRange.MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "영상 길이는 최소 100ms 이상이어야 합니다.");
        }

        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "영상 해상도는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "원본 FPS는 0보다 커야 합니다.");
        }
    }
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter VideoEditSourceTests
```

Expected: `VideoEditSourceTests` 통과.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Core\Recording\VideoEditSource.cs tests\EzShot.Core.Tests\Recording\VideoEditSourceTests.cs
git commit -m "feat: add video edit source model"
```

---

### Task 2: FFmpeg 메타데이터 parser 추가

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadata.cs`
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataParser.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataParserTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataParserTests.cs`.

```csharp
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegMediaMetadataParserTests
{
    [Fact]
    public void Parse_Extracts_Duration_Size_Fps_And_Audio()
    {
        const string output = """
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'sample.mp4':
  Duration: 00:01:23.45, start: 0.000000, bitrate: 8022 kb/s
  Stream #0:0[0x1](und): Video: h264 (High), yuv420p(progressive), 1920x1080 [SAR 1:1 DAR 16:9], 29.97 fps, 29.97 tbr, 30k tbn (default)
  Stream #0:1[0x2](und): Audio: aac (LC), 48000 Hz, stereo, fltp, 160 kb/s (default)
""";

        var metadata = FfmpegMediaMetadataParser.Parse(output);

        Assert.Equal(TimeSpan.FromSeconds(83.45), metadata.Duration);
        Assert.Equal(1920, metadata.Width);
        Assert.Equal(1080, metadata.Height);
        Assert.Equal(30, metadata.FrameRate);
        Assert.True(metadata.HasAudio);
    }

    [Fact]
    public void Parse_Uses_Tbr_When_Fps_Is_Missing()
    {
        const string output = """
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'variable.mp4':
  Duration: 00:00:10.00, start: 0.000000, bitrate: 2000 kb/s
  Stream #0:0[0x1](und): Video: hevc, yuv420p, 1280x720, 24 tbr, 24k tbn (default)
""";

        var metadata = FfmpegMediaMetadataParser.Parse(output);

        Assert.Equal(1280, metadata.Width);
        Assert.Equal(720, metadata.Height);
        Assert.Equal(24, metadata.FrameRate);
        Assert.False(metadata.HasAudio);
    }

    [Fact]
    public void Parse_Throws_When_Required_Metadata_Is_Missing()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => FfmpegMediaMetadataParser.Parse("not a media file"));

        Assert.Contains("MP4 메타데이터를 읽을 수 없습니다.", exception.Message);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegMediaMetadataParserTests
```

Expected: parser 타입이 없어 실패한다.

- [ ] **Step 3: 구현**

Create `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadata.cs`.

```csharp
namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegMediaMetadata(
    TimeSpan Duration,
    int Width,
    int Height,
    int FrameRate,
    bool HasAudio);
```

Create `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataParser.cs`.

```csharp
using System.Globalization;
using System.Text.RegularExpressions;

namespace EzShot.Infrastructure.Recording;

public static partial class FfmpegMediaMetadataParser
{
    public static FfmpegMediaMetadata Parse(string ffmpegOutput)
    {
        if (string.IsNullOrWhiteSpace(ffmpegOutput))
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. FFmpeg 출력이 비어 있습니다.");
        }

        var duration = ParseDuration(ffmpegOutput);
        var videoMatch = VideoStreamRegex().Match(ffmpegOutput);
        if (!videoMatch.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. 비디오 스트림을 찾지 못했습니다.");
        }

        var width = int.Parse(videoMatch.Groups["width"].Value, CultureInfo.InvariantCulture);
        var height = int.Parse(videoMatch.Groups["height"].Value, CultureInfo.InvariantCulture);
        var frameRate = ParseFrameRate(ffmpegOutput);
        var hasAudio = AudioStreamRegex().IsMatch(ffmpegOutput);

        return new FfmpegMediaMetadata(duration, width, height, frameRate, hasAudio);
    }

    private static TimeSpan ParseDuration(string output)
    {
        var match = DurationRegex().Match(output);
        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. 영상 길이를 찾지 못했습니다.");
        }

        var hours = int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture);
        var seconds = double.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture);

        return TimeSpan.FromHours(hours)
            + TimeSpan.FromMinutes(minutes)
            + TimeSpan.FromSeconds(seconds);
    }

    private static int ParseFrameRate(string output)
    {
        var match = FrameRateRegex().Match(output);
        if (!match.Success)
        {
            match = TbrRegex().Match(output);
        }

        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. FPS를 찾지 못했습니다.");
        }

        var value = double.Parse(match.Groups["fps"].Value, CultureInfo.InvariantCulture);
        return Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    [GeneratedRegex(@"Duration:\s*(?<hours>\d{2}):(?<minutes>\d{2}):(?<seconds>\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*Video:.*?,\s*(?<width>\d{2,5})x(?<height>\d{2,5})(?:\s|\[|,)", RegexOptions.CultureInvariant)]
    private static partial Regex VideoStreamRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*Video:.*?,\s*(?<fps>\d+(?:\.\d+)?)\s*fps", RegexOptions.CultureInvariant)]
    private static partial Regex FrameRateRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*Video:.*?,\s*(?<fps>\d+(?:\.\d+)?)\s*tbr", RegexOptions.CultureInvariant)]
    private static partial Regex TbrRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*Audio:", RegexOptions.CultureInvariant)]
    private static partial Regex AudioStreamRegex();
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegMediaMetadataParserTests
```

Expected: parser tests 통과.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Infrastructure\Recording\FfmpegMediaMetadata.cs src\EzShot.Infrastructure\Recording\FfmpegMediaMetadataParser.cs tests\EzShot.Infrastructure.Tests\Recording\FfmpegMediaMetadataParserTests.cs
git commit -m "feat: parse ffmpeg media metadata"
```

---

### Task 3: FFmpeg metadata probe 추가

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataProbe.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataProbeTests.cs`
- Modify: `src/EzShot.App/Services/AppServices.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests/EzShot.Infrastructure.Tests/Recording/FfmpegMediaMetadataProbeTests.cs`.

```csharp
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegMediaMetadataProbeTests
{
    [Fact]
    public async Task ReadAsync_Runs_Ffmpeg_Input_Probe_And_Returns_Metadata()
    {
        var runner = new FakeMetadataProbeRunner("""
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'sample.mp4':
  Duration: 00:00:05.00, start: 0.000000, bitrate: 1000 kb/s
  Stream #0:0: Video: h264, yuv420p, 640x360, 30 fps, 30 tbr, 15360 tbn
  Stream #0:1: Audio: aac, 48000 Hz, stereo
""");
        var probe = new FfmpegMediaMetadataProbe(runner);

        var metadata = await probe.ReadAsync(@"C:\Videos\sample.mp4", CancellationToken.None);

        Assert.Equal("-hide_banner -i \"C:\\Videos\\sample.mp4\"", runner.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(5), metadata.Duration);
        Assert.Equal(640, metadata.Width);
        Assert.Equal(360, metadata.Height);
        Assert.Equal(30, metadata.FrameRate);
        Assert.True(metadata.HasAudio);
    }

    [Fact]
    public async Task ReadAsync_Rejects_NonMp4_File()
    {
        var probe = new FfmpegMediaMetadataProbe(new FakeMetadataProbeRunner(string.Empty));

        await Assert.ThrowsAsync<ArgumentException>(
            () => probe.ReadAsync(@"C:\Videos\sample.mov", CancellationToken.None));
    }

    private sealed class FakeMetadataProbeRunner : IFfmpegMediaMetadataProbeRunner
    {
        private readonly string _standardError;

        public FakeMetadataProbeRunner(string standardError)
        {
            _standardError = standardError;
        }

        public string Arguments { get; private set; } = string.Empty;

        public Task<FfmpegMediaMetadataProbeResult> RunAsync(
            string arguments,
            CancellationToken cancellationToken)
        {
            Arguments = arguments;
            return Task.FromResult(new FfmpegMediaMetadataProbeResult(1, string.Empty, _standardError));
        }
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter FfmpegMediaMetadataProbeTests
```

Expected: probe 타입이 없어 실패한다.

- [ ] **Step 3: 구현**

Create `src/EzShot.Infrastructure/Recording/FfmpegMediaMetadataProbe.cs`.

```csharp
using System.Diagnostics;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegMediaMetadataProbe
{
    private readonly IFfmpegMediaMetadataProbeRunner _runner;

    public FfmpegMediaMetadataProbe(IFfmpegMediaMetadataProbeRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<FfmpegMediaMetadata> ReadAsync(
        string inputPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("영상 파일 경로는 비어 있을 수 없습니다.", nameof(inputPath));
        }

        if (!string.Equals(Path.GetExtension(inputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("MP4 파일만 편집할 수 있습니다.", nameof(inputPath));
        }

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("영상 파일을 찾을 수 없습니다.", inputPath);
        }

        var result = await _runner.RunAsync(
            $"-hide_banner -i {Quote(inputPath)}",
            cancellationToken).ConfigureAwait(false);

        var output = string.Join(
            Environment.NewLine,
            new[] { result.StandardOutput, result.StandardError }.Where(value => !string.IsNullOrWhiteSpace(value)));

        return FfmpegMediaMetadataParser.Parse(output);
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}

public interface IFfmpegMediaMetadataProbeRunner
{
    Task<FfmpegMediaMetadataProbeResult> RunAsync(
        string arguments,
        CancellationToken cancellationToken);
}

public sealed record FfmpegMediaMetadataProbeResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);

public sealed class FfmpegMediaMetadataProbeRunner : IFfmpegMediaMetadataProbeRunner
{
    private readonly string _ffmpegPath;

    public FfmpegMediaMetadataProbeRunner(string ffmpegPath)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
    }

    public async Task<FfmpegMediaMetadataProbeResult> RunAsync(
        string arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("FFmpeg 메타데이터 확인 프로세스를 시작하지 못했습니다.");

        var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return new FfmpegMediaMetadataProbeResult(
            process.ExitCode,
            await standardOutputTask.ConfigureAwait(false),
            await standardErrorTask.ConfigureAwait(false));
    }
}
```

- [ ] **Step 4: AppServices factory 추가**

Modify `src/EzShot.App/Services/AppServices.cs`.

```csharp
public static FfmpegMediaMetadataProbe? CreateMediaMetadataProbe()
{
    return FfmpegPath is null
        ? null
        : new FfmpegMediaMetadataProbe(new FfmpegMediaMetadataProbeRunner(FfmpegPath));
}
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter "FfmpegMediaMetadataParserTests|FfmpegMediaMetadataProbeTests"
```

Expected: metadata parser/probe tests 통과.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.Infrastructure\Recording\FfmpegMediaMetadataProbe.cs src\EzShot.App\Services\AppServices.cs tests\EzShot.Infrastructure.Tests\Recording\FfmpegMediaMetadataProbeTests.cs
git commit -m "feat: add mp4 metadata probe"
```

---

### Task 4: 외부 MP4 입력 오디오 저장 명령 추가

**Files:**
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Add to `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`.

```csharp
[Fact]
public void BuildMp4FromMediaInputArgs_With_InputAudio_Maps_Filtered_Video_And_Audio()
{
    var rect = new ScreenRect(0, 0, 1920, 1080);
    var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 160_000, includeSystemAudio: true);
    var trimRange = RecordingTrimRange.Create(
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(10));

    var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
        "input.mp4",
        "output.mp4",
        rect,
        quality,
        trimRange,
        includeInputAudio: true);

    Assert.Contains("-i \"input.mp4\"", args);
    Assert.Contains("[0:v]trim=start=2:duration=6,setpts=PTS-STARTPTS,scale=1280:720", args);
    Assert.Contains("[0:a]atrim=start=2:duration=6,asetpts=PTS-STARTPTS[a]", args);
    Assert.Contains("-map \"[v]\"", args);
    Assert.Contains("-map \"[a]\"", args);
    Assert.Contains("-c:v h264_mf", args);
    Assert.Contains("-c:a aac", args);
    Assert.Contains("-shortest", args);
    Assert.Contains("\"output.mp4\"", args);
    Assert.DoesNotContain("-f rawvideo", args);
    Assert.DoesNotContain("-pix_fmt bgra", args);
}

[Fact]
public void BuildMp4FromMediaInputArgs_Without_InputAudio_Uses_Video_Filter_Path()
{
    var rect = new ScreenRect(0, 0, 1920, 1080);
    var quality = new Mp4Quality(1920, 1080, 60, 12_000_000, 160_000, includeSystemAudio: false);
    var trimRange = RecordingTrimRange.Full(TimeSpan.FromSeconds(10));

    var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
        "input.mp4",
        "output.mp4",
        rect,
        quality,
        trimRange,
        includeInputAudio: false);

    Assert.Contains("-vf \"scale=1920:1080:flags=lanczos,pad=ceil(iw/2)*2:ceil(ih/2)*2\"", args);
    Assert.DoesNotContain("-filter_complex", args);
    Assert.DoesNotContain("-map \"[a]\"", args);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter BuildMp4FromMediaInputArgs
```

Expected: `BuildMp4FromMediaInputArgs`가 없어 실패한다.

- [ ] **Step 3: 구현**

Modify `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`.

```csharp
public static string BuildMp4FromMediaInputArgs(
    string inputPath,
    string outputPath,
    ScreenRect sourceRect,
    Mp4Quality quality,
    RecordingTrimRange trimRange,
    bool includeInputAudio)
{
    ValidatePath(inputPath, nameof(inputPath));
    ValidatePath(outputPath, nameof(outputPath));
    ValidateSourceRect(sourceRect, nameof(sourceRect));
    ValidateMp4Quality(quality, nameof(quality));
    ValidateTrimRange(trimRange, nameof(trimRange));

    var videoFilter = BuildMp4VideoFilter(quality, trimRange);
    if (!includeInputAudio)
    {
        return string.Join(' ', new[]
        {
            "-y",
            $"-i {Quote(inputPath)}",
            "-c:v h264_mf",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    var audioFilter = BuildInputAudioFilter(trimRange);
    var filterGraph = $"[0:v]{videoFilter}[v];[0:a]{audioFilter}[a]";

    return string.Join(' ', new[]
    {
        "-y",
        $"-i {Quote(inputPath)}",
        $"-filter_complex {Quote(filterGraph)}",
        $"-map {Quote("[v]")}",
        $"-map {Quote("[a]")}",
        "-c:v h264_mf",
        $"-b:v {quality.VideoBitrateBitsPerSecond}",
        $"-r {quality.Fps}",
        "-pix_fmt yuv420p",
        "-c:a aac",
        $"-b:a {quality.AudioBitrateBitsPerSecond}",
        "-shortest",
        Quote(outputPath)
    });
}

private static string BuildInputAudioFilter(RecordingTrimRange trimRange)
{
    return $"atrim=start={FormatFilterSeconds(trimRange.Start)}:duration={FormatFilterSeconds(trimRange.Duration)},asetpts=PTS-STARTPTS";
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "BuildMp4FromMediaInputArgs|FfmpegCommandBuilderTests"
```

Expected: `FfmpegCommandBuilderTests` 통과.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Core\Recording\FfmpegCommandBuilder.cs tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs
git commit -m "feat: add media input mp4 export command"
```

---

### Task 5: 저장창을 VideoEditSource 기반으로 일반화

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Add to `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`.

```csharp
[Fact]
public void RecordingSaveDialog_Uses_VideoEditSource_Instead_Of_Raw_Recording_Constructor_Arguments()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

    Assert.Contains("private readonly VideoEditSource _source;", code);
    Assert.Contains("public RecordingSaveDialog(", code);
    Assert.Contains("VideoEditSource source", code);
    Assert.Contains("_duration = source.Duration;", code);
    Assert.Contains("_sourceRect = source.SourceRect;", code);
    Assert.Contains("_sourceFrameRate = source.SourceFrameRate;", code);
    Assert.Contains("_includeSystemAudio = source.IncludeAudio;", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Uses_VideoEditSource
```

Expected: `VideoEditSource` 생성자가 없어 실패한다.

- [ ] **Step 3: 저장창 생성자 수정**

Modify `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`.

```csharp
private readonly VideoEditSource _source;

public RecordingSaveDialog(
    VideoEditSource source,
    Func<CancellationToken, Task<string>> createPreviewAsync)
{
    ArgumentNullException.ThrowIfNull(source);

    InitializeComponent();
    _source = source;
    _previewPlaybackTimer = DispatcherQueue.CreateTimer();
    _previewPlaybackTimer.Interval = TimeSpan.FromMilliseconds(100);
    _previewPlaybackTimer.IsRepeating = true;
    _previewPlaybackTimer.Tick += PreviewPlaybackTimer_Tick;
    if (PreviewPlayer.MediaPlayer is not null)
    {
        PreviewPlayer.MediaPlayer.MediaEnded += PreviewMediaPlayer_MediaEnded;
    }
    ApplyIntegratedTitleBar();

    var initialWindowSize = WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow, _lastClosedPosition);
    AppWindow.Resize(initialWindowSize);
    RestoreLastClosedPosition(initialWindowSize);

    _duration = source.Duration;
    _sourceRect = source.SourceRect;
    _sourceFrameRate = source.SourceFrameRate;
    _includeSystemAudio = source.IncludeAudio;
    _createPreviewAsync = createPreviewAsync ?? throw new ArgumentNullException(nameof(createPreviewAsync));
    _trimRange = RecordingTrimRange.Full(_duration);

    ConfigureBitrateSlider();
    DurationText.Text = $"녹화 시간: {FormatDuration(_duration)}";
    FormatComboBox.SelectionChanged += SaveOption_SelectionChanged;
    ResolutionScaleComboBox.SelectionChanged += SaveOption_SelectionChanged;
    OutputFrameRateComboBox.SelectionChanged += SaveOption_SelectionChanged;
    GifPaletteColorCountComboBox.SelectionChanged += SaveOption_SelectionChanged;
    Closed += RecordingSaveDialog_Closed;
    PopulateOutputFrameRates();
    InitializeBitrate();
    InitializeTrimControls();
    UpdatePreviewPlaybackVisuals();
    UpdateEstimate();
}
```

Remove the old overloads that directly accept `duration`, `sourceRect`, and `includeSystemAudio`, after all call sites are updated in this task.

- [ ] **Step 4: 녹화 흐름에서 VideoEditSource 생성**

Modify `src/EzShot.App/Views/RecordingPage.xaml.cs` inside `PrepareRecordingSaveAsync`.

```csharp
var source = VideoEditSource.FromRecording(
    videoPath,
    actualDuration,
    sourceRect,
    sourceFrameRate,
    includeSystemAudio && !string.IsNullOrWhiteSpace(systemAudioPath));

var dialog = new RecordingSaveDialog(
    source,
    cancellationToken => CreateRecordingPreviewAsync(
        source.VideoPath,
        source.SourceRect,
        source.SourceFrameRate,
        cancellationToken));
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RecordingSaveDialog_Uses_VideoEditSource|RecordingPage_Passes_Async_Preview_Creation_To_Save_Dialog|RecordingPage_Rejects_Recordings_Shorter_Than_Minimum_Trim_Duration"
```

Expected: 관련 저장창/녹화 흐름 테스트 통과.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingSaveDialog.xaml.cs src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "refactor: use video edit source in save dialog"
```

---

### Task 6: 외부 MP4 편집 버튼과 파일 열기 흐름 추가

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Add to `tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs`.

```csharp
[Fact]
public void RecordingPage_Contains_Open_Existing_Mp4_Edit_Button()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

    Assert.Contains("OpenExistingVideoEditButton", xaml);
    Assert.Contains("OpenExistingVideoEditButton_Click", xaml);
    Assert.Contains("영상 파일 편집", xaml);
    Assert.Contains("EditExistingMp4Async", code);
    Assert.Contains("FileOpenPicker", code);
    Assert.Contains(".mp4", code);
    Assert.Contains("CreateMediaMetadataProbe()", code);
    Assert.Contains("VideoEditSource.FromExternalFile", code);
}

[Fact]
public void RecordingPage_Does_Not_Delete_External_Mp4_After_Edit_Save()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

    Assert.Contains("DeleteVideoAfterWorkflow", code);
    Assert.Contains("if (source.DeleteVideoAfterWorkflow)", code);
    Assert.DoesNotContain("DeleteIfExists(source.VideoPath);", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "Open_Existing_Mp4|External_Mp4"
```

Expected: 버튼과 흐름이 없어 실패한다.

- [ ] **Step 3: XAML 버튼 추가**

Modify `src\EzShot.App\Views\RecordingPage.xaml` in the button stack, immediately before `OpenSaveFolderButton`.

```xml
<Button
    x:Name="OpenExistingVideoEditButton"
    Width="180"
    Height="32"
    HorizontalAlignment="Left"
    Click="OpenExistingVideoEditButton_Click"
    Content="영상 파일 편집" />
```

- [ ] **Step 4: 파일 열기와 외부 편집 흐름 추가**

Modify `src\EzShot.App\Views\RecordingPage.xaml.cs`.

```csharp
private async void OpenExistingVideoEditButton_Click(object sender, RoutedEventArgs e)
{
    await EditExistingMp4Async();
}

private async Task EditExistingMp4Async()
{
    if (_isBusy || _recordingSession is not null)
    {
        return;
    }

    var probe = AppServices.CreateMediaMetadataProbe();
    if (probe is null)
    {
        SetStatus("FFmpeg 실행 파일을 찾을 수 없어 영상 파일을 편집할 수 없습니다.");
        return;
    }

    try
    {
        SetControls(isRecording: false, isBusy: true);
        var inputPath = await PickExistingMp4PathAsync();
        if (inputPath is null)
        {
            SetStatus("영상 파일 편집이 취소되었습니다.");
            return;
        }

        SetStatus("영상 파일 정보를 확인하는 중입니다.");
        var metadata = await probe.ReadAsync(inputPath, CancellationToken.None);
        var source = VideoEditSource.FromExternalFile(
            inputPath,
            metadata.Duration,
            metadata.Width,
            metadata.Height,
            metadata.FrameRate,
            metadata.HasAudio);

        await SaveVideoEditSourceAsync(source, systemAudioPath: null, systemAudioStartOffset: TimeSpan.Zero);
    }
    catch (Exception ex)
    {
        SetStatus($"영상 파일을 편집할 수 없습니다. {ex.Message}");
    }
    finally
    {
        SetControls(isRecording: false, isBusy: false);
    }
}

private async Task<string?> PickExistingMp4PathAsync()
{
    if (AppServices.MainWindow is not { } ownerWindow)
    {
        return null;
    }

    var picker = new FileOpenPicker(ownerWindow.AppWindow.Id)
    {
        SuggestedStartLocation = PickerLocationId.VideosLibrary
    };
    picker.FileTypeFilter.Add(".mp4");

    var file = await picker.PickSingleFileAsync();
    return file?.Path;
}
```

- [ ] **Step 5: 녹화 저장과 외부 저장 공통 함수 분리**

In `RecordingPage.xaml.cs`, extract common save execution.

```csharp
private async Task SaveVideoEditSourceAsync(
    VideoEditSource source,
    string? systemAudioPath,
    TimeSpan systemAudioStartOffset)
{
    PreparedRecordingSave? preparedSave = null;
    RecordingSaveProgressWindow? progressWindow = null;

    try
    {
        preparedSave = await PrepareVideoEditSaveAsync(source, systemAudioPath, systemAudioStartOffset);
        if (preparedSave is null)
        {
            if (source.DeleteVideoAfterWorkflow)
            {
                AppServices.RecordingStore.DeleteIfExists(source.VideoPath);
            }

            return;
        }

        var runner = new FfmpegProcessRunner(AppServices.FfmpegPath!);
        progressWindow = ShowSaveProgressWindow();
        var progress = new Progress<FfmpegProgress>(progress => progressWindow.UpdateProgress(progress));
        await runner.RunAsync(preparedSave.FfmpegArguments, preparedSave.ActualDuration, progress, CancellationToken.None);

        if (source.DeleteVideoAfterWorkflow)
        {
            AppServices.RecordingStore.DeleteIfExists(source.VideoPath);
        }

        DeletePreviewIfExists(preparedSave.PreviewPath);
        UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);
        SetStatus($"영상 저장 완료: {preparedSave.OutputPath}");
        OpenRecordingSaveFolder(showMissingStatus: false);
    }
    catch
    {
        if (source.DeleteVideoAfterWorkflow)
        {
            TryDeleteTempVideo(source.VideoPath);
        }

        DeletePreviewIfExists(preparedSave?.PreviewPath);
        throw;
    }
    finally
    {
        CloseSaveProgressWindow(progressWindow);
    }
}
```

Then update `StopRecordingAsync` to call this function after `VideoEditSource.FromRecording(...)` is created.

- [ ] **Step 6: 저장 경로 기본 파일명과 원본 덮어쓰기 차단**

Modify `PickSavePathAsync` to accept suggested file name and input path.

```csharp
private async Task<string?> PickSavePathAsync(
    RecordingSaveSelection selection,
    Window ownerWindow,
    string suggestedFileName,
    string inputPath)
{
    var picker = new FileSavePicker(ownerWindow.AppWindow.Id)
    {
        SuggestedStartLocation = PickerLocationId.VideosLibrary,
        SuggestedFileName = suggestedFileName
    };
    picker.FileTypeChoices.Add(selection.FileTypeDescription, new List<string> { selection.FileExtension });

    var pickedPath = ownerWindow is RecordingSaveDialog recordingSaveDialog
        ? await PickSavePathWithTopmostSuspendedAsync(picker, recordingSaveDialog)
        : (await picker.PickSaveFileAsync())?.Path;

    if (pickedPath is null)
    {
        return null;
    }

    if (string.Equals(Path.GetFullPath(pickedPath), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("원본 영상 파일과 같은 경로로 저장할 수 없습니다. 다른 파일 이름을 선택해 주세요.");
    }

    return pickedPath;
}

private static async Task<string?> PickSavePathWithTopmostSuspendedAsync(
    FileSavePicker picker,
    RecordingSaveDialog recordingSaveDialog)
{
    using (recordingSaveDialog.SuspendTopmostForModalDialog())
    {
        var pickedFile = await picker.PickSaveFileAsync();
        return pickedFile?.Path;
    }
}
```

- [ ] **Step 7: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "Open_Existing_Mp4|External_Mp4|RecordingSavePicker|RecordingPage_Uses_Encoded_Temp_Video"
```

Expected: recording page flow tests 통과.

- [ ] **Step 8: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingPage.xaml src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: open existing mp4 in save editor"
```

---

### Task 7: 외부 MP4 저장 명령 연결

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Add to `tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs`.

```csharp
[Fact]
public void RecordingPage_Uses_Media_Input_Export_For_External_Mp4_With_Audio()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

    Assert.Contains("BuildFfmpegArguments(", code);
    Assert.Contains("VideoEditSource source", code);
    Assert.Contains("source.IncludeAudio", code);
    Assert.Contains("source.DeleteVideoAfterWorkflow", code);
    Assert.Contains("FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(", code);
    Assert.Contains("FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(", code);
    Assert.Contains("FfmpegCommandBuilder.BuildGifFromEncodedInputArgs(", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingPage_Uses_Media_Input_Export
```

Expected: external MP4 export branch가 없어 실패한다.

- [ ] **Step 3: BuildFfmpegArguments 분기 수정**

Modify `RecordingPage.xaml.cs`.

```csharp
private static string BuildFfmpegArguments(
    VideoEditSource source,
    string outputPath,
    RecordingSaveSelection selection,
    string? systemAudioPath,
    TimeSpan systemAudioStartOffset)
{
    if (selection.Format == RecordingSaveFormat.Gif)
    {
        return FfmpegCommandBuilder.BuildGifFromEncodedInputArgs(
            source.VideoPath,
            outputPath,
            source.SourceRect,
            selection.GifQuality,
            selection.TrimRange);
    }

    if (!source.DeleteVideoAfterWorkflow)
    {
        return FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
            source.VideoPath,
            outputPath,
            source.SourceRect,
            selection.Mp4Quality,
            selection.TrimRange,
            includeInputAudio: source.IncludeAudio);
    }

    return BuildRecordingMp4Arguments(
        source.VideoPath,
        outputPath,
        source.SourceRect,
        selection,
        systemAudioPath,
        systemAudioStartOffset);
}
```

Rename the current `BuildMp4Arguments` to `BuildRecordingMp4Arguments` so it stays dedicated to recorded temp video plus optional WASAPI WAV.

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "RecordingPage_Uses_Media_Input_Export|RecordingPage_Passes_System_Audio_Path_Only_To_Final_Mp4|RecordingPage_Uses_Selected_Trim_Range"
```

Expected: MP4/GIF command wiring tests 통과.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "feat: export edited external mp4"
```

---

### Task 8: 진행률, 취소, 정리 정책 검증

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Add to `tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs`.

```csharp
[Fact]
public void RecordingPage_Cleans_Only_Preview_For_External_Mp4_Workflow()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
    var saveMethod = ExtractMethod(code, "private async Task SaveVideoEditSourceAsync");

    Assert.Contains("DeletePreviewIfExists(preparedSave.PreviewPath);", saveMethod);
    Assert.Contains("if (source.DeleteVideoAfterWorkflow)", saveMethod);
    Assert.Contains("AppServices.RecordingStore.DeleteIfExists(source.VideoPath);", saveMethod);
    Assert.Contains("TryDeleteTempVideo(source.VideoPath);", saveMethod);
    Assert.DoesNotContain("File.Delete(source.VideoPath)", saveMethod);
}

[Fact]
public void RecordingPage_Uses_Source_Duration_For_Save_Progress()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
    var prepareMethod = ExtractMethod(code, "private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync");

    Assert.Contains("new PreparedRecordingSave(outputPath, selection, source.SourceFrameRate, selection.TrimRange.Duration", prepareMethod);
    Assert.DoesNotContain("actualDuration", prepareMethod);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "Cleans_Only_Preview|Source_Duration"
```

Expected: 공통 저장 메서드가 아직 정리되지 않아 실패한다.

- [ ] **Step 3: PrepareVideoEditSaveAsync로 이름과 책임 정리**

Replace `PrepareRecordingSaveAsync` with `PrepareVideoEditSaveAsync`.

```csharp
private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync(
    VideoEditSource source,
    string? systemAudioPath,
    TimeSpan systemAudioStartOffset)
{
    var dialog = new RecordingSaveDialog(
        source,
        cancellationToken => CreateRecordingPreviewAsync(
            source.VideoPath,
            source.SourceRect,
            source.SourceFrameRate,
            cancellationToken));

    while (true)
    {
        var shouldSave = await dialog.ShowSaveWindowAsync();
        if (!shouldSave)
        {
            DeletePreviewIfExists(dialog.PreviewPath);
            RecordingStatusText.Text = "영상 저장이 취소되었습니다.";
            return null;
        }

        try
        {
            var selection = dialog.CreateSelection();
            var outputPath = await PickSavePathAsync(
                selection,
                dialog,
                source.SuggestedFileName,
                source.VideoPath);
            if (outputPath is null)
            {
                dialog.RestoreAfterCanceledSavePathPicker();
                RecordingStatusText.Text = "영상 저장 위치 선택이 취소되었습니다.";
                continue;
            }

            dialog.CloseAfterSavePathPicker();
            var ffmpegArguments = BuildFfmpegArguments(
                source,
                outputPath,
                selection,
                systemAudioPath,
                systemAudioStartOffset);
            return new PreparedRecordingSave(
                outputPath,
                selection,
                source.SourceFrameRate,
                selection.TrimRange.Duration,
                ffmpegArguments,
                dialog.PreviewPath);
        }
        catch
        {
            dialog.CloseAfterSavePathPicker();
            DeletePreviewIfExists(dialog.PreviewPath);
            throw;
        }
    }
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "Cleans_Only_Preview|Source_Duration|RecordingSavePicker_Cancel|RecordingPage_Shows_Save_Progress"
```

Expected: 저장 진행률과 정리 정책 테스트 통과.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "refactor: share video save workflow"
```

---

### Task 9: 전체 검증과 패키징

**Files:**
- Verify only.

- [ ] **Step 1: Core 테스트**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 Core 테스트 통과.

- [ ] **Step 2: Infrastructure 테스트**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 Infrastructure 테스트 통과.

- [ ] **Step 3: Release 빌드**

Run:

```powershell
dotnet build EzShot.sln -c Release
```

Expected: 경고 0개, 오류 0개.

- [ ] **Step 4: 설치 패키징**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-SelfContainedInstaller.ps1
```

Expected:

```text
Self-contained installer created: C:\Users\gksru\Dev\MyDev\EzShot\artifacts\installer\EzShotSetup.exe
```

- [ ] **Step 5: 수동 smoke test**

1. EzShot으로 5초 MP4를 저장한다.
2. 녹화 페이지의 `영상 파일 편집` 버튼으로 방금 저장한 MP4를 연다.
3. 트림 시작/끝 핸들을 움직이고 MP4로 새 파일 저장한다.
4. 새 MP4가 트림 구간만 재생되고 원본 MP4가 그대로 남아 있는지 확인한다.
5. 같은 입력 파일을 다시 열고 GIF로 저장한다.
6. GIF 저장 결과에 오디오가 포함되지 않는지 확인한다.
7. 원본 MP4와 같은 경로를 저장 대상으로 선택했을 때 저장이 차단되는지 확인한다.
8. 잘못된 확장자 파일은 picker에서 보이지 않는지 확인한다.

- [ ] **Step 6: 최종 커밋**

```powershell
git status --short
git add src tests
git commit -m "feat: edit existing mp4 with save dialog"
```

---

## Risk Controls

- 원본 보존: 외부 MP4는 `DeleteVideoAfterWorkflow = false`이고, 정리 코드는 이 값을 반드시 확인한다.
- 저장 덮어쓰기 방지: 저장 경로와 입력 경로가 같으면 예외를 던진다.
- 배포 용량: `ffprobe.exe`를 추가하지 않고 기존 번들 `ffmpeg.exe`로 메타데이터를 읽는다.
- 오디오 안정성: 외부 MP4 오디오는 `[0:a]atrim,setpts`로 같은 입력에서 처리한다. 시스템 녹화 오디오 WAV 경로와 섞지 않는다.
- 미리보기 안정성: 외부 MP4도 기존 미리보기 MP4 생성 경로를 사용한다.
- 성능: 1차 구현은 정확성과 단순성을 위해 MP4 저장 시 재인코딩한다. stream copy fast path는 키프레임 컷 제약 때문에 이번 범위에서 제외한다.

## Reference Links

- FFmpeg command documentation: https://ffmpeg.org/ffmpeg.html
- FFmpeg filters documentation: https://ffmpeg.org/ffmpeg-filters.html
- FFmpeg codecs documentation: https://ffmpeg.org/ffmpeg-codecs.html

## Self-Review

- Spec coverage: 외부 MP4 열기, 메타데이터 읽기, 기존 저장창 재사용, MP4/GIF 저장, 원본 보존, 오디오 유지, 테스트, 빌드, 패키징이 각 Task에 배정되어 있다.
- Placeholder scan: 계획서에는 미완성 지시나 빈 구현 안내가 없다.
- Type consistency: `VideoEditSource`, `FfmpegMediaMetadata`, `FfmpegMediaMetadataParser`, `FfmpegMediaMetadataProbe`, `BuildMp4FromMediaInputArgs`, `PrepareVideoEditSaveAsync`, `SaveVideoEditSourceAsync` 이름이 전체 Task에서 일관된다.
- Scope check: 1차 범위는 MP4 파일 기반 편집으로 제한되어 있고, stream copy, 다중 트랙, 비-MP4 컨테이너는 명시적으로 제외되어 있다.
