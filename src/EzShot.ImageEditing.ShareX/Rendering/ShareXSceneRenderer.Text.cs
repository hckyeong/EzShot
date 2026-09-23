// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
// 원본 OutlinedTextControl.cs와 SpeechBalloonControl.cs의 여백·정렬·외곽선 규칙을 이식했습니다.
using System.Globalization;
using System.Text;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    // 출력과 같은 글꼴 조판·줄 높이·여백으로 텍스트의 원본 픽셀 경계를 맞춥니다.
    internal static void FitTextBounds(TextAnnotation annotation)
    {
        using var style = new SKFontStyle(annotation.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal, annotation.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(annotation.FontFamily) ? "Segoe UI" : annotation.FontFamily, style);
        using var font = new SKFont(typeface, Math.Max(1, annotation.FontSize)) { Edging = SKFontEdging.Antialias, Subpixel = true };
        var lines = annotation.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var padding = 8 + annotation.StrokeWidth;
        var width = MathF.Ceiling(lines.Max(line => MeasureText(line, font, style))) + padding * 2 + 1;
        var metrics = font.Metrics;
        var height = MathF.Ceiling((metrics.Descent - metrics.Ascent + metrics.Leading) * lines.Length) + padding * 2;
        if (!float.IsFinite(width) || !float.IsFinite(height)) throw new InvalidOperationException("텍스트 크기를 계산할 수 없습니다.");
        var bounds = annotation.GetBounds();
        annotation.StartPoint = new SKPoint(bounds.Left, bounds.Top);
        annotation.EndPoint = annotation.StartPoint + new SKPoint(Math.Max(10, width), Math.Max(10, height));
    }

    /// <summary>텍스트 주석 경계에서 자르고 외곽선을 먼저 그린 다음 본문을 채웁니다.</summary>
    private static void DrawTextAnnotation(SKCanvas canvas, TextAnnotation annotation)
    {
        int restore = canvas.Save();
        try
        {
            canvas.ClipRect(annotation.GetBounds());
            DrawTextBlock(canvas, annotation.Text, annotation.GetBounds(), annotation.FontFamily, annotation.FontSize,
                annotation.IsBold, annotation.IsItalic, annotation.TextColor, annotation.HorizontalAlignment,
                8 + annotation.StrokeWidth, annotation.StrokeWidth, annotation.StrokeColor);
        }
        finally { canvas.RestoreToCount(restore); }
    }

    /// <summary>유니코드 글꼴 대체와 조판을 적용하여 여러 줄 텍스트를 원본 여백 안에 배치합니다.</summary>
    private static void DrawTextBlock(SKCanvas canvas, string text, SKRect bounds, string family, float size,
        bool bold, bool italic, string color, TextHorizontalAlignment alignment, float padding,
        float outlineWidth = 0, string outlineColor = "#00000000")
    {
        if (string.IsNullOrEmpty(text)) return;
        using var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(family) ? "Segoe UI" : family, style);
        using var font = new SKFont(typeface, Math.Max(1, size)) { Edging = SKFontEdging.Antialias, Subpixel = true };
        var lines = WrapText(text, Math.Max(0, bounds.Width - padding * 2), font, style);
        var metrics = font.Metrics;
        float lineHeight = metrics.Descent - metrics.Ascent + metrics.Leading;
        float textHeight = lineHeight * lines.Count;
        float top = Math.Max(padding, (bounds.Height - textHeight) / 2);
        top = Math.Min(top, Math.Max(padding, bounds.Height - textHeight - padding));
        float baseline = bounds.Top + top - metrics.Ascent;
        using var fill = new SKPaint { Color = SKColor.Parse(color), IsAntialias = true };
        using var outline = new SKPaint { Color = SKColor.Parse(outlineColor), IsAntialias = true,
            Style = SKPaintStyle.Stroke, StrokeWidth = outlineWidth, StrokeJoin = SKStrokeJoin.Round };
        foreach (var line in lines)
        {
            float width = MeasureText(line, font, style);
            float available = Math.Max(0, bounds.Width - padding * 2);
            float x = bounds.Left + padding + (alignment switch
            {
                TextHorizontalAlignment.Center => (available - width) / 2,
                TextHorizontalAlignment.Right => available - width, _ => 0
            });
            foreach (var run in GetFontRuns(line, font, style))
            {
                using (run)
                {
                    using var shaper = new SKShaper(run.Font.Typeface);
                    if (outlineWidth > 0 && outline.Color.Alpha > 0)
                        canvas.DrawShapedText(shaper, run.Text, x, baseline, SKTextAlign.Left, run.Font, outline);
                    canvas.DrawShapedText(shaper, run.Text, x, baseline, SKTextAlign.Left, run.Font, fill);
                    x += shaper.Shape(run.Text, run.Font).Width;
                }
            }
            baseline += lineHeight;
        }
    }

    /// <summary>명시적 줄바꿈과 단어 경계를 보존하고 긴 단어는 문자소 경계에서 줄바꿈합니다.</summary>
    private static List<string> WrapText(string text, float maxWidth, SKFont font, SKFontStyle style)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = "";
            var elements = StringInfo.GetTextElementEnumerator(paragraph);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                string candidate = line + element;
                if (maxWidth > 0 && line.Length > 0 && MeasureText(candidate, font, style) > maxWidth)
                {
                    int space = line.LastIndexOf(' ');
                    if (space > 0)
                    {
                        lines.Add(line[..space]);
                        line = line[(space + 1)..] + element;
                    }
                    else
                    {
                        lines.Add(line);
                        line = element;
                    }
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>실제 대체 글꼴과 조판 결과를 사용하여 텍스트 폭을 측정합니다.</summary>
    private static float MeasureText(string text, SKFont font, SKFontStyle style)
    {
        float width = 0;
        foreach (var run in GetFontRuns(text, font, style))
        {
            using (run)
            using (var shaper = new SKShaper(run.Font.Typeface)) width += shaper.Shape(run.Text, run.Font).Width;
        }
        return width;
    }

    /// <summary>글리프가 없는 문자소에 시스템 글꼴을 지정하고 동일 글꼴 구간을 묶습니다.</summary>
    private static IEnumerable<FontRun> GetFontRuns(string text, SKFont font, SKFontStyle style)
    {
        var elements = StringInfo.GetTextElementEnumerator(text);
        var buffer = new StringBuilder();
        SKTypeface? active = null;
        var ownedTypefaces = new HashSet<SKTypeface>(ReferenceEqualityComparer.Instance);
        try
        {
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                SKTypeface selected = font.Typeface;
                foreach (var rune in element.EnumerateRunes())
                {
                    if (rune.Value is 0xFE0F or 0xFE0E or 0x200D) continue;
                    if (font.ContainsGlyphs(rune.ToString())) continue;
                    selected = SKFontManager.Default.MatchCharacter(font.Typeface.FamilyName, style, null, rune.Value)
                        ?? throw new InvalidOperationException($"문자 U+{rune.Value:X}를 표시할 글꼴이 없습니다.");
                    if (!ReferenceEquals(selected, font.Typeface)) ownedTypefaces.Add(selected);
                    break;
                }
                if (active != null && active.Handle != selected.Handle)
                {
                    yield return new FontRun(buffer.ToString(), new SKFont(active, font.Size) { Edging = SKFontEdging.Antialias, Subpixel = true });
                    buffer.Clear();
                }
                active = selected;
                buffer.Append(element);
            }
            if (active != null && buffer.Length > 0)
                yield return new FontRun(buffer.ToString(), new SKFont(active, font.Size) { Edging = SKFontEdging.Antialias, Subpixel = true });
        }
        finally
        {
            foreach (var typeface in ownedTypefaces) typeface.Dispose();
        }
    }

    private sealed record FontRun(string Text, SKFont Font) : IDisposable
    {
        /// <summary>글꼴 구간이 소유한 네이티브 자원을 해제합니다.</summary>
        public void Dispose() => Font.Dispose();
    }
}
