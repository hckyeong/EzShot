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
using SkiaSharp;

namespace ShareX.ImageEditor.Core.History;

/// <summary>
/// Memento pattern implementation for storing editor state.
/// Stores annotation list, canvas size, and optionally a full canvas bitmap.
/// </summary>
internal class EditorMemento : IDisposable
{
    /// <summary>
    /// Duplicated list of annotations at this state
    /// </summary>
    public List<Annotation> Annotations { get; private set; }

    /// <summary>
    /// Canvas size at this state
    /// </summary>
    public SKSize CanvasSize { get; private set; }

    /// <summary>
    /// Optional full canvas bitmap (for destructive operations like crop/cutout)
    /// </summary>
    public SKBitmap? Canvas { get; private set; }
    internal SKRect? SourceContentBounds { get; }

    /// <summary>
    /// ISSUE-010 fix: ID of the selected annotation at this state (for undo/redo selection restoration)
    /// </summary>
    public Guid? SelectedAnnotationId { get; private set; }

    public Guid? MovedImageId { get; private set; }
    public SKPoint ImageStartPoint { get; private set; }
    public SKPoint ImageEndPoint { get; private set; }

    // 이미지 픽셀을 복제하지 않고 이동 전 위치와 선택만 보관합니다.
    public EditorMemento(ImageAnnotation image, Guid? selectedAnnotationId)
    {
        Annotations = new List<Annotation>();
        MovedImageId = image.Id;
        ImageStartPoint = image.StartPoint;
        ImageEndPoint = image.EndPoint;
        SelectedAnnotationId = selectedAnnotationId;
    }

    /// <summary>
    /// Create a new memento
    /// </summary>
    /// <param name="annotations">Annotation list to duplicate</param>
    /// <param name="canvasSize">Canvas size</param>
    /// <param name="canvas">Optional canvas bitmap for destructive operations</param>
    /// <param name="selectedAnnotationId">Optional selected annotation ID for selection restoration</param>
    // 캔버스와 함께 원본 영역을 보관하여 자동 확장·축소의 원점까지 복원합니다.
    public EditorMemento(List<Annotation> annotations, SKSize canvasSize, SKBitmap? canvas = null, Guid? selectedAnnotationId = null,
        SKRect? sourceContentBounds = null)
    {
        Annotations = annotations;
        CanvasSize = canvasSize;
        Canvas = canvas;
        SelectedAnnotationId = selectedAnnotationId;
        SourceContentBounds = sourceContentBounds;
    }

    // 복원 시 독립 복제를 보장하므로 이 스냅샷이 소유한 모든 비관리 자원을 해제합니다.
    public void Dispose()
    {
        foreach (var annotation in Annotations) (annotation as IDisposable)?.Dispose();
        Annotations.Clear();
        Canvas?.Dispose();
        Canvas = null;
    }
}
