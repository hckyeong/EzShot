using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public sealed partial class ShareXEditorSession
{
    // 입력과 선택 경계를 복제한 뒤 합성·채우기 계산을 UI와 분리하여 실행합니다.
    public Task<bool> FillPixelsAsync(SKPoint point, SKColor color, int tolerance = 32, double opacity = 100,
        bool contiguous = true, IReadOnlyList<SKPoint>? selection = null, CancellationToken cancellationToken = default)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) throw new ArgumentOutOfRangeException(nameof(point));
        if (tolerance is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(tolerance));
        if (!double.IsFinite(opacity) || opacity is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(opacity));
        if (selection is { Count: < 3 or > 65536 }) throw new ArgumentException("올바른 선택 영역이 필요합니다.", nameof(selection));
        var boundary = selection?.ToArray();
        if (boundary is not null && (boundary.Length is < 3 or > 65536 || boundary.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y))))
            throw new ArgumentException("올바른 선택 영역이 필요합니다.", nameof(selection));
        return Task.Run(() => FillPixelsCore(point, color, tolerance, opacity, contiguous, boundary, cancellationToken), cancellationToken);
    }

    // 취소·오래된 결과·무변경은 버리고 유효한 채우기 결과만 단일 이력으로 반영합니다.
    private bool FillPixelsCore(SKPoint point, SKColor color, int tolerance, double opacity, bool contiguous,
        IReadOnlyList<SKPoint>? selection, CancellationToken token)
    {
        SKBitmap? result;
        long version;
        lock (_gate)
        {
            ThrowIfDisposed(); token.ThrowIfCancellationRequested();
            if (point.X < 0 || point.Y < 0 || point.X >= Width || point.Y >= Height || opacity == 0 || color.Alpha == 0) return false;
            ValidateCompositionAllocation(12L * Width * Height);
            version = ContentVersion;
            result = Render();
        }
        try
        {
            if (PixelBucketFill.Apply(result, point, color, tolerance, opacity, contiguous, selection, token) == 0) return false;
            result.NotifyPixelsChanged();
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_disposed) return false;
                if (version != ContentVersion) throw new InvalidOperationException("채우기 중 이미지가 변경되어 결과를 적용하지 않았습니다.");
                var committed = result;
                result = null; // 코어가 성공·실패 양쪽에서 비트맵 소유권을 처리합니다.
                Core.CommitHostImageComposition(committed, [], null);
                return true;
            }
        }
        finally { result?.Dispose(); }
    }
}
