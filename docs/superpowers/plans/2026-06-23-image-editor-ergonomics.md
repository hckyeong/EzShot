# Image Editor Ergonomics Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 캡처 기록 편집창을 기록창 위에 안정적으로 표시하고, 한눈 보기, 버튼형 도구 모음, 지우개, 중클릭 이동, 조절형 자르기, 실시간 텍스트 입력을 지원한다.

**Architecture:** `EzShot.Core.ImageEditing`은 편집 작업의 불변 모델과 실행 취소/다시 실행 상태를 유지하고, `ImageEditorWindow`는 WinUI 입력과 미리보기 상태를 담당한다. 저장/복사는 기존 `ImageEditRenderService`를 확장해 같은 모델을 PNG로 렌더링한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, xUnit, System.Drawing 렌더링

---

## File Structure

- Modify: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
  - `PixelEraser`, `StrokeEraser` 도구를 추가한다.
- Modify: `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`
  - 지우개 스트로크와 텍스트 작업 생성 API를 확장한다.
- Modify: `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`
  - 획 지우개가 기존 작업을 삭제하고 실행 취소/다시 실행에 포함되도록 한다.
- Modify: `src/EzShot.App/Services/ImageEditRenderService.cs`
  - 픽셀 지우개는 원본 이미지까지 지우는 것이 아니라 편집 결과 레이어를 투명하게 지우는 방식으로 렌더링한다.
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml`
  - 도구를 ComboBox가 아닌 버튼 나열로 바꾸고, 선 굵기 Slider를 ComboBox로 대체한다.
  - 편집 영역은 `Viewbox`/`ScrollViewer` 조합 대신 현재 구조를 유지하되, 로드 후 가로/세로 맞춤 배율을 적용할 수 있도록 이름 있는 뷰포트 구조를 유지한다.
  - 텍스트 입력용 고정 도구칸 TextBox를 제거하고, 이미지 위에 생성되는 `TextBox`를 사용한다.
  - 자르기 조절 핸들 레이어와 실시간 결과 미리보기 레이어를 추가한다.
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - 편집창 표시 시 `SetWindowPos(HWND_TOPMOST)`와 foreground 활성화를 명확히 호출해 기록창보다 앞에 오게 한다.
  - 이미지 로드 후 뷰포트 크기에 맞게 초기 ZoomFactor를 설정한다.
  - 중클릭 드래그는 스크롤 위치 변경으로 처리한다.
  - 도구 버튼 선택, 선 굵기/폰트 크기 ComboBox, 픽셀 지우개, 획 지우개, 조절형 자르기, 실시간 텍스트 박스를 구현한다.
- Modify: `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`
  - 지우개와 획 삭제의 도메인 동작 테스트를 추가한다.
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - UI 구조 테스트를 요구사항에 맞게 갱신한다.

---

### Task 1: Domain Model and Renderer

**Files:**
- Modify: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
- Modify: `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`
- Modify: `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`
- Modify: `src/EzShot.App/Services/ImageEditRenderService.cs`
- Test: `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`
- Test: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: Write failing domain tests**

Add tests that prove:

```csharp
[Fact]
public void CreatePixelEraserOperation_StoresStrokePointsAndThickness()
{
    var operation = ImageEditOperation.CreateStroke(
        ImageEditTool.PixelEraser,
        "#000000",
        12,
        new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });

    Assert.Equal(ImageEditTool.PixelEraser, operation.Tool);
    Assert.Equal(12, operation.Thickness);
    Assert.Equal(2, operation.Points.Count);
}

[Fact]
public void RemoveOperation_RemovesTargetAndSupportsUndo()
{
    var document = new ImageEditDocument();
    var first = ImageEditOperation.CreateStroke(ImageEditTool.Pen, "#FF0000", 4, new[] { new ImageEditPoint(1, 1), new ImageEditPoint(10, 10) });
    var second = ImageEditOperation.CreateRectangle("#00FF00", 3, new ImageEditPoint(20, 20), new ImageEditPoint(40, 40));

    document.AddOperation(first);
    document.AddOperation(second);
    document.RemoveOperation(second);

    Assert.Single(document.Operations);
    Assert.Equal(first, document.Operations[0]);

    document.Undo();

    Assert.Equal(2, document.Operations.Count);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

Expected: FAIL because `PixelEraser` and `RemoveOperation` do not exist.

- [ ] **Step 3: Implement minimal domain support**

Add `PixelEraser` and `StrokeEraser` to `ImageEditTool`.

Allow `CreateStroke` for `Pen`, `Highlighter`, and `PixelEraser`.

Add `ImageEditDocument.RemoveOperation(ImageEditOperation operation)`:

```csharp
public void RemoveOperation(ImageEditOperation operation)
{
    ArgumentNullException.ThrowIfNull(operation);
    var index = _operations.IndexOf(operation);
    if (index < 0)
    {
        return;
    }

    SaveUndoSnapshot();
    _operations.RemoveAt(index);
    _redoStack.Clear();
}
```

- [ ] **Step 4: Extend renderer**

In `ImageEditRenderService.DrawOperation`, handle `ImageEditTool.PixelEraser`.

Implementation requirement:
- Use a transparent layer or `Graphics.CompositingMode = CompositingMode.SourceCopy` only while drawing the eraser stroke.
- Restore `CompositingMode.SourceOver` immediately after drawing.
- `StrokeEraser` is not rendered because it deletes existing operations before final render.

- [ ] **Step 5: Run tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

Expected: PASS.

---

### Task 2: Editor Window UI and Input

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml`
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: Write failing layout tests**

Update or add tests that assert:

```csharp
Assert.DoesNotContain("x:Name=\"ToolSelector\"", xaml);
Assert.DoesNotContain("x:Name=\"ThicknessSlider\"", xaml);
Assert.DoesNotContain("x:Name=\"TextInputBox\"", xaml);
Assert.Contains("x:Name=\"PenToolButton\"", xaml);
Assert.Contains("x:Name=\"HighlighterToolButton\"", xaml);
Assert.Contains("x:Name=\"RectangleToolButton\"", xaml);
Assert.Contains("x:Name=\"ArrowToolButton\"", xaml);
Assert.Contains("x:Name=\"PixelEraserToolButton\"", xaml);
Assert.Contains("x:Name=\"StrokeEraserToolButton\"", xaml);
Assert.Contains("x:Name=\"CropToolButton\"", xaml);
Assert.Contains("x:Name=\"TextToolButton\"", xaml);
Assert.Contains("x:Name=\"ThicknessComboBox\"", xaml);
Assert.Contains("x:Name=\"CropHandleCanvas\"", xaml);
Assert.Contains("x:Name=\"CropPreviewImage\"", xaml);
Assert.Contains("x:Name=\"InlineTextBox\"", xaml);
Assert.Contains("ApplyInitialFitZoom", code);
Assert.Contains("PointerUpdateKind.MiddleButtonPressed", code);
Assert.Contains("BeginScrollPan", code);
Assert.Contains("UpdateCropFromHandle", code);
Assert.Contains("BeginInlineTextEdit", code);
Assert.Contains("CommitInlineTextEdit", code);
```

- [ ] **Step 2: Run test to verify it fails**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindowLayoutTests
```

Expected: FAIL because the current UI still uses ComboBox tool selection and slider thickness.

- [ ] **Step 3: Replace toolbar**

Use a wrapping toolbar so controls can form two rows when needed:

- `VariableSizedWrapGrid` or `ItemsWrapGrid` is acceptable.
- Tool controls must be visible buttons, not a collapsed/expanded menu.
- Add concise labels: `색상`, `선 굵기`, `폰트 크기`.
- Replace `ThicknessSlider` with `ThicknessComboBox` containing `2`, `4`, `8`, `12`, `16`, `24`.
- Keep `TextSizeComboBox`.

- [ ] **Step 4: Implement tool selection**

Add a helper:

```csharp
private void SelectTool(ImageEditTool tool)
{
    _currentTool = tool;
    UpdateToolButtonStates();
    CancelInlineTextEdit(commit: true);
}
```

Each button click calls `SelectTool(...)`.

- [ ] **Step 5: Initial fit zoom**

After image load and after layout is ready:

```csharp
private void ApplyInitialFitZoom()
{
    var availableWidth = Math.Max(1, EditorScrollViewer.ActualWidth - 24);
    var availableHeight = Math.Max(1, EditorScrollViewer.ActualHeight - 24);
    var fit = Math.Min(availableWidth / Math.Max(1, _sourcePixelWidth), availableHeight / Math.Max(1, _sourcePixelHeight));
    EditorScrollViewer.ChangeView(null, null, (float)Math.Clamp(fit, 0.05d, 1d), true);
}
```

The goal is “세로맞춤 또는 가로맞춤으로 한눈에 보이게” and does not require cropping or stretching the image.

- [ ] **Step 6: Middle click pan**

When `PointerUpdateKind.MiddleButtonPressed`, capture pointer and store start scroll offsets. During move, call `EditorScrollViewer.ChangeView(startHorizontal - deltaX, startVertical - deltaY, null, true)`.

- [ ] **Step 7: Pixel eraser and stroke eraser**

Pixel eraser:
- Works like pen stroke.
- Adds `ImageEditTool.PixelEraser` stroke operation.

Stroke eraser:
- On click or drag, find the nearest existing operation under the pointer.
- Remove it with `ImageEditDocument.RemoveOperation`.
- Do not erase crop rectangle unless the active tool is crop.

- [ ] **Step 8: Adjustable crop**

Crop tool behavior:
- Selecting crop creates a crop rectangle around the current image bounds if none exists.
- Show a border and 8 resize handles.
- Dragging a handle changes one edge/corner.
- Dragging inside the crop rectangle moves it.
- Commit every crop change into `ImageEditDocument.SetCropRect` when the drag ends.
- Show `CropPreviewImage` by rendering the current PNG and clipping/scaling to the selected crop rectangle while dragging or after crop changes.

- [ ] **Step 9: Inline text edit**

Text tool behavior:
- Clicking the image creates `InlineTextBox` at that image point.
- User types directly in the overlay textbox.
- Enter or focus loss commits a text operation.
- Escape cancels if the textbox is open; otherwise closes the editor window.
- Text operation uses selected color and selected font size.

- [ ] **Step 10: Editor above history**

In `OpenOrActivateAsync`, after showing/activating the editor, call a method that:
- Uses `SetWindowPos(_hwnd, HWND_TOPMOST, ..., SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW)`.
- Calls `SetForegroundWindow(_hwnd)` if available.

This keeps the editor above `CaptureHistoryDialog`.

- [ ] **Step 11: Run layout tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindowLayoutTests
```

Expected: PASS.

---

### Task 3: Final Verification and Publish

**Files:**
- No additional production files unless Task 1 or Task 2 exposed compile issues.

- [ ] **Step 1: Run targeted tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditDocumentTests|ImageEditorWindowLayoutTests"
```

Expected: PASS.

- [ ] **Step 2: Run full app-adjacent tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: PASS.

- [ ] **Step 3: Build and publish**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected: both commands exit 0.

- [ ] **Step 4: Smoke launch published app**

Run:

```powershell
$process = Start-Process -FilePath "artifacts\publish\EzShot-win-x64\EzShot.App.exe" -PassThru
Start-Sleep -Seconds 2
$process.HasExited
Stop-Process -Id $process.Id -Force
```

Expected: `False` before stopping the process.

