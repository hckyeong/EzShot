#region License Information (GPL v3)

/*
    ShareX.ImageEditor - The UI-agnostic Editor library for ShareX
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Core.Editor;
using SkiaSharp;

namespace ShareX.ImageEditor.Core.History;

/// <summary>
/// Manages undo/redo history for the editor using the Memento pattern.
/// Adapted from ShareX's ImageEditorHistory implementation.
/// </summary>
internal class EditorHistory : IDisposable
{
    public bool CanUndo => _undoMementoStack.Count > 0;
    public bool CanRedo => _redoMementoStack.Count > 0;

    /// <summary>
    /// Maximum number of canvas mementos (destructive operations) to keep.
    /// ISSUE-003 mitigation: Canvas mementos contain full bitmap copies and can consume
    /// significant memory (e.g., 8MB per 4K screenshot). Limiting to 5 balances undo depth with memory.
    /// </summary>
    private const int MaxCanvasMementos = 5;

    /// <summary>
    /// Maximum number of annotation-only mementos to keep (lightweight operations).
    /// These don't store canvas bitmaps, so we can keep more.
    /// Default increased to 50 to prevent premature history loss causing perceived bugs.
    /// </summary>
    private const int MaxAnnotationMementos = 50;

    private readonly EditorCore _editorCore;
    private readonly Stack<EditorMemento> _undoMementoStack = new();
    private readonly Stack<EditorMemento> _redoMementoStack = new();

    public EditorHistory(EditorCore editorCore)
    {
        _editorCore = editorCore;
    }

    /// <summary>
    /// Add a memento to the undo stack and clear redo stack
    /// </summary>
    private void AddMemento(EditorMemento memento)
    {
        // Push the new memento first
        _undoMementoStack.Push(memento);

        // Flatten stack to apply limits linearly from Newest to Oldest
        EditorMemento[] allMementos = _undoMementoStack.ToArray();
        _undoMementoStack.Clear(); // Clear and rebuild

        var keptItems = new List<EditorMemento>();
        int keptCanvasCount = 0;

        for (int i = 0; i < allMementos.Length; i++)
        {
            var m = allMementos[i];
            bool keep = false;

            // Check Total Limit
            if (keptItems.Count < MaxAnnotationMementos)
            {
                if (m.Canvas != null)
                {
                    // Check Canvas Limit
                    if (keptCanvasCount < MaxCanvasMementos)
                    {
                        keep = true;
                        keptCanvasCount++;
                    }
                }
                else
                {
                    // Annotation memento - keep if within total limit
                    keep = true;
                }
            }

            if (keep)
            {
                keptItems.Add(m);
            }
            else
            {
                // Discard this item and ALL older items (since history is linear)
                m.Dispose();

                // Dispose the rest of the array
                for (int j = i + 1; j < allMementos.Length; j++)
                {
                    allMementos[j].Dispose();
                }
                break; // Stop processing
            }
        }

        // Rebuild stack (Reverse of keptItems to restore Oldest -> Newest)
        // keptItems[0] is Newest (Top). 
        // Stack.Push pushes to Top. 
        // So we push Oldest first.
        for (int i = keptItems.Count - 1; i >= 0; i--)
        {
            _undoMementoStack.Push(keptItems[i]);
        }

        // Clear redo stack when new action is performed
        foreach (EditorMemento redoMemento in _redoMementoStack)
        {
            redoMemento?.Dispose();
        }

        _redoMementoStack.Clear();
    }

    /// <summary>
    /// Create a memento with full canvas bitmap (for destructive operations like crop/cutout)
    /// ISSUE-010 fix: Captures selected annotation ID for restoration
    /// </summary>
    // 원본 영역을 캔버스와 함께 보관하고 복제 실패 시 준비 자원과 기존 이력을 보존합니다.
    private EditorMemento GetMementoFromCanvas()
    {
        List<Annotation> annotations = _editorCore.GetAnnotationsSnapshot();
        SKBitmap? canvas = null;
        try
        {
            canvas = _editorCore.SourceImage?.Copy();
            if (_editorCore.SourceImage != null && canvas == null)
                throw new OutOfMemoryException("실행 취소용 캔버스를 복제할 수 없습니다.");
            Guid? selectedId = _editorCore.SelectedAnnotation?.Id;
            return new EditorMemento(annotations, _editorCore.CanvasSize, canvas, selectedId, _editorCore.SourceContentBounds);
        }
        catch
        {
            canvas?.Dispose();
            foreach (var annotation in annotations) (annotation as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Create a memento with only annotations (for non-destructive annotation operations)
    /// ISSUE-010 fix: Captures selected annotation ID for restoration
    /// </summary>
    private EditorMemento GetMementoFromAnnotations(Annotation? excludeAnnotation = null)
    {
        List<Annotation> annotations = _editorCore.GetAnnotationsSnapshot(excludeAnnotation);
        Guid? selectedId = _editorCore.SelectedAnnotation?.Id;
        return new EditorMemento(annotations, _editorCore.CanvasSize, null, selectedId);
    }

    /// <summary>
    /// Create a canvas memento before destructive operations (crop, cutout)
    /// </summary>
    public void CreateCanvasMemento()
    {
        EditorMemento memento = GetMementoFromCanvas();
        AddMemento(memento);
    }

    // 기존 이력 제한과 다시 실행 폐기 규칙에 이미지 위치 이력을 함께 저장합니다.
    public void CreateImagePositionMemento(ImageAnnotation image)
    {
        AddMemento(new EditorMemento(image, _editorCore.SelectedAnnotation?.Id));
    }

    // 외부 문서 교체 직전에 양쪽 스택의 위치 이력을 독립 문서 스냅샷으로 승격합니다.
    public void PreservePositionHistoryForAnnotationReplacement()
    {
        EditorMemento? undo = null;
        EditorMemento? redo = null;
        try
        {
            undo = PreparePositionSnapshot(_undoMementoStack);
            redo = PreparePositionSnapshot(_redoMementoStack);
            if (undo != null)
            {
                _undoMementoStack.Pop().Dispose();
                _undoMementoStack.Push(undo);
                undo = null;
            }
            if (redo != null)
            {
                _redoMementoStack.Pop().Dispose();
                _redoMementoStack.Push(redo);
                redo = null;
            }
        }
        finally
        {
            undo?.Dispose();
            redo?.Dispose();
        }
    }

    // 현재 문서 복제에 최상위 이동의 복원 위치와 선택을 적용해 기존 스냅샷 의미를 보존합니다.
    private EditorMemento? PreparePositionSnapshot(Stack<EditorMemento> stack)
    {
        if (!stack.TryPeek(out var position) || position.MovedImageId == null) return null;
        var annotations = _editorCore.GetAnnotationsSnapshot();
        try
        {
            var image = annotations.OfType<ImageAnnotation>().First(annotation => annotation.Id == position.MovedImageId);
            image.StartPoint = position.ImageStartPoint;
            image.EndPoint = position.ImageEndPoint;
            return new EditorMemento(annotations, _editorCore.CanvasSize, selectedAnnotationId: position.SelectedAnnotationId);
        }
        catch
        {
            foreach (var annotation in annotations) (annotation as IDisposable)?.Dispose();
            throw;
        }
    }

    // 현재 위치로 반대 이력을 준비한 뒤 같은 이미지의 위치만 복원합니다.
    private void RestoreImagePosition(EditorMemento memento, Stack<EditorMemento> destination)
    {
        var image = _editorCore.Annotations.OfType<ImageAnnotation>().First(annotation => annotation.Id == memento.MovedImageId);
        var inverse = new EditorMemento(image, _editorCore.SelectedAnnotation?.Id);
        destination.Push(inverse);
        _editorCore.RestoreHostImagePosition(image, memento.ImageStartPoint, memento.ImageEndPoint, memento.SelectedAnnotationId);
    }

    /// <summary>
    /// Create an annotations-only memento for non-destructive operations.
    /// Excludes crop while its region is still being drawn.
    /// </summary>
    /// <param name="excludeAnnotation">Optional annotation to exclude from the memento (to capture state before it was added)</param>
    /// <param name="force">Force memento creation regardless of active tool</param>
    public void CreateAnnotationsMemento(Annotation? excludeAnnotation = null, bool force = false)
    {
        // Skip memento creation for crop while its region is being drawn.
        // Crop commits through canvas history when confirmed.
        if (!force &&
            _editorCore.ActiveTool == EditorTool.Crop)
        {
            return;
        }

        EditorMemento memento = GetMementoFromAnnotations(excludeAnnotation);
        AddMemento(memento);
    }

    /// <summary>
    /// Undo the last operation
    /// </summary>
    // 독립 복원 후 스택에서 꺼낸 캔버스와 주석 스냅샷을 즉시 해제합니다.
    public void Undo()
    {
        if (!CanUndo) return;

        using EditorMemento undoMemento = _undoMementoStack.Pop();

        if (undoMemento.MovedImageId != null)
        {
            RestoreImagePosition(undoMemento, _redoMementoStack);
            return;
        }

        if (undoMemento.Annotations != null)
        {
            if (undoMemento.Canvas == null)
            {
                // Annotations-only undo: save current annotations to redo stack
                EditorMemento redoMemento = GetMementoFromAnnotations();
                _redoMementoStack.Push(redoMemento);

                _editorCore.RestoreState(undoMemento);
            }
            else
            {
                // Canvas undo: save current full state to redo stack
                EditorMemento redoMemento = GetMementoFromCanvas();
                _redoMementoStack.Push(redoMemento);

                _editorCore.RestoreState(undoMemento);
            }
        }
    }

    /// <summary>
    /// Redo the last undone operation
    /// </summary>
    // 다시 실행한 스냅샷도 복원본과 소유권을 분리하여 즉시 해제합니다.
    public void Redo()
    {
        if (!CanRedo) return;

        using EditorMemento redoMemento = _redoMementoStack.Pop();

        if (redoMemento.MovedImageId != null)
        {
            RestoreImagePosition(redoMemento, _undoMementoStack);
            return;
        }

        if (redoMemento.Annotations != null)
        {
            if (redoMemento.Canvas == null)
            {
                // Annotations-only redo: save current annotations to undo stack
                EditorMemento undoMemento = GetMementoFromAnnotations();
                _undoMementoStack.Push(undoMemento);

                _editorCore.RestoreState(redoMemento);
            }
            else
            {
                // Canvas redo: save current full state to undo stack
                EditorMemento undoMemento = GetMementoFromCanvas();
                _undoMementoStack.Push(undoMemento);

                _editorCore.RestoreState(redoMemento);
            }
        }
    }

    /// <summary>
    /// Clear all history and dispose resources
    /// </summary>
    public void Dispose()
    {
        foreach (EditorMemento undoMemento in _undoMementoStack)
        {
            undoMemento?.Dispose();
        }

        _undoMementoStack.Clear();

        foreach (EditorMemento redoMemento in _redoMementoStack)
        {
            redoMemento?.Dispose();
        }

        _redoMementoStack.Clear();
    }
}

