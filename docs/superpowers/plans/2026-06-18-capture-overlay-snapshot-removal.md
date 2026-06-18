# Capture Overlay Snapshot Removal Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 영역 캡처와 영역 녹화의 영역 선택 오버레이에서 전체 화면 스냅샷 배경을 제거해, EzShot 메인 창 잔상이 오버레이 배경에 고정되는 문제를 없앤다.

**Architecture:** `CaptureOverlayWindow`는 더 이상 `CaptureFullScreenPng()`로 찍은 정지 이미지를 배경으로 사용하지 않는다. 대신 실제 화면 위에 뜨는 라이브 투명 입력 오버레이로 동작하며, XAML은 십자선, 선택 사각형, 선택 영역 바깥의 흰색 반투명 마스크만 렌더링한다. `AreaSelectionService`는 메인 창 숨김 완료를 기다리는 역할만 유지하고, 스냅샷 타이밍을 보정하기 위한 고정 대기시간에는 의존하지 않는다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK 1.8, Win32 window style APIs, xUnit, XML-based XAML regression tests

---

## 배경과 원인

현재 `CaptureOverlayWindow`는 생성자에서 `AppServices.ScreenshotCapture.CaptureFullScreenPng()`를 호출한 뒤, 결과 이미지를 `DesktopSnapshotImage`에 넣어 오버레이 배경으로 사용한다. 영역 녹화 버튼을 누른 직후 `RecordingPage`의 상태 텍스트와 버튼 상태가 갱신되고, 메인 창이 숨겨지는 타이밍에 전체 화면 스냅샷이 찍히면 EzShot 녹화 화면의 마지막 프레임이 PNG 안에 포함된다. 이후 오버레이가 정상적으로 떠도 배경 이미지 자체에 잔상이 박혀 있으므로 사용자가 계속 잔상을 보게 된다.

수정 원칙은 다음과 같다.

- 대기시간을 늘려 타이밍을 맞추지 않는다.
- `CaptureOverlayWindow`에서 전체 화면 스냅샷 배경을 완전히 제거한다.
- 영역 선택 UI는 실제 화면 위에 얹히는 라이브 오버레이로만 구성한다.
- 캡처 결과를 만드는 `CapturePage.CaptureAndStoreAsync()`의 실제 영역 캡처는 그대로 둔다.
- 녹화 중 빨간 사각형을 표시하는 `RecordingOverlayWindow`는 이번 문제의 원인이 아니므로 변경하지 않는다.

## 파일 구조

- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml` - `DesktopSnapshotImage`를 제거하고 라이브 투명 입력 표면과 마스크만 남긴다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs` - 전체 화면 스냅샷 캡처, PNG 로딩, `DesktopSnapshotImage.Source` 설정 코드를 제거한다.
- Modify: `src/EzShot.App/Services/AreaSelectionService.cs` - 스냅샷 보정을 위한 `await Task.Delay(120);` 의존을 제거한다.
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs` - 기존 스냅샷 배경 기대 테스트를 제거하고, 스냅샷 미사용 회귀 테스트를 추가한다.

## 참고 문서

- Microsoft Learn `SetLayeredWindowAttributes`: layered window의 불투명도와 투명 색상 키를 설정할 수 있다. 이 계획의 기본 구현은 XAML 라이브 오버레이만 사용하되, 실제 투명 표면 검증에서 문제가 확인되면 이 API를 검토한다.
- Microsoft Learn `Extended Window Styles`: `WS_EX_LAYERED`, `WS_EX_TOOLWINDOW`, `WS_EX_TRANSPARENT`의 의미를 확인했다. 이번 계획에서는 마우스 입력을 받아야 하므로 `WS_EX_TRANSPARENT`는 사용하지 않는다.
- Microsoft Learn `SetWindowLongPtrW`: 확장 윈도우 스타일 변경은 `SetWindowPos` 호출 전까지 반영되지 않을 수 있다.

## Task 1: 스냅샷 배경 제거 요구를 테스트로 고정

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [ ] **Step 1: 기존 스냅샷 기대 테스트 제거**

`tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`에서 아래 두 테스트를 삭제한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Renders_Desktop_Snapshot_Behind_Overlay()
{
    var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
    XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    var grid = xaml
        .Descendants(presentation + "Grid")
        .Single();
    var firstChild = grid
        .Elements()
        .First();

    Assert.Equal(presentation + "Image", firstChild.Name);
    Assert.Equal("DesktopSnapshotImage", (string?)firstChild.Attribute(xamlNamespace + "Name"));
    Assert.Equal("Fill", (string?)firstChild.Attribute("Stretch"));
}

[Fact]
public void CaptureOverlayWindow_Loads_Desktop_Snapshot_Image_Source()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

    Assert.Contains("CaptureFullScreenPng", code);
    Assert.Contains("DesktopSnapshotImage.Source", code);
}
```

- [ ] **Step 2: 스냅샷 배경 미사용 테스트 추가**

같은 파일의 `CaptureOverlayWindow_Draws_White_Mask_Outside_Selected_Region` 테스트 아래에 아래 테스트를 추가한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Does_Not_Render_Desktop_Snapshot_Behind_Overlay()
{
    var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
    XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    Assert.DoesNotContain(
        xaml.Descendants(presentation + "Image"),
        element => (string?)element.Attribute(xamlNamespace + "Name") == "DesktopSnapshotImage");

    var grid = xaml
        .Descendants(presentation + "Grid")
        .Single();
    var firstChild = grid
        .Elements()
        .First();

    Assert.Equal(presentation + "Canvas", firstChild.Name);
    Assert.Equal("OverlayCanvas", (string?)firstChild.Attribute(xamlNamespace + "Name"));
}

[Fact]
public void CaptureOverlayWindow_Does_Not_Capture_Fullscreen_For_Selection_Background()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

    Assert.DoesNotContain("CaptureFullScreenPng", code);
    Assert.DoesNotContain("DesktopSnapshotImage", code);
    Assert.DoesNotContain("LoadDesktopSnapshotAsync", code);
    Assert.DoesNotContain("BitmapImage", code);
    Assert.DoesNotContain("InMemoryRandomAccessStream", code);
    Assert.DoesNotContain("DataWriter", code);
}
```

- [ ] **Step 3: 라이브 입력 표면 테스트 추가**

같은 파일의 `CaptureOverlayWindow_Does_Not_Draw_Dim_Background` 테스트 아래에 아래 테스트를 추가한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Uses_Live_Transparent_Input_Surface()
{
    var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
    XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    var overlayCanvas = xaml
        .Descendants(presentation + "Canvas")
        .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "OverlayCanvas");

    Assert.Equal("#01FFFFFF", (string?)overlayCanvas.Attribute("Background"));
}
```

- [ ] **Step 4: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureOverlayWindowVisualTests
```

Expected: 새 테스트 중 `CaptureOverlayWindow_Does_Not_Render_Desktop_Snapshot_Behind_Overlay`, `CaptureOverlayWindow_Does_Not_Capture_Fullscreen_For_Selection_Background`, `CaptureOverlayWindow_Uses_Live_Transparent_Input_Surface`가 실패한다.

## Task 2: XAML에서 스냅샷 이미지 배경 제거

**Files:**
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml`

- [ ] **Step 1: 오버레이 XAML 전체 교체**

`src/EzShot.App/Overlays/CaptureOverlayWindow.xaml` 전체 내용을 아래로 교체한다.

```xml
<?xml version="1.0" encoding="utf-8" ?>
<Window
    x:Class="EzShot.App.Overlays.CaptureOverlayWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="EzShot 영역 선택">
    <Page
        x:Name="OverlayPage"
        Background="Transparent"
        FontFamily="{StaticResource AppFontFamily}"
        IsTabStop="True"
        KeyDown="OverlayPage_KeyDown"
        PointerCanceled="OverlayPage_PointerCanceled"
        PointerCaptureLost="OverlayPage_PointerCaptureLost"
        PointerEntered="OverlayPage_PointerEntered"
        PointerExited="OverlayPage_PointerExited"
        PointerMoved="OverlayPage_PointerMoved"
        PointerPressed="OverlayPage_PointerPressed"
        PointerReleased="OverlayPage_PointerReleased"
        UseSystemFocusVisuals="False">
        <Grid>
            <Canvas
                x:Name="OverlayCanvas"
                Background="#01FFFFFF">
                <Rectangle
                    x:Name="TopMaskRectangle"
                    Fill="#38FFFFFF"
                    IsHitTestVisible="False" />
                <Rectangle
                    x:Name="LeftMaskRectangle"
                    Fill="#38FFFFFF"
                    IsHitTestVisible="False" />
                <Rectangle
                    x:Name="RightMaskRectangle"
                    Fill="#38FFFFFF"
                    IsHitTestVisible="False" />
                <Rectangle
                    x:Name="BottomMaskRectangle"
                    Fill="#38FFFFFF"
                    IsHitTestVisible="False" />
                <Rectangle
                    x:Name="SelectionRectangle"
                    Fill="Transparent"
                    Stroke="#2D8CFF"
                    StrokeThickness="2"
                    Visibility="Collapsed" />
                <Line
                    x:Name="HorizontalCrosshairLine"
                    IsHitTestVisible="False"
                    Stroke="#75E7F8"
                    StrokeThickness="1"
                    Visibility="Collapsed" />
                <Line
                    x:Name="VerticalCrosshairLine"
                    IsHitTestVisible="False"
                    Stroke="#75E7F8"
                    StrokeThickness="1"
                    Visibility="Collapsed" />
            </Canvas>
        </Grid>
    </Page>
</Window>
```

- [ ] **Step 2: XAML 테스트만 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Does_Not_Render_Desktop_Snapshot_Behind_Overlay|CaptureOverlayWindow_Uses_Live_Transparent_Input_Surface|CaptureOverlayWindow_Draws_White_Mask_Outside_Selected_Region"
```

Expected: XAML 구조 관련 테스트가 통과한다. 코드 비하인드의 스냅샷 제거 테스트는 아직 실패한다.

## Task 3: 코드 비하인드에서 스냅샷 캡처와 이미지 로딩 제거

**Files:**
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`

- [ ] **Step 1: 사용하지 않을 using 제거**

아래 using을 삭제한다.

```csharp
using EzShot.App.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
```

- [ ] **Step 2: 스냅샷 필드 제거**

아래 필드를 삭제한다.

```csharp
private readonly byte[] _desktopSnapshotPng;
```

- [ ] **Step 3: 생성자에서 전체 화면 캡처 제거**

생성자에서 아래 줄을 삭제한다.

```csharp
_desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureFullScreenPng();
```

생성자에서 `_crossCursor` 설정 다음 흐름은 아래 형태가 되어야 한다.

```csharp
_hwnd = WindowNative.GetWindowHandle(this);
_crossCursor = LoadCursor(nint.Zero, (nint)IdcCross);
_subclassProc = CaptureOverlaySubclassProc;
_overlayBounds = GetVirtualScreenBounds();
```

- [ ] **Step 4: Loaded 핸들러에서 스냅샷 로딩 제거**

`OverlayPage_Loaded` 메서드에서 아래 줄을 삭제한다.

```csharp
_ = LoadDesktopSnapshotAsync();
```

수정 후 메서드는 아래와 같아야 한다.

```csharp
private void OverlayPage_Loaded(object sender, RoutedEventArgs e)
{
    UpdateOverlayMask(_selectedRect);
    ShowSelectedRect();
    _ = OverlayPage.Focus(FocusState.Programmatic);
}
```

- [ ] **Step 5: 스냅샷 로딩 메서드 삭제**

아래 메서드 전체를 삭제한다.

```csharp
private async Task LoadDesktopSnapshotAsync()
{
    using var stream = new InMemoryRandomAccessStream();
    using var writer = new DataWriter(stream);
    writer.WriteBytes(_desktopSnapshotPng);
    await writer.StoreAsync();
    await writer.FlushAsync();
    writer.DetachStream();
    stream.Seek(0);

    var bitmap = new BitmapImage();
    await bitmap.SetSourceAsync(stream);
    DesktopSnapshotImage.Source = bitmap;
}
```

- [ ] **Step 6: 코드 비하인드 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Does_Not_Capture_Fullscreen_For_Selection_Background|CaptureOverlayWindowVisualTests"
```

Expected: `CaptureOverlayWindowVisualTests`가 모두 통과한다.

## Task 4: 영역 선택 서비스에서 스냅샷 보정용 고정 대기 제거

**Files:**
- Modify: `src/EzShot.App/Services/AreaSelectionService.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [ ] **Step 1: 고정 대기 미사용 테스트 추가**

`tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`의 `AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay` 테스트 아래에 아래 테스트를 추가한다.

```csharp
[Fact]
public void AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay()
{
    var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

    Assert.DoesNotContain("await Task.Delay(120);", code);
    Assert.Contains("WaitForWindowToBecomeHiddenAsync", code);
    Assert.Contains("FlushDesktopComposition();", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay
```

Expected: 현재 `await Task.Delay(120);`가 남아 있으므로 실패한다.

- [ ] **Step 3: 고정 대기 제거**

`src/EzShot.App/Services/AreaSelectionService.cs`에서 아래 줄만 삭제한다.

```csharp
await Task.Delay(120);
```

수정 후 `HideMainWindowForAreaSelectionAsync` 메서드는 아래와 같아야 한다.

```csharp
public static async Task HideMainWindowForAreaSelectionAsync(Window? mainWindow)
{
    if (mainWindow is null)
    {
        return;
    }

    mainWindow.AppWindow.Hide();
    await WaitForWindowToBecomeHiddenAsync(mainWindow);
    FlushDesktopComposition();
}
```

- [ ] **Step 4: 기존 순서 테스트 갱신**

같은 테스트 파일의 `AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay`에서 아래 줄을 삭제한다.

```csharp
Assert.Contains("await Task.Delay(120);", code);
```

- [ ] **Step 5: 서비스 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay|AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay"
```

Expected: 두 테스트가 통과한다.

## Task 5: 통합 검증과 수동 확인

**Files:**
- Verify only

- [ ] **Step 1: 앱 관련 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindowVisualTests|RecordingOverlayWindowVisualTests"
```

Expected: 캡처 오버레이와 녹화 오버레이 관련 테스트가 모두 통과한다.

- [ ] **Step 2: 전체 핵심 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 전체 테스트가 통과한다.

- [ ] **Step 3: 솔루션 빌드 실행**

Run:

```powershell
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: 경고 0개, 오류 0개로 빌드가 통과한다.

- [ ] **Step 4: 영역 녹화 수동 검증**

Visual Studio 또는 빌드 산출물에서 앱을 실행한 뒤 아래 순서로 확인한다.

1. EzShot 메인 창에서 `녹화` 탭을 연다.
2. `영역 녹화`를 누른다.
3. 영역 선택 화면이 뜬 상태에서 EzShot 녹화 페이지의 텍스트나 버튼 잔상이 배경에 고정되어 보이지 않는지 확인한다.
4. 십자선이 마우스 위치를 따라 움직이는지 확인한다.
5. 선택 영역 바깥에 흰색 반투명 마스크가 보이고, 선택 영역 안쪽은 실제 화면이 보이는지 확인한다.
6. 영역을 드래그해 확정한다.
7. 녹화 중 빨간 사각형 오버레이가 기존처럼 표시되는지 확인한다.
8. `Esc`로 녹화를 중지하고 저장 흐름이 기존처럼 열리는지 확인한다.

Expected:
- 영역 선택 중 EzShot 메인 창 잔상이 오버레이 배경에 고정되지 않는다.
- 영역 선택 중 화면이 완전 블랙으로 변하지 않는다.
- 영역 녹화 시작 후 빨간 녹화 테두리는 유지된다.
- 녹화 저장 흐름은 기존과 동일하게 동작한다.

- [ ] **Step 5: 영역 캡처 수동 검증**

1. EzShot 메인 창에서 `캡처` 탭을 연다.
2. `직접 지정`을 누른다.
3. 영역 선택 화면이 뜬 상태에서 화면이 라이브로 보이는지 확인한다.
4. 드래그 중 선택 사각형, 십자선, 바깥 흰색 반투명 마스크가 보이는지 확인한다.
5. 캡처 후 클립보드 복사와 기록 표시가 기존처럼 동작하는지 확인한다.

Expected:
- 기존 캡처 직접 지정 UX가 유지된다.
- 스냅샷 제거로 인해 클립보드 복사, 기록 추가, 실제 영역 캡처가 깨지지 않는다.

- [ ] **Step 6: 커밋**

Run:

```powershell
git add src\EzShot.App\Overlays\CaptureOverlayWindow.xaml src\EzShot.App\Overlays\CaptureOverlayWindow.xaml.cs src\EzShot.App\Services\AreaSelectionService.cs tests\EzShot.Core.Tests\App\CaptureOverlayWindowVisualTests.cs
git commit -m "fix: remove snapshot background from area selection overlay"
```

Expected: 스냅샷 배경 제거 수정 커밋이 생성된다.

## 자체 검토

- 스펙의 “영역 캡처와 영역 녹화는 전체 화면 투명 오버레이 창을 사용한다” 요구에 맞게, 스냅샷 배경 이미지를 제거하는 작업을 포함했다.
- 사용자가 보고한 잔상 원인인 `CaptureFullScreenPng()` 기반 배경 이미지를 테스트와 구현 양쪽에서 제거하도록 했다.
- 대기시간 증가를 수정 전략에 포함하지 않았다.
- 녹화 중 빨간 외곽선 오버레이는 원인이 아니므로 변경하지 않도록 범위를 제한했다.
- 자동 테스트, 빌드, 영역 녹화 수동 검증, 영역 캡처 수동 검증을 별도로 명시했다.
