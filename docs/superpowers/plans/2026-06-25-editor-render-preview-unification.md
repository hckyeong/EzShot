# Editor Render Preview Unification Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 편집창에서 픽셀 지우개 모드로 진입해도 기존 사각형, 원형, 화살표의 크기와 외곽선이 튀지 않도록 확정된 편집 결과 표시 경로를 비트맵 렌더러로 통일한다.

**Architecture:** 현재 편집창은 일반 상태에서 확정 작업을 XAML 도형으로 그리고, 픽셀 지우개나 자르기 관련 상태에서는 `ImageEditRenderService.RenderPng()` 결과를 `RenderedEditPreviewImage`로 보여준다. 이 차이 때문에 모드 전환 시 XAML 렌더러와 GDI+ 렌더러의 선 기준, 안티앨리어싱 차이가 드러난다. 확정된 작업은 항상 렌더 캐시 비트맵으로 표시하고, 현재 드래그 중인 작업만 `DrawingCanvas` XAML 오버레이로 표시한다.

**Tech Stack:** C#/.NET 8, WinUI 3, `ImageEditRenderService`, xUnit 문자열 기반 레이아웃 테스트.

---

## 범위

포함:
- `ImageEditorWindow`의 확정 편집 미리보기 경로를 렌더 캐시 기반으로 통일한다.
- 펜, 형광펜, 사각형, 원형, 화살표, 픽셀 지우개의 드래그 중 미리보기는 기존처럼 XAML 오버레이로 즉시 표시한다.
- 확정 작업이 변경될 때만 렌더 캐시를 다시 만든다.
- 렌더가 끝나기 전에는 기존 렌더 이미지를 유지해서 깜빡임을 줄인다.
- 문자열 기반 회귀 테스트로 구조를 고정한다.
- 기존 테스트, 빌드, publish를 통과시킨다.

제외:
- `ImageEditRenderService`의 도형 렌더링 방식 변경.
- 이미지 편집 도구 UI 재배치.
- 별도 런타임 성능 계측 UI 추가.

## 현재 원인

`ImageEditorWindow.RedrawOperations()`는 `ShouldUseRenderedEditPreview()`가 `false`이면 `_document.Operations`를 순회하며 XAML 도형을 직접 그린다. 그러나 픽셀 지우개 작업이 하나라도 문서에 들어가면 `ShouldUseRenderedEditPreview()`가 `true`가 되고, 같은 도형들이 `ImageEditRenderService.RenderPng()`를 통해 비트맵으로 합성된다. 이 표시 엔진 전환이 사각형, 원형, 화살표가 살짝 커지는 것처럼 보이는 원인이다.

## 구현 설계

### 렌더 캐시 상태

`ImageEditorWindow.xaml.cs`에 다음 필드를 추가한다.

```csharp
private int _editPreviewRevision;
private int _renderedEditPreviewRevision = -1;
private bool _isRenderedEditPreviewRefreshPending;
```

의미:
- `_editPreviewRevision`: 확정된 편집 작업이 변경될 때 증가한다.
- `_renderedEditPreviewRevision`: 현재 `RenderedEditPreviewImage.Source`가 반영한 revision이다.
- `_isRenderedEditPreviewRefreshPending`: 같은 revision에 대한 중복 비동기 렌더 요청을 막는다.

### 렌더 캐시 무효화

`private void InvalidateRenderedEditPreview()`를 추가한다.

```csharp
private void InvalidateRenderedEditPreview()
{
    _editPreviewRevision++;
    _isRenderedEditPreviewRefreshPending = false;
}
```

아래 위치에서 호출한다.
- `_document.AddOperation(...)` 성공 직후
- `_document.RemoveOperation(...)` 직후
- `_document.Undo()` 직후
- `_document.Redo()` 직후
- `_document = new ImageEditDocument();`처럼 문서 객체를 교체한 직후
- `ApplyWorkingImage(...)`에서 원본 이미지가 교체될 때

자르기 사각형을 조절하는 중에는 호출하지 않는다. 자르기 오버레이는 별도 캔버스에서 처리하고, 렌더 캐시는 확정된 그림 작업만 반영한다.

### RedrawOperations 구조

`RedrawOperations()`는 다음 순서로 바꾼다.

1. `DrawingCanvas`, `CropHandleCanvas`, `CropPreviewImage` 상태를 초기화한다.
2. `EnsureRenderedEditPreviewImage()`를 호출한다.
3. 현재 드래그 중인 preview points가 있으면 `DrawActivePreviewOperation(previewPoints)`로 XAML 오버레이만 그린다.
4. crop rect가 있으면 기존처럼 crop handles와 crop preview를 갱신한다.

`_document.Operations`를 직접 XAML로 순회해서 그리는 경로는 제거한다. 이 제거가 이번 변경의 핵심이다.

### 렌더 캐시 갱신

`EnsureRenderedEditPreviewImage()`를 추가한다.

```csharp
private void EnsureRenderedEditPreviewImage()
{
    if (_sourceItem is null || _document.Operations.Count == 0)
    {
        _renderPreviewVersion++;
        _renderedEditPreviewRevision = _editPreviewRevision;
        _isRenderedEditPreviewRefreshPending = false;
        RenderedEditPreviewImage.Source = null;
        RenderedEditPreviewImage.Visibility = Visibility.Collapsed;
        return;
    }

    if (_renderedEditPreviewRevision == _editPreviewRevision && RenderedEditPreviewImage.Source is not null)
    {
        RenderedEditPreviewImage.Visibility = Visibility.Visible;
        return;
    }

    if (_isRenderedEditPreviewRefreshPending)
    {
        return;
    }

    _isRenderedEditPreviewRefreshPending = true;
    var previewVersion = ++_renderPreviewVersion;
    var editRevision = _editPreviewRevision;
    _ = UpdateRenderedEditPreviewImageAsync(previewVersion, editRevision);
}
```

렌더가 비동기로 진행되는 동안에는 기존 `RenderedEditPreviewImage.Source`를 유지한다. 첫 작업처럼 기존 렌더 이미지가 없는 경우에만 새 렌더가 끝날 때까지 확정 작업이 잠깐 보이지 않을 수 있지만, 드래그 중 오버레이는 즉시 표시된다.

### 비동기 렌더 함수 변경

`UpdateRenderedEditPreviewImageAsync(IReadOnlyList<ImageEditPoint>? previewPoints, int previewVersion)`를 `UpdateRenderedEditPreviewImageAsync(int previewVersion, int editRevision)`로 바꾼다.

동작:
- `previewPoints`를 받지 않는다.
- `_document.CloneCurrentState()`를 렌더 시작 전에 만든다.
- 렌더러에는 확정된 작업만 들어간 문서를 넘긴다.
- 완료 시 `_isRenderedEditPreviewRefreshPending = false`를 설정한다.
- 완료 시점에 창이 닫혔거나 `previewVersion`, `sourceItemId`, `editRevision`이 맞지 않으면 결과를 버린다.
- 성공하면 `RenderedEditPreviewImage.Source`, `RenderedEditPreviewImage.Visibility`, `_renderedEditPreviewRevision`을 갱신한다.
- `_currentTool == ImageEditTool.Crop`이면 `CropPreviewImage.Source`도 갱신한다.
- 실패 시에도 pending 플래그를 해제한다.

### 활성 도구 미리보기

`DrawActivePixelEraserPreview()`를 범용 함수로 교체한다.

```csharp
private void DrawActivePreviewOperation(IReadOnlyList<ImageEditPoint>? previewPoints)
{
    if (previewPoints is not { Count: >= 2 })
    {
        return;
    }

    if (_currentTool is not (ImageEditTool.Pen
        or ImageEditTool.Highlighter
        or ImageEditTool.Rectangle
        or ImageEditTool.Ellipse
        or ImageEditTool.Arrow
        or ImageEditTool.PixelEraser))
    {
        return;
    }

    if (TryCreateOperationFromPreviewPoints(previewPoints, out var previewOperation)
        && previewOperation is not null)
    {
        DrawPreviewOperation(previewOperation);
    }
}
```

`CreatePreviewDocument()`와 `ShouldUseRenderedEditPreview()`는 더 이상 필요하지 않으면 제거한다.

## Task 1: 회귀 테스트 작성

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 기존 렌더 전환 테스트를 통합 렌더 테스트로 바꾼다.**

`ImageEditorWindow_PixelEraserPreviewUsesImmediateGuideInsteadOfFullRerenderPerMove` 테스트를 아래 의미로 수정한다.

```csharp
[Fact]
public void ImageEditorWindow_UsesRenderedCacheForCommittedEditsAndXamlOnlyForActivePreview()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
    var redrawMethod = ExtractMethod(code, "private void RedrawOperations");
    var ensureMethod = ExtractMethod(code, "private void EnsureRenderedEditPreviewImage");
    var updateMethod = ExtractMethod(code, "private async Task UpdateRenderedEditPreviewImageAsync");
    var activePreviewMethod = ExtractMethod(code, "private void DrawActivePreviewOperation");

    Assert.Contains("EnsureRenderedEditPreviewImage();", redrawMethod);
    Assert.Contains("DrawActivePreviewOperation(previewPoints);", redrawMethod);
    Assert.DoesNotContain("foreach (var operation in _document.Operations)", redrawMethod);
    Assert.DoesNotContain("ShouldUseRenderedEditPreview", code);
    Assert.DoesNotContain("CreatePreviewDocument", code);
    Assert.Contains("_document.Operations.Count == 0", ensureMethod);
    Assert.Contains("_renderedEditPreviewRevision == _editPreviewRevision", ensureMethod);
    Assert.Contains("_isRenderedEditPreviewRefreshPending", ensureMethod);
    Assert.Contains("_document.CloneCurrentState()", updateMethod);
    Assert.DoesNotContain("previewPoints", updateMethod);
    Assert.Contains("ImageEditTool.PixelEraser", activePreviewMethod);
    Assert.Contains("DrawPreviewOperation(previewOperation);", activePreviewMethod);
}
```

- [ ] **Step 2: 렌더 캐시 무효화 테스트를 추가한다.**

```csharp
[Fact]
public void ImageEditorWindow_InvalidatesRenderedCacheWhenCommittedEditsChange()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
    var invalidateMethod = ExtractMethod(code, "private void InvalidateRenderedEditPreview");
    var commitMethod = ExtractMethod(code, "private void CommitActiveDrawingIfPossible");
    var textCommitMethod = ExtractMethod(code, "private void CommitInlineTextEdit");
    var deleteMethod = ExtractMethod(code, "private void DeleteSelectedCaptures");
    var undoMethod = ExtractMethod(code, "private void UndoEdit");
    var redoMethod = ExtractMethod(code, "private void RedoEdit");
    var applyImageMethod = ExtractMethod(code, "private void ApplyWorkingImage");

    Assert.Contains("_editPreviewRevision++;", invalidateMethod);
    Assert.Contains("_isRenderedEditPreviewRefreshPending = false;", invalidateMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", commitMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", textCommitMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", deleteMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", undoMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", redoMethod);
    Assert.Contains("InvalidateRenderedEditPreview();", applyImageMethod);
}
```

참고: 현재 코드의 삭제/undo/redo 메서드 이름이 다르면 실제 메서드명에 맞춰 테스트명을 유지하되 `ExtractMethod` 대상만 조정한다.

- [ ] **Step 3: RED를 확인한다.**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditorWindow_UsesRenderedCacheForCommittedEditsAndXamlOnlyForActivePreview|ImageEditorWindow_InvalidatesRenderedCacheWhenCommittedEditsChange"
```

Expected:
- 새 구조가 아직 없으므로 실패한다.

## Task 2: 렌더 캐시 기반 구조 구현

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`

- [ ] **Step 1: 렌더 캐시 필드를 추가한다.**

`ImageEditorWindow` 필드 영역에 추가한다.

```csharp
private int _editPreviewRevision;
private int _renderedEditPreviewRevision = -1;
private bool _isRenderedEditPreviewRefreshPending;
```

- [ ] **Step 2: `InvalidateRenderedEditPreview()`를 추가한다.**

```csharp
private void InvalidateRenderedEditPreview()
{
    _editPreviewRevision++;
    _isRenderedEditPreviewRefreshPending = false;
}
```

- [ ] **Step 3: 확정 편집 변경 지점에 무효화를 넣는다.**

다음 지점에서 문서 변경 성공 직후 `InvalidateRenderedEditPreview();`를 호출한다.

```csharp
_document.AddOperation(...)
_document.RemoveOperation(...)
_document.Undo()
_document.Redo()
_document = new ImageEditDocument()
```

`ApplyWorkingImage()`에서도 `InvalidateRenderedEditPreview();`를 호출한다. 단, `ApplyWorkingImage()`는 원본 이미지 교체이므로 `RenderedEditPreviewImage.Source = null`과 함께 기존처럼 상태를 초기화한다.

- [ ] **Step 4: `RedrawOperations()`를 단일 표시 경로로 바꾼다.**

구조를 아래처럼 만든다.

```csharp
private void RedrawOperations(IReadOnlyList<ImageEditPoint>? previewPoints = null)
{
    DrawingCanvas.Children.Clear();
    CropHandleCanvas.Children.Clear();
    CropHandleCanvas.Visibility = Visibility.Collapsed;
    CropPreviewImage.Visibility = Visibility.Collapsed;
    CropPreviewImage.Clip = null;

    EnsureRenderedEditPreviewImage();
    DrawActivePreviewOperation(previewPoints);

    var cropRect = _editingCropRect ?? _document.CropRect;
    if (cropRect is not null)
    {
        DrawCropHandles(cropRect.Value);
        UpdateCropPreviewImage(cropRect.Value);
    }
}
```

- [ ] **Step 5: `EnsureRenderedEditPreviewImage()`를 추가한다.**

계획서의 구현 설계와 동일하게 추가한다. `_document.Operations.Count == 0`이면 `RenderedEditPreviewImage`를 숨긴다. 작업이 있으면 revision 기반으로 필요한 경우에만 비동기 렌더를 시작한다.

- [ ] **Step 6: 비동기 렌더 함수를 확정 문서 전용으로 바꾼다.**

기존:

```csharp
private async Task UpdateRenderedEditPreviewImageAsync(IReadOnlyList<ImageEditPoint>? previewPoints, int previewVersion)
```

변경:

```csharp
private async Task UpdateRenderedEditPreviewImageAsync(int previewVersion, int editRevision)
```

내부에서 아래 순서를 사용한다.

```csharp
var previewDocument = _document.CloneCurrentState();
var pngBytes = await Task.Run(() => _renderService.RenderPng(sourcePngBytes, previewDocument, applyCrop: false));
```

완료/실패 경로 모두에서 `_isRenderedEditPreviewRefreshPending = false;`를 보장한다.

- [ ] **Step 7: 활성 미리보기 함수를 범용화한다.**

`DrawActivePixelEraserPreview()`를 `DrawActivePreviewOperation()`로 교체한다. 펜, 형광펜, 사각형, 원형, 화살표, 픽셀 지우개를 모두 허용한다.

- [ ] **Step 8: 더 이상 쓰지 않는 메서드를 제거한다.**

아래 메서드는 제거한다.

```csharp
private bool ShouldUseRenderedEditPreview(...)
private bool ShouldSkipRenderedEditPreviewRefresh(...)
private ImageEditDocument CreatePreviewDocument(...)
private void DrawActivePixelEraserPreview(...)
```

- [ ] **Step 9: GREEN을 확인한다.**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditorWindow_UsesRenderedCacheForCommittedEditsAndXamlOnlyForActivePreview|ImageEditorWindow_InvalidatesRenderedCacheWhenCommittedEditsChange"
```

Expected:
- 두 테스트가 통과한다.

## Task 3: 전체 검증과 publish

**Files:**
- No code changes expected.

- [ ] **Step 1: Core 테스트를 실행한다.**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected:
- 실패 0개.

- [ ] **Step 2: Infrastructure 테스트를 실행한다.**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected:
- 실패 0개.

- [ ] **Step 3: App 빌드를 실행한다.**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected:
- 경고 0개, 오류 0개.

- [ ] **Step 4: publish를 실행한다.**

Run:

```powershell
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected:
- `artifacts\publish\EzShot-win-x64\`가 갱신된다.
- 실행 중인 `EzShot.App`이 publish 파일을 잠그면 해당 프로세스가 EzShot인지 확인한 뒤 종료하고 publish를 재시도한다.

## 리뷰 체크리스트

- 확정된 편집 작업이 `DrawingCanvas`에 직접 그려지는 경로가 남아 있지 않다.
- 드래그 중인 작업만 XAML 오버레이로 그린다.
- 픽셀 지우개 드래그 중 비동기 렌더를 매 포인터 이동마다 새로 시작하지 않는다.
- 모드 전환만으로 기존 도형의 표시 엔진이 바뀌지 않는다.
- 자르기 미리보기는 기존처럼 `RenderedEditPreviewImage.Source ?? SourceImage.Source`를 사용한다.
- 저장/복사 경로의 `RenderEditedImageAsync()`는 기존 동작을 유지한다.
