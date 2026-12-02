using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Settings;

public sealed record EditorPreferences
{
    public int SchemaVersion { get; init; } = 1;
    public Dictionary<string, double> ImageNumbers { get; init; } = new();
    public Dictionary<string, string> ImageChoices { get; init; } = new();
    public Dictionary<string, string> ImageColors { get; init; } = new();
    public VideoEffectStyle VideoStyle { get; init; } = new();
    public bool Snap { get; init; } = true;
    public bool PreserveAspect { get; init; } = true;
    public double TimelineHeight { get; init; } = 252;
    public int ExportPreset { get; init; }
    public int ExportFormat { get; init; }
    public int ExportScale { get; init; }
    public double ExportFps { get; init; }
    public double ExportMbps { get; init; } = 8;
    public int ExportPalette { get; init; }
    public string? ExportDirectory { get; init; }
    public string? RecordingSaveDirectory { get; init; }
    public string? RecordingLibraryDirectory { get; init; }
    public int RecordingExportFormat { get; init; }
    public int RecordingExportScale { get; init; }
    public int RecordingExportFps { get; init; }
    public int RecordingExportPalette { get; init; }
    public double RecordingExportMbps { get; init; }

    public static readonly IReadOnlyDictionary<string, (double Min, double Max)> NumberRanges = new Dictionary<string, (double, double)>
    {
        ["thickness"] = (1, 100), ["fontSize"] = (1, 1000), ["Step.number"] = (1, 999),
        ["Emoji.size"] = (8, 256), ["Cursor.size"] = (8, 256), ["Highlight.opacity"] = (1, 100),
        ["Blur.strength"] = (1, 100), ["Pixelate.blockSize"] = (2, 100), ["Magnify.scale"] = (1, 10),
        ["Spotlight.darkness"] = (0, 100), ["AutoCrop.tolerance"] = (0, 100),
        ["BucketFill.tolerance"] = (0, 255), ["BucketFill.opacity"] = (0, 100),
        ["Padding.padding"] = (0, 512), ["RoundedCorners.radius"] = (0, 256),
        ["Shadow.blur"] = (0, 100), ["Shadow.opacity"] = (0, 100)
    };
    public static readonly IReadOnlyDictionary<string, string[]> Choices = new Dictionary<string, string[]>
    {
        ["Rectangle.fill"] = ["없음", "단색"], ["Ellipse.fill"] = ["없음", "단색"],
        ["Arrow.arrowhead"] = ["끝에 표시", "양쪽에 표시"],
        ["Text.alignment"] = ["왼쪽", "가운데", "오른쪽"], ["SpeechBalloon.alignment"] = ["왼쪽", "가운데", "오른쪽"],
        ["Text.fontFamily"] = [], ["SpeechBalloon.fontFamily"] = [],
        ["Emoji.emoji"] = ["미소", "확인", "주의", "별"], ["Cursor.cursor"] = ["화살표", "손 모양", "텍스트 커서"],
        ["Crop.ratio"] = ["자유", "원본", "1:1", "16:9", "4:3"],
        ["Background.background"] = ["단색", "그라데이션", "투명"], ["BucketFill.region"] = ["인접 영역", "같은 색 전체"]
    };
    private static readonly string[] ColorKeys = ["color", "Background.color", "Background.color2", "BucketFill.color"];

    // 영상 설정은 Rust 정책으로 보정하고 이미지 편집의 기존 옵션·색상 규칙은 유지합니다.
    public static EditorPreferences Normalize(EditorPreferences value)
    {
        var style = value.VideoStyle ?? new();
        var defaults = new VideoEffectStyle();
        var video = NativeVideoSettingsPolicy.Normalize(new()
        {
            StrokeWidth = style.StrokeWidth, Opacity = style.Opacity, FontSize = style.FontSize, Strength = style.Strength,
            TimelineHeight = value.TimelineHeight, ExportFps = value.ExportFps, ExportMbps = value.ExportMbps,
            RecordingMbps = value.RecordingExportMbps, ExportPreset = value.ExportPreset, ExportFormat = value.ExportFormat,
            ExportScale = value.ExportScale, ExportPalette = value.ExportPalette, RecordingFormat = value.RecordingExportFormat,
            RecordingScale = value.RecordingExportScale, RecordingPalette = value.RecordingExportPalette, RecordingFps = value.RecordingExportFps
        }, style.StrokeColor, style.FillColor, style.TextAlignment);
        return value with
        {
            ImageNumbers = (value.ImageNumbers ?? new()).Where(p => NumberRanges.TryGetValue(p.Key, out var range) && double.IsFinite(p.Value) && p.Value >= range.Min && p.Value <= range.Max).ToDictionary(p => p.Key, p => p.Value),
            ImageChoices = (value.ImageChoices ?? new()).Where(p => Choices.TryGetValue(p.Key, out var options) && !string.IsNullOrWhiteSpace(p.Value) && p.Value.Length <= 128 && (options.Length == 0 || options.Contains(p.Value))).ToDictionary(p => p.Key, p => p.Value),
            ImageColors = (value.ImageColors ?? new()).Where(p => ColorKeys.Contains(p.Key) && IsColor(p.Value)).ToDictionary(p => p.Key, p => p.Value),
            VideoStyle = style with { Text = "", FontFamily = "Noto Sans KR", EllipseMask = false,
                StrokeColor = video.StrokeValid != 0 ? style.StrokeColor : defaults.StrokeColor,
                FillColor = video.FillValid != 0 ? style.FillColor : defaults.FillColor,
                StrokeWidth = video.StrokeWidth, Opacity = video.Opacity, FontSize = video.FontSize, Strength = video.Strength,
                TextAlignment = video.Alignment switch { 1 => "Center", 2 => "Right", _ => "Left" } },
            TimelineHeight = video.TimelineHeight,
            ExportPreset = video.ExportPreset, ExportFormat = video.ExportFormat,
            ExportScale = video.ExportScale, ExportFps = video.ExportFps,
            ExportMbps = video.ExportMbps, ExportPalette = video.ExportPalette,
            RecordingExportFormat = video.RecordingFormat, RecordingExportScale = video.RecordingScale,
            RecordingExportPalette = video.RecordingPalette, RecordingExportFps = video.RecordingFps,
            RecordingExportMbps = video.RecordingMbps
        };
    }

    // 색상은 실행 내용이 없는 6·8자리 16진수만 허용한다.
    private static bool IsColor(string? value) => value is not null && (value.Length == 7 || value.Length == 9) && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
}
