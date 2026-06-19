# Integrated Trim Player Controls Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 녹화 저장창의 별도 트림 바를 제거하고, 현재 플레이어 UI와 비슷한 커스텀 플레이어 컨트롤 안에 선택 구간 핸들을 통합한다.

**Architecture:** `MediaPlayerElement`는 영상 렌더링만 맡기고 기본 transport controls는 끈다. `PreviewViewport` 안에 하단 컨트롤 레이어를 직접 그려 재생 버튼, 시간 표시, 진행 바, 선택 구간, 시작/끝 트림 핸들을 함께 배치한다. 기존 `_trimRange`, `RecordingSaveSelection.TrimRange`, FFmpeg 저장 연결은 그대로 재사용한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, `MediaPlayerElement`, `MediaPlayer`, `DispatcherQueueTimer`, XAML 구조 테스트, xUnit.

---

## 파일 구조

- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
  - 기본 플레이어 컨트롤을 끄고, 미리보기 영역 안에 커스텀 컨트롤 레이어와 통합 트림 타임라인을 배치한다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 재생/일시정지 버튼, 시간 표시, 진행 표시, 트림 핸들 이동, 미리보기 seek를 연결한다.
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
  - 커스텀 플레이어 컨트롤 구조와 기존 별도 트림 바 제거를 문자열 기반 회귀 테스트로 고정한다.

---

### Task 1: 커스텀 플레이어 컨트롤 XAML 구조

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패하는 구조 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`에 다음 검증을 추가한다.

```csharp
[Fact]
public void RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

    Assert.Contains("AreTransportControlsEnabled=\"False\"", xaml);
    Assert.Contains("PreviewControlOverlay", xaml);
    Assert.Contains("PreviewPlayPauseButton", xaml);
    Assert.Contains("PreviewTimelineCanvas", xaml);
    Assert.Contains("PreviewPositionRectangle", xaml);
    Assert.Contains("TrimSelectedRangeRectangle", xaml);
    Assert.Contains("TrimStartThumb", xaml);
    Assert.Contains("TrimEndThumb", xaml);
    Assert.Contains("PreviewCurrentTimeText", xaml);
    Assert.Contains("PreviewTotalTimeText", xaml);
    Assert.DoesNotContain("TrimTimelineHost", xaml);
    Assert.DoesNotContain("TrimTimelineCanvas", xaml);
    Assert.Contains("PreviewPlayPauseButton_Click", code);
    Assert.Contains("UpdatePreviewPlaybackVisuals", code);
}
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls
```

Expected: 새 컨트롤 이름이 없어 실패한다.

- [ ] **Step 3: XAML 구조 변경**

`RecordingSaveDialog.xaml`에서 `PreviewPlayer`의 기본 컨트롤을 끈다.

```xml
AreTransportControlsEnabled="False"
```

기존 `PreviewViewport` 밖의 별도 `TrimTimelineHost` 블록을 제거하고, `PreviewViewport` 안에 다음 컨트롤 레이어를 추가한다.

```xml
<Grid
    x:Name="PreviewControlOverlay"
    Height="86"
    VerticalAlignment="Bottom"
    Background="#D9202020"
    Padding="12,8">
    <Grid.RowDefinitions>
        <RowDefinition Height="28" />
        <RowDefinition Height="*" />
    </Grid.RowDefinitions>
    <Canvas
        x:Name="PreviewTimelineCanvas"
        Height="28"
        SizeChanged="TrimTimelineCanvas_SizeChanged">
        <Rectangle
            x:Name="TrimFullRangeRectangle"
            Canvas.Left="12"
            Canvas.Top="11"
            Height="6"
            RadiusX="3"
            RadiusY="3"
            Fill="#606870" />
        <Rectangle
            x:Name="TrimSelectedRangeRectangle"
            Canvas.Top="8"
            Height="12"
            RadiusX="4"
            RadiusY="4"
            Fill="#50BDF2" />
        <Rectangle
            x:Name="PreviewPositionRectangle"
            Canvas.Top="5"
            Width="3"
            Height="18"
            Fill="White"
            RadiusX="1.5"
            RadiusY="1.5" />
        <primitives:Thumb
            x:Name="TrimStartThumb"
            Width="18"
            Height="28"
            Canvas.Top="0"
            DragDelta="TrimStartThumb_DragDelta" />
        <primitives:Thumb
            x:Name="TrimEndThumb"
            Width="18"
            Height="28"
            Canvas.Top="0"
            DragDelta="TrimEndThumb_DragDelta" />
    </Canvas>
    <Grid Grid.Row="1" ColumnSpacing="12">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="Auto" />
            <ColumnDefinition Width="Auto" />
            <ColumnDefinition Width="*" />
            <ColumnDefinition Width="Auto" />
        </Grid.ColumnDefinitions>
        <Button
            x:Name="PreviewVolumeButton"
            Width="36"
            Height="36"
            Content="🔈"
            IsEnabled="False" />
        <Button
            x:Name="PreviewPlayPauseButton"
            Grid.Column="1"
            Width="44"
            Height="36"
            Click="PreviewPlayPauseButton_Click"
            Content="▶" />
        <TextBlock
            x:Name="PreviewCurrentTimeText"
            Grid.Column="2"
            VerticalAlignment="Center"
            Foreground="White"
            Text="0:00.0" />
        <TextBlock
            x:Name="PreviewTotalTimeText"
            Grid.Column="3"
            VerticalAlignment="Center"
            Foreground="White"
            Text="0:00.0" />
    </Grid>
</Grid>
```

- [ ] **Step 4: 구조 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls
```

Expected: 새 구조 테스트가 통과한다.

---

### Task 2: 커스텀 플레이어 동작 연결

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패하는 코드 구조 테스트 작성**

`RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls`에 다음 검증을 추가한다.

```csharp
Assert.Contains("_previewPlaybackTimer", code);
Assert.Contains("PreviewPlayPauseButton_Click", code);
Assert.Contains("PreviewPlayer.MediaPlayer.Play();", code);
Assert.Contains("PreviewPlayer.MediaPlayer.Pause();", code);
Assert.Contains("PreviewPlayer.MediaPlayer.Position", code);
Assert.Contains("UpdatePreviewPlaybackVisuals", code);
Assert.Contains("PreviewPositionRectangle", code);
Assert.Contains("PreviewCurrentTimeText.Text", code);
Assert.Contains("PreviewTotalTimeText.Text", code);
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls
```

Expected: 재생 제어 코드가 없어 실패한다.

- [ ] **Step 3: 재생 상태 업데이트 구현**

`RecordingSaveDialog.xaml.cs`에 `DispatcherQueueTimer` 필드를 추가한다.

```csharp
private readonly DispatcherQueueTimer _previewPlaybackTimer;
```

생성자에서 타이머를 만든다.

```csharp
_previewPlaybackTimer = DispatcherQueue.CreateTimer();
_previewPlaybackTimer.Interval = TimeSpan.FromMilliseconds(100);
_previewPlaybackTimer.Tick += PreviewPlaybackTimer_Tick;
```

`LoadPreviewAsync()`에서 `PreviewPlayer.Source` 설정 후 타이머를 시작한다.

```csharp
_previewPlaybackTimer.Start();
UpdatePreviewPlaybackVisuals();
```

`RecordingSaveDialog_Closed()`에서 타이머를 멈춘다.

```csharp
_previewPlaybackTimer.Stop();
```

아래 메서드를 추가한다.

```csharp
private void PreviewPlayPauseButton_Click(object sender, RoutedEventArgs e)
{
    var mediaPlayer = PreviewPlayer.MediaPlayer;
    if (mediaPlayer is null)
    {
        return;
    }

    if (mediaPlayer.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
    {
        mediaPlayer.Pause();
    }
    else
    {
        mediaPlayer.Play();
    }

    UpdatePreviewPlaybackVisuals();
}

private void PreviewPlaybackTimer_Tick(DispatcherQueueTimer sender, object args)
{
    UpdatePreviewPlaybackVisuals();
}

private void UpdatePreviewPlaybackVisuals()
{
    var mediaPlayer = PreviewPlayer.MediaPlayer;
    if (mediaPlayer is null)
    {
        return;
    }

    var position = mediaPlayer.Position;
    PreviewCurrentTimeText.Text = FormatPlayerTime(position);
    PreviewTotalTimeText.Text = FormatPlayerTime(_duration);
    PreviewPlayPauseButton.Content = mediaPlayer.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing
        ? "⏸"
        : "▶";

    var timelineWidth = GetTrimTimelineWidth();
    if (timelineWidth <= 0)
    {
        return;
    }

    Canvas.SetLeft(
        PreviewPositionRectangle,
        TrimTimelineHorizontalPadding + TimeToPixels(position));
}

private static string FormatPlayerTime(TimeSpan duration)
{
    return $"{(int)duration.TotalMinutes}:{duration.Seconds:00}.{duration.Milliseconds / 100}";
}
```

- [ ] **Step 4: 트림 업데이트와 재생 표시 동기화**

`UpdateTrimRangeFromThumbs()` 마지막에 `UpdatePreviewPlaybackVisuals();`를 추가한다.

`SeekPreviewToTrimStart()`에서 position 변경 후 `UpdatePreviewPlaybackVisuals();`를 호출한다.

- [ ] **Step 5: 코드 구조 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingSaveDialog_Embeds_Trim_Timeline_In_Custom_Player_Controls
```

Expected: 커스텀 플레이어 코드 구조 테스트가 통과한다.

---

### Task 3: 전체 검증

**Files:**
- Verify only.

- [ ] **Step 1: UI 구조 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingOverlayWindowVisualTests
```

Expected: 모든 `RecordingOverlayWindowVisualTests`가 통과한다.

- [ ] **Step 2: Core 전체 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 Core 테스트가 통과한다.

- [ ] **Step 3: 앱 빌드 실행**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected: 경고 0개, 오류 0개로 빌드한다. Windows SDK AppData 접근 제한이 나면 같은 명령을 권한 상승으로 재실행한다.

- [ ] **Step 4: 상태 확인**

Run:

```powershell
git status --short
```

Expected: 구현 파일 변경만 남고, 기존 미추적 `Backup/`, `UpgradeLog.htm`는 커밋에 포함하지 않는다.

---

## Self-Review

- Spec coverage: 기본 플레이어 컨트롤을 끄고 현재 플레이어와 유사한 커스텀 컨트롤 안에 트림 선택 UI를 통합하는 요구를 Task 1과 Task 2에 반영했다.
- Placeholder scan: 실행 명령과 기대 결과를 모두 명시했고, 미정 항목은 없다.
- Type consistency: 기존 `TrimStartThumb`, `TrimEndThumb`, `_trimRange`, `SelectedTrimRange`, `UpdateTrimVisuals`, `TimeToPixels` 이름을 유지해 저장 흐름과 테스트 연결을 깨지 않게 했다.
