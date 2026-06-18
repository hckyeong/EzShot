# Capture Overlay Snapshot Restore Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 영역 캡처와 영역 녹화의 영역 선택 화면을 스냅샷 기반 오버레이로 되돌리되, EzShot 메인창 잔상이 스냅샷에 포함되지 않도록 메인창 숨김 완료 이후에만 스냅샷을 생성한다.

**Architecture:** `AreaSelectionService`가 메인창 숨김, 숨김 상태 확인, DWM flush를 완료한 뒤 `CaptureOverlayWindow`를 생성한다. `CaptureOverlayWindow`는 생성 시점의 전체 화면 스냅샷을 `DesktopSnapshotImage`에 표시하고, 그 위에 흰색 반투명 마스크와 십자선, 선택 사각형을 렌더링한다. WinUI 최상위 창의 투명 배경에 의존하지 않으며, `WS_EX_LAYERED` 기반 전체 창 투명 처리는 제거한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, Win32 window style APIs, xUnit, XML-based XAML regression tests

---

## 원인 요약

최근 변경에서 `DesktopSnapshotImage`와 스냅샷 로딩 코드를 제거하고 XAML `Transparent`와 `WS_EX_LAYERED`에 의존했다. 그러나 WinUI 3 최상위 창의 XAML `Transparent`는 데스크톱까지 안정적으로 투과되는 투명이 아니며, `SetLayeredWindowAttributes(..., 255, LWA_ALPHA)`는 Microsoft 문서 기준 창 전체를 불투명하게 만든다. 그래서 선택 영역 내부에는 실제 화면이 아니라 검정 창 표면이 보이고, 바깥 영역은 그 검정 표면 위에 흰색 반투명 마스크가 올라가 회색으로 보인다.

제품 구조상 영역 선택 UI는 스냅샷 기반이 적합하다. 단, 이전 잔상 문제의 원인은 스냅샷 방식 자체가 아니라 메인창이 완전히 숨겨지기 전 스냅샷을 찍은 타이밍이다. 따라서 스냅샷은 복구하고, `AreaSelectionService`의 `Hide -> WaitForWindowToBecomeHiddenAsync -> DwmFlush -> new CaptureOverlayWindow` 순서는 유지한다.

## 참고 문서

- Microsoft Learn `SetLayeredWindowAttributes`: `bAlpha`가 255이면 layered window가 불투명이다.
- Microsoft Learn `SetWindowRgn`: 창 region 밖 영역은 시스템이 표시하지 않는다. 이 방식은 녹화 중 테두리 표시에는 맞지만, 영역 선택 중 전체 화면 마스크와 십자선 UI에는 불필요하게 복잡하다.
- Microsoft Learn `SetWindowLongPtrW`: 확장 스타일 변경은 `SetWindowPos` 전까지 캐시될 수 있다. 이번 복구에서는 캡처 선택 오버레이의 `WS_EX_LAYERED` 변경 자체를 제거한다.

## 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs` - 스냅샷 기반 오버레이를 요구하는 회귀 테스트로 갱신한다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml` - `DesktopSnapshotImage`를 다시 배경으로 추가하고 입력 캔버스 배경을 `Transparent`로 되돌린다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs` - 전체 화면 스냅샷 캡처와 이미지 로딩을 복구하고, layered window 투명 처리 코드를 제거한다.
- Keep: `src/EzShot.App/Services/AreaSelectionService.cs` - 메인창 숨김 완료 대기와 `DwmFlush()` 순서를 유지한다. 실패 시 오버레이를 만들지 않는 timeout 처리는 유지한다.

## Task 1: 스냅샷 기반 오버레이 요구사항을 테스트로 복구

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [ ] **Step 1: 스냅샷 배경 이미지 테스트를 복구한다**

`CaptureOverlayWindow_Does_Not_Render_Desktop_Snapshot_Behind_Overlay` 테스트를 아래 코드로 교체한다.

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
    Assert.Equal("False", (string?)firstChild.Attribute("IsHitTestVisible"));
}
```

- [ ] **Step 2: 스냅샷 캡처와 이미지 로딩 테스트를 복구한다**

`CaptureOverlayWindow_Does_Not_Capture_Fullscreen_For_Selection_Background` 테스트를 아래 코드로 교체한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Loads_Desktop_Snapshot_After_Service_Hides_Main_Window()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

    Assert.Contains("CaptureFullScreenPng", code);
    Assert.Contains("LoadDesktopSnapshotAsync", code);
    Assert.Contains("DesktopSnapshotImage.Source", code);
    Assert.Contains("BitmapImage", code);
    Assert.Contains("InMemoryRandomAccessStream", code);
    Assert.Contains("DataWriter", code);
}
```

- [ ] **Step 3: 메인창 숨김 후 오버레이 생성 순서 테스트를 안전하게 유지한다**

`AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay` 테스트의 순서 검증을 아래처럼 변경한다.

```csharp
var hideIndex = normalizedCode.IndexOf("await HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);", StringComparison.Ordinal);
var overlayIndex = normalizedCode.IndexOf("new CaptureOverlayWindow(initialRect);", StringComparison.Ordinal);

Assert.True(hideIndex >= 0);
Assert.True(overlayIndex >= 0);
Assert.True(hideIndex < overlayIndex);
```

- [ ] **Step 4: 선택 오버레이 layered 투명 처리 금지 테스트를 유지한다**

`CaptureOverlayWindow_Avoids_Layered_Transparency_For_Snapshot_Surface` 테스트를 추가한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Avoids_Layered_Transparency_For_Snapshot_Surface()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

    Assert.Contains("WsExToolWindow", code);
    Assert.DoesNotContain("WsExLayered", code);
    Assert.DoesNotContain("WsExTransparent", code);
    Assert.DoesNotContain("SetLayeredWindowAttributes", code);
    Assert.DoesNotContain("LwaAlpha", code);
    Assert.DoesNotContain("LayeredWindowOpaqueAlpha", code);
    Assert.DoesNotContain("ApplyLayeredTransparency", code);
}
```

- [ ] **Step 4: live transparent window 관련 테스트를 제거한다**

아래 두 테스트 전체를 삭제한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Uses_Live_Transparent_Input_Surface()
{
    ...
}

[Fact]
public void CaptureOverlayWindow_Uses_Layered_Window_For_Live_Transparent_Surface()
{
    ...
}
```

- [ ] **Step 5: layered frame refresh 테스트를 제거한다**

아래 테스트 전체를 삭제한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Validates_Layered_Window_Frame_Refresh()
{
    ...
}
```

- [ ] **Step 6: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureOverlayWindowVisualTests
```

Expected: 스냅샷 이미지, `CaptureFullScreenPng`, `LoadDesktopSnapshotAsync`, `DesktopSnapshotImage.Source`가 아직 복구되지 않았기 때문에 `CaptureOverlayWindow_Renders_Desktop_Snapshot_Behind_Overlay`와 `CaptureOverlayWindow_Loads_Desktop_Snapshot_After_Service_Hides_Main_Window`가 실패한다.

## Task 2: XAML 스냅샷 배경 복구

**Files:**
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml`

- [ ] **Step 1: `Grid`의 첫 자식으로 스냅샷 이미지를 추가한다**

`<Grid>` 바로 아래에 아래 코드를 추가한다.

```xml
<Image
    x:Name="DesktopSnapshotImage"
    IsHitTestVisible="False"
    Stretch="Fill" />
```

- [ ] **Step 2: 입력 캔버스 배경을 투명으로 되돌린다**

`OverlayCanvas`의 `Background`를 아래처럼 변경한다.

```xml
<Canvas
    x:Name="OverlayCanvas"
    Background="Transparent">
```

- [ ] **Step 3: XAML 관련 테스트만 GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Renders_Desktop_Snapshot_Behind_Overlay|CaptureOverlayWindow_Draws_White_Mask_Outside_Selected_Region|CaptureOverlayWindow_Keeps_Selected_Region_Uncovered|CaptureOverlayWindow_Shows_Crosshair_Guides"
```

Expected: XAML 구조 테스트는 통과한다. 코드 비하인드 스냅샷 로딩 테스트는 아직 실패할 수 있다.

## Task 3: 코드 비하인드 스냅샷 로딩 복구와 layered 투명 처리 제거

**Files:**
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`

- [ ] **Step 1: 스냅샷 로딩에 필요한 using을 추가한다**

파일 상단 using 목록에 아래 using을 추가한다.

```csharp
using EzShot.App.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
```

- [ ] **Step 2: layered window 전용 상수를 제거한다**

아래 상수들을 삭제한다.

```csharp
private const byte LayeredWindowOpaqueAlpha = 255;
private const uint LwaAlpha = 0x00000002;
private const nint WsExLayered = 0x00080000;
```

- [ ] **Step 3: 스냅샷 필드를 추가한다**

`_crossCursor` 필드 아래에 아래 필드를 추가한다.

```csharp
private readonly byte[] _desktopSnapshotPng;
```

- [ ] **Step 4: 생성자에서 스냅샷을 캡처한다**

생성자에서 `_crossCursor` 설정 직후 아래 줄을 추가한다. 이 생성자는 `AreaSelectionService`가 메인창을 숨긴 뒤 호출해야 한다.

```csharp
_desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureFullScreenPng();
```

- [ ] **Step 5: 창 스타일 설정에서 layered 처리를 제거한다**

`ConfigureWindow`의 스타일 설정을 아래처럼 변경한다.

```csharp
SetExtendedWindowStyle(_hwnd, GetExtendedWindowStyle(_hwnd) | WsExToolWindow);
SetWindowPos(
    _hwnd,
    nint.Zero,
    0,
    0,
    0,
    0,
    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
```

- [ ] **Step 6: loaded 시점에 스냅샷 이미지를 로드한다**

`OverlayPage_Loaded` 첫 줄에 아래 호출을 추가한다.

```csharp
_ = LoadDesktopSnapshotAsync();
```

- [ ] **Step 7: 스냅샷 로딩 메서드를 복구한다**

`UpdateOverlayMask` 메서드 앞에 아래 메서드를 추가한다.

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

- [ ] **Step 8: layered 전용 메서드와 P/Invoke를 제거한다**

아래 메서드를 삭제한다.

```csharp
private void RefreshWindowFrame()
{
    ...
}

private void ApplyLayeredTransparency()
{
    ...
}
```

아래 P/Invoke도 삭제한다.

```csharp
[DllImport("user32.dll", SetLastError = true)]
private static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);
```

- [ ] **Step 9: 코드 비하인드 테스트 GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureOverlayWindowVisualTests
```

Expected: `CaptureOverlayWindowVisualTests`가 모두 통과한다.

## Task 4: 통합 검증과 리뷰

**Files:**
- Verify only

- [ ] **Step 1: 오버레이 관련 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindowVisualTests|RecordingOverlayWindowVisualTests"
```

Expected: 오버레이 관련 테스트가 모두 통과한다.

- [ ] **Step 2: 전체 Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 전체 테스트가 모두 통과한다.

- [ ] **Step 3: 솔루션 빌드 실행**

Run:

```powershell
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: 경고 0개, 오류 0개로 빌드가 통과한다. 샌드박스가 Windows SDK AppData 경로 접근을 막으면 같은 명령을 샌드박스 밖에서 재실행한다.

- [ ] **Step 4: 수동 확인 항목**

Visual Studio에서 앱을 실행하고 아래를 확인한다.

1. `녹화` 탭에서 영역 녹화를 누른다.
2. 영역 선택 화면이 뜰 때 EzShot 메인창 잔상이 배경에 고정되지 않는다.
3. 영역 선택 화면이 검정/회색 단색 배경으로 보이지 않고, 실제 화면 스냅샷이 보인다.
4. 선택 영역 내부는 스냅샷 화면이 그대로 보이고, 바깥은 흰색 반투명 마스크로 보인다.
5. 선택 완료 후 빨간 녹화 테두리가 유지되고, 녹화 중 테두리 동작은 기존과 동일하다.
6. `캡처` 탭의 직접 지정/영역 캡처도 같은 선택 UI로 동작한다.

Expected: 스냅샷 기반 선택 UI가 복구되고, 이전 메인창 잔상 문제는 재발하지 않는다.

## 자체 검토

- 요구사항 반영: 사용자가 요청한 스냅샷 기반 복구를 반영한다.
- 이전 실패 방지: 메인창 숨김 완료 이후 오버레이 생성 순서를 테스트로 유지한다.
- 범위 제한: `RecordingOverlayWindow`는 녹화 중 테두리 표시 담당이므로 수정하지 않는다.
- 제품 방향: 영역 선택은 스냅샷 기반, 녹화 중 표시 테두리는 region 기반이라는 역할 분리를 유지한다.
