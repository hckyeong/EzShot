using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public sealed partial class ShareXEditorSession
{
    // 합성 결과의 선택 영역만 투명 배경 PNG로 복사하고 문서와 실행 취소 이력은 보존합니다.
    public byte[] CopyPixelSelection(IReadOnlyList<SKPoint> points)
    {
        using var selection = BeginPixelTransform(points);
        return selection.CopyPixelsPng();
    }

    // 자유 변형을 시작하지 않은 선택도 동일한 마스크와 단일 이력으로 삭제합니다.
    public bool DeletePixelSelection(IReadOnlyList<SKPoint> points)
    {
        using var selection = BeginPixelTransform(points);
        return DeletePixelTransform(selection);
    }

    // 현재 보이는 합성 결과에서 영역을 분리하되 원본·주석·이력은 확정 전까지 보존합니다.
    public PixelSelectionTransform BeginPixelTransform(IReadOnlyList<SKPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (points.Count < 3 || points.Count > 65536 || points.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y)))
                throw new ArgumentException("올바른 사각형 또는 올가미 영역을 선택하세요.", nameof(points));
            CancelInteraction();
            ValidateCompositionAllocation(8L * Width * Height);
            var composite = Render();
            try { return new PixelSelectionTransform(this, ContentVersion, composite, points); }
            catch { composite.Dispose(); throw; }
        }
    }

    // 동일 문서의 변형 결과만 한 번 커밋하고 실행 취소 시 기존 편집 객체까지 복원합니다.
    public bool CommitPixelTransform(PixelSelectionTransform transform) => CommitPixelTransformCore(transform, false);

    // 변형 중인 전경을 제외하고 구멍 배경만 확정하여 선택 픽셀을 삭제합니다.
    public bool DeletePixelTransform(PixelSelectionTransform transform) => CommitPixelTransformCore(transform, true);

    // 삭제와 변형의 소유권·버전·단일 이력 규칙을 공통으로 적용합니다.
    private bool CommitPixelTransformCore(PixelSelectionTransform transform, bool deletePixels)
    {
        ArgumentNullException.ThrowIfNull(transform);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!ReferenceEquals(transform.Owner, this) || transform.SourceVersion != ContentVersion)
                throw new InvalidOperationException("변형 중 이미지가 변경되었습니다. 영역을 다시 선택하세요.");
            if (!deletePixels && !transform.IsChanged) return false;
            var result = transform.Render(includePixels: !deletePixels);
            Core.CommitHostImageComposition(result, [], null);
            return true;
        }
    }
}
