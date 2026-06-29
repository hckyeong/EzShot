# Capture Selection Clamp Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 영역 선택 중 포인터가 가상 화면 끝 밖으로 나가도 최종 `SelectedRect`가 스냅샷 범위를 벗어나지 않게 해서 `캡처 영역이 스냅샷 범위를 벗어났습니다.` 실패를 방지한다.

**Architecture:** `ScreenRect`에 기존 단위영역 후보와 영역 선택 오버레이가 공유할 수 있는 경계 클리핑 함수를 추가한다. `CaptureOverlayWindow`는 초기 재사용 영역, 드래그 포인터 좌표, 선택 완료 직전 사각형을 모두 `_snapshotBounds` 안으로 정규화한 뒤 `CaptureSelectionResult`를 만든다. 스냅샷 기반 오버레이와 캡처/녹화 엔진 구조는 변경하지 않는다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, xUnit, 기존 문자열 기반 WinUI 회귀 테스트

---

## 원인 요약

`CaptureOverlayWindow`는 드래그 중 `OverlayPage.CapturePointer(e.Pointer)`를 사용하므로 포인터가 오버레이 바깥으로 나가도 move/release 이벤트를 계속 받는다. 현재 `ToScreenPoint()`는 그 좌표를 그대로 화면 좌표로 변환하고, `SelectionSession`은 시작점과 끝점만으로 `ScreenRect`를 만든다. 표시용 마스크와 십자선은 clamp되어 보이지만, 실제 `SelectedRect`는 `_snapshotBounds`보다 커질 수 있다.

`CapturePage`는 선택 결과의 `SelectedRect`를 `ScreenshotCaptureService.CropRegionFromSnapshotPng()`에 전달한다. 이 메서드는 `cropX + rect.Width > snapshotBounds.Width` 또는 `cropY + rect.Height > snapshotBounds.Height`이면 예외를 던진다. 따라서 선택 좌표가 화면 밖으로 1픽셀이라도 나가면 저장 직전 크롭 단계에서 실패한다.

## 파일 구조

- Modify: `src/EzShot.Core/Capture/ScreenRect.cs` - 사각형과 경계의 교집합을 구하는 `ClipTo` 함수를 추가한다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs` - 초기 영역, 포인터 좌표, 선택 완료 사각형을 `_snapshotBounds` 내부로 정규화한다.
- Modify: `tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs` - 부분/완전 범위 이탈 클리핑 테스트를 추가한다.
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs` - 오버레이가 선택 좌표를 스냅샷 범위로 clamp/clip하는 구조를 회귀 테스트로 고정한다.

## 비범위

- `ScreenshotCaptureService.CropRegionFromSnapshotPng()`의 방어 검증은 유지한다.
- 캡처 방식, 스냅샷 생성 타이밍, 메인 창 숨김/DWM 안정화 흐름은 변경하지 않는다.
- 단위영역 선택, 녹화 오버레이, 이미지 편집, 설치/배포 스크립트는 수정하지 않는다.
- 현재 작업 트리에 사용자/이전 작업 변경이 많으므로 이번 계획에서는 git commit/stage를 수행하지 않는다.

## Task 1: `ScreenRect` 클리핑 동작을 테스트로 고정

**Files:**
- Modify: `tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs`
- Modify: `src/EzShot.Core/Capture/ScreenRect.cs`

- [x] **Step 1: RED 테스트 추가**

`tests/EzShot.Core.Tests/Capture/ScreenRectTests.cs`에 아래 테스트를 추가한다.

```csharp
[Fact]
public void ClipTo_Returns_Intersection_When_Rectangle_Partially_Exceeds_Bounds()
{
    var rect = new ScreenRect(-20, 10, 100, 120);
    var bounds = new ScreenRect(0, 0, 500, 400);

    var clipped = rect.ClipTo(bounds);

    Assert.Equal(new ScreenRect(0, 10, 80, 120), clipped);
}

[Fact]
public void ClipTo_Returns_Zero_Size_When_Rectangle_Is_Outside_Bounds()
{
    var rect = new ScreenRect(600, 10, 100, 120);
    var bounds = new ScreenRect(0, 0, 500, 400);

    var clipped = rect.ClipTo(bounds);

    Assert.Equal(new ScreenRect(500, 10, 0, 120), clipped);
}
```

- [x] **Step 2: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ScreenRectTests
```

Expected: `ScreenRect`에 `ClipTo`가 없어 컴파일 실패한다.

- [x] **Step 3: 최소 구현 추가**

`src/EzShot.Core/Capture/ScreenRect.cs`를 아래 구조로 확장한다.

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

    public ScreenRect ClipTo(ScreenRect bounds)
    {
        var left = Math.Clamp(X, bounds.X, bounds.X + bounds.Width);
        var top = Math.Clamp(Y, bounds.Y, bounds.Y + bounds.Height);
        var right = Math.Clamp(X + Width, bounds.X, bounds.X + bounds.Width);
        var bottom = Math.Clamp(Y + Height, bounds.Y, bounds.Y + bounds.Height);

        return new ScreenRect(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top));
    }

    public bool IsTooSmall(int minimumPixels)
    {
        return Width < minimumPixels || Height < minimumPixels;
    }
}
```

- [x] **Step 4: GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ScreenRectTests
```

Expected: `ScreenRectTests`가 통과한다.

## Task 2: 영역 선택 결과를 스냅샷 범위 안으로 정규화

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`

- [x] **Step 1: RED 회귀 테스트 추가**

`tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`에 아래 테스트를 추가한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Clamps_Selection_Coordinates_To_Snapshot_Bounds()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
    var constructor = ExtractMethod(code, "public CaptureOverlayWindow");
    var toScreenPointMethod = ExtractMethod(code, "private ScreenPoint ToScreenPoint");
    var completeSelectionMethod = ExtractMethod(code, "private void CompleteSelection");

    Assert.Contains("rect.ClipTo(_snapshotBounds)", constructor);
    Assert.Contains("Math.Clamp", toScreenPointMethod);
    Assert.Contains("_snapshotBounds.X + _snapshotBounds.Width", toScreenPointMethod);
    Assert.Contains("_snapshotBounds.Y + _snapshotBounds.Height", toScreenPointMethod);
    Assert.Contains("selectedRect.ClipTo(_snapshotBounds)", completeSelectionMethod);
    Assert.Contains("clippedRect.IsTooSmall(MinimumSelectionPixels)", completeSelectionMethod);
}
```

- [x] **Step 2: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Clamps_Selection_Coordinates_To_Snapshot_Bounds"
```

Expected: `ClipTo(_snapshotBounds)`와 `Math.Clamp` 구조가 아직 없어 실패한다.

- [x] **Step 3: 생성자 초기 영역 정규화**

`src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs` 생성자에서 `_snapshotBounds`와 `_desktopSnapshotPng`를 만든 뒤 초기 영역을 clip한다.

```csharp
_snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();
_desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(_snapshotBounds);

if (initialRect is { } rect)
{
    var clippedRect = rect.ClipTo(_snapshotBounds);
    if (!clippedRect.IsTooSmall(MinimumSelectionPixels))
    {
        _selectedRect = clippedRect;
    }
}
```

- [x] **Step 4: 포인터 좌표 clamp**

`ToScreenPoint`를 아래처럼 변경한다.

```csharp
private ScreenPoint ToScreenPoint(Point position)
{
    var scale = GetRasterizationScale();
    var x = _overlayBounds.X + (int)Math.Round(position.X * scale);
    var y = _overlayBounds.Y + (int)Math.Round(position.Y * scale);

    return new ScreenPoint(
        Math.Clamp(x, _snapshotBounds.X, _snapshotBounds.X + _snapshotBounds.Width),
        Math.Clamp(y, _snapshotBounds.Y, _snapshotBounds.Y + _snapshotBounds.Height));
}
```

- [x] **Step 5: 완료 직전 사각형 clip**

`CompleteSelection`을 아래처럼 변경한다.

```csharp
private void CompleteSelection(ScreenRect? rect)
{
    if (rect is not { } selectedRect)
    {
        _completion.TrySetResult(null);
        Close();
        return;
    }

    var clippedRect = selectedRect.ClipTo(_snapshotBounds);
    _completion.TrySetResult(clippedRect.IsTooSmall(MinimumSelectionPixels)
        ? null
        : new CaptureSelectionResult(clippedRect, _snapshotBounds, _desktopSnapshotPng));
    Close();
}
```

- [x] **Step 6: GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Clamps_Selection_Coordinates_To_Snapshot_Bounds|ScreenRectTests"
```

Expected: 새 회귀 테스트와 `ScreenRectTests`가 통과한다.

## Task 3: 회귀 테스트, 리뷰, 빌드 검증

**Files:**
- Verify only

- [x] **Step 1: 영역 선택 관련 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ScreenRectTests|SelectionSessionTests|CaptureOverlayWindowVisualTests|CaptureHistoryDialogLayoutTests"
```

Expected: 선택 좌표, 선택 세션, 오버레이, 스냅샷 크롭 연결 테스트가 통과한다.

- [x] **Step 2: 전체 Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 전체 Core 테스트가 통과한다.

- [x] **Step 3: Infrastructure 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 전체 Infrastructure 테스트가 통과한다.

- [x] **Step 4: 앱 빌드 실행**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected: 앱 프로젝트 빌드가 통과한다.

- [x] **Step 5: 리뷰**

서브에이전트 리뷰는 아래를 확인한다.

- 선택 좌표가 `_snapshotBounds`의 오른쪽/아래 끝을 넘지 않는다.
- 오른쪽/아래 끝은 `X + Width`, `Y + Height`까지 허용되어 전체 화면 선택이 1픽셀 줄어들지 않는다.
- `CropRegionFromSnapshotPng`의 방어 검증을 약화하지 않았다.
- 요청 범위 밖 파일을 수정하지 않았다.

## 수동 확인 항목

1. 앱을 실행한다.
2. `캡처` 탭에서 `직접 지정`을 누른다.
3. 화면 오른쪽 끝 또는 아래 끝 밖으로 마우스를 밀어 드래그한 뒤 놓는다.
4. `캡처에 실패했습니다. 캡처 영역이 스냅샷 범위를 벗어났습니다.`가 뜨지 않는지 확인한다.
5. 캡처 결과가 클립보드/기록에 추가되는지 확인한다.
6. 같은 방식으로 `영역 캡처`를 실행해 이전 영역 재사용 초기 사각형도 정상 표시되는지 확인한다.

## 자체 검토

- 요구사항 반영: 사용자가 확인한 수정 방향인 선택 좌표 clamp를 구현한다.
- 원인 대응: 실제 저장에 사용되는 `SelectedRect` 자체가 스냅샷 범위를 벗어나지 않게 한다.
- 범위 제한: 캡처 엔진과 크롭 방어 검증은 유지한다.
- 테스트 전략: 순수 좌표 테스트와 WinUI 코드 구조 회귀 테스트를 함께 둔다.
