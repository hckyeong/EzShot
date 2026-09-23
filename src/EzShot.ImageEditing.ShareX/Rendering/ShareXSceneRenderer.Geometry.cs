// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
// 원본 ArrowAnnotation.Visual.cs, StepControl.cs, SpeechBalloonControl.cs 표시 규칙을 이식했습니다.
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    /// <summary>원본 화살촉 계산기로 모든 화살표 스타일과 곡선을 그립니다.</summary>
    private static void DrawArrow(SKCanvas canvas, ArrowAnnotation annotation)
    {
        using var stroke = CreateStroke(annotation);
        using var fill = new SKPaint { Color = stroke.Color, IsAntialias = true };
        double size = annotation.StrokeWidth * ArrowAnnotation.GetArrowHeadWidthMultiplier(annotation.Style);
        bool curved = CurvedSegmentHelper.HasCurve(annotation);
        if (!curved && annotation.Style == ArrowStyle.Modern)
        {
            var points = ArrowAnnotation.ComputeArrowPoints(annotation.StartPoint.X, annotation.StartPoint.Y, annotation.EndPoint.X, annotation.EndPoint.Y, size);
            if (points is { } p)
            {
                using var path = Polygon(annotation.StartPoint, p.ShaftEndLeft, p.WingLeft, annotation.EndPoint, p.WingRight, p.ShaftEndRight);
                canvas.DrawPath(path, fill);
                canvas.DrawPath(path, stroke);
            }
            else canvas.DrawCircle(annotation.StartPoint, 2, fill);
            return;
        }
        if (annotation.StartPoint == annotation.EndPoint && !curved)
        {
            canvas.DrawCircle(annotation.StartPoint, 2, fill);
            return;
        }
        using var line = CreateLinePath(annotation);
        canvas.DrawPath(line, stroke);
        var tangent = CurvedSegmentHelper.GetQuadraticTangentAtEnd(annotation);
        DrawArrowHead(canvas, annotation.Style, annotation.EndPoint, tangent, size, fill, stroke);
        if (annotation.Style == ArrowStyle.Double)
        {
            var startTangent = CurvedSegmentHelper.GetQuadraticTangentAtStart(annotation);
            DrawArrowHead(canvas, ArrowStyle.Classic, annotation.StartPoint, new SKPoint(-startTangent.X, -startTangent.Y), size, fill, stroke);
        }
    }

    /// <summary>접선 방향과 원본 화살촉 좌표로 채워진 머리 또는 열린 머리를 그립니다.</summary>
    private static void DrawArrowHead(SKCanvas canvas, ArrowStyle style, SKPoint tip, SKPoint tangent, double size, SKPaint fill, SKPaint stroke)
    {
        using var path = new SKPath();
        switch (style)
        {
            case ArrowStyle.Basic:
                if (ArrowAnnotation.ComputeBasicArrowHeadPointsFromTangent(tip.X, tip.Y, tangent.X, tangent.Y, size) is not { } basic) return;
                path.MoveTo(tip); path.LineTo(basic.LeftBase); path.LineTo(basic.RightBase); path.Close();
                break;
            case ArrowStyle.Line:
                if (ArrowAnnotation.ComputeLineArrowHeadPointsFromTangent(tip.X, tip.Y, tangent.X, tangent.Y, size) is not { } open) return;
                path.MoveTo(open.LeftBase); path.LineTo(tip); path.LineTo(open.RightBase);
                canvas.DrawPath(path, stroke);
                return;
            case ArrowStyle.Modern:
                if (ArrowAnnotation.ComputeModernArrowHeadPointsFromTangent(tip.X, tip.Y, tangent.X, tangent.Y, size) is not { } modern) return;
                path.MoveTo(tip); path.LineTo(modern.WingLeft); path.LineTo(modern.WingRight); path.Close();
                break;
            default:
                if (ArrowAnnotation.ComputeArrowCapPointsFromTangent(tip.X, tip.Y, tangent.X, tangent.Y, size) is not { } classic) return;
                path.MoveTo(tip); path.LineTo(classic.LeftBase); path.QuadTo(classic.BackCurveControl, classic.RightBase); path.Close();
                break;
        }
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);
    }

    /// <summary>순서 번호의 원과 꼬리를 합쳐 내부 경계선 없이 그립니다.</summary>
    private static void DrawNumber(SKCanvas canvas, NumberAnnotation annotation)
    {
        using var body = new SKPath();
        body.AddOval(annotation.GetBounds());
        using var tail = CreateNumberTail(annotation);
        using var outline = tail == null ? new SKPath(body) : body.Op(tail, SKPathOp.Union);
        if (outline == null) throw new InvalidOperationException("순서 번호의 꼬리 합성에 실패했습니다.");
        DrawShape(canvas, outline, annotation);
        DrawTextBlock(canvas, annotation.DisplayText, annotation.GetBounds(), "Segoe UI", annotation.FontSize * 0.6f,
            annotation.IsBold, false, annotation.TextColor, TextHorizontalAlignment.Center, 0);
    }

    /// <summary>원본 순서 번호 도우미에서 삼각형 또는 화살표 꼬리를 생성합니다.</summary>
    private static SKPath? CreateNumberTail(NumberAnnotation annotation)
    {
        if (annotation.TailStyle == StepTailStyle.Arrow)
        {
            return annotation.TryGetArrowTailOutline(out var a, out var b, out var c, out var d, out var e, out var f, out var g)
                ? Polygon(a, b, c, d, e, f, g) : null;
        }
        return annotation.TryGetTailPolygon(out var start, out var tip, out var end) ? Polygon(start, tip, end) : null;
    }

    /// <summary>원본 말풍선 몸체와 꼬리 외곽선 및 내부 텍스트를 그립니다.</summary>
    private static void DrawBalloon(SKCanvas canvas, SpeechBalloonAnnotation annotation)
    {
        var bounds = annotation.GetBounds();
        bounds.Right = bounds.Left + Math.Max(20, bounds.Width);
        bounds.Bottom = bounds.Top + Math.Max(20, bounds.Height);
        using var body = new SKPath();
        float radius = Math.Clamp(annotation.CornerRadius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        body.AddRoundRect(bounds, radius, radius);
        using var tail = annotation.TryGetTailPolygon(out var start, out var tip, out var end) ? Polygon(start, tip, end) : null;
        using var outline = tail == null ? new SKPath(body) : body.Op(tail, SKPathOp.Union);
        if (outline == null) throw new InvalidOperationException("말풍선의 꼬리 합성에 실패했습니다.");
        DrawShape(canvas, outline, annotation);
        DrawTextBlock(canvas, annotation.Text, bounds, annotation.FontFamily, annotation.FontSize, annotation.IsBold,
            annotation.IsItalic, annotation.TextColor, annotation.HorizontalAlignment, 12);
    }

    /// <summary>전달된 점을 차례로 연결하여 닫힌 경로를 생성합니다.</summary>
    private static SKPath Polygon(params SKPoint[] points)
    {
        var path = new SKPath();
        path.MoveTo(points[0]);
        foreach (var point in points.Skip(1)) path.LineTo(point);
        path.Close();
        return path;
    }
}
