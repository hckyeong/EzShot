using EzShot.Core.Settings;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.Windowing;

public sealed class NativeVideoPreferencesTests
{
    // 영상 기본값의 경계·비정상 실수를 이전 보정식과 비교하고 다른 설정을 보존합니다.
    [Fact]
    public void VideoDefaultsMatchPreviousPolicy()
    {
        foreach (var number in new[] { double.NaN, double.NegativeInfinity, -1, -0d, .1, 1, 8, 50, 100, 240, 256, 1000, 4000, 4001, double.MaxValue })
        foreach (var integer in new[] { int.MinValue, 0, 1, 2, 3, 240, int.MaxValue })
        {
            var original = new EditorPreferences
            {
                VideoStyle = new(StrokeWidth: number, Opacity: number, FontSize: number, Strength: number, Text: "이전 내용", FontFamily: "다른 폰트",
                    TextAlignment: "Center", EllipseMask: true, ArrowAtStart: true, ArrowAtEnd: false),
                TimelineHeight = number, ExportFps = number, ExportMbps = number, RecordingExportMbps = number,
                ExportPreset = integer, ExportFormat = integer, ExportScale = integer, ExportPalette = integer,
                RecordingExportFormat = integer, RecordingExportScale = integer, RecordingExportPalette = integer, RecordingExportFps = integer,
                ExportDirectory = "내보내기", RecordingSaveDirectory = "녹화", RecordingLibraryDirectory = "목록", Snap = false, PreserveAspect = false,
                ImageNumbers = new() { ["fontSize"] = 27 }, ImageChoices = new() { ["Text.fontFamily"] = "기존 이미지 폰트" }, ImageColors = new() { ["color"] = "#112233" }
            };
            var actual = EditorPreferences.Normalize(original);
            var expectedStyle = original.VideoStyle with { Text = "", FontFamily = "Noto Sans KR", EllipseMask = false,
                StrokeWidth = Range(number, 0, 1000, 4), Opacity = Range(number, 0, 1, 1),
                FontSize = Range(number, 1, 1000, 32), Strength = Range(number, 1, 256, 16) };
            Assert.Equal(expectedStyle, actual.VideoStyle);
            Assert.Equal(BitConverter.DoubleToInt64Bits(expectedStyle.StrokeWidth), BitConverter.DoubleToInt64Bits(actual.VideoStyle.StrokeWidth));
            Assert.Equal(Range(number, 100, 4000, 252), actual.TimelineHeight);
            Assert.Equal(Range(number, 1, 240, 0), actual.ExportFps);
            Assert.Equal(Range(number, .1, 200, 8), actual.ExportMbps);
            Assert.Equal(Range(number, 1, 50, 0), actual.RecordingExportMbps);
            Assert.Equal(Math.Clamp(integer, 0, 1), actual.ExportPreset);
            Assert.Equal(Math.Clamp(integer, 0, 1), actual.ExportFormat);
            Assert.Equal(Math.Clamp(integer, 0, 2), actual.ExportScale);
            Assert.Equal(Math.Clamp(integer, 0, 3), actual.ExportPalette);
            Assert.Equal(Math.Clamp(integer, 0, 1), actual.RecordingExportFormat);
            Assert.Equal(Math.Clamp(integer, 0, 2), actual.RecordingExportScale);
            Assert.Equal(Math.Clamp(integer, 0, 2), actual.RecordingExportPalette);
            Assert.Equal(Math.Clamp(integer, 0, 240), actual.RecordingExportFps);
            Assert.Equal(original.ExportDirectory, actual.ExportDirectory);
            Assert.Equal(original.RecordingSaveDirectory, actual.RecordingSaveDirectory);
            Assert.Equal(original.RecordingLibraryDirectory, actual.RecordingLibraryDirectory);
            Assert.False(actual.Snap); Assert.False(actual.PreserveAspect);
            Assert.Equal(original.ImageNumbers, actual.ImageNumbers);
            Assert.Equal(original.ImageChoices, actual.ImageChoices);
            Assert.Equal(original.ImageColors, actual.ImageColors);
        }
    }

    // 널·비ASCII·대소문자·잘못된 정렬을 포함해 색상과 기본 글꼴 계약을 비교합니다.
    [Fact]
    public void VideoColorsAndAlignmentKeepExactValidation()
    {
        var defaults = new VideoEffectStyle();
        foreach (var color in new string?[] { null, "", "#abcdef", "#01AbCdEF", "#１２３４５６", "#ＧＧＧＧＧＧ", "#12\0abc", "#12345", "#1234567", "#xyzxyz" })
        foreach (var alignment in new string?[] { null, "Left", "Center", "Right", "center", "가운데", "" })
        {
            var actual = EditorPreferences.Normalize(new() { VideoStyle = new(StrokeColor: color!, FillColor: color!, TextAlignment: alignment!) }).VideoStyle;
            var valid = color is not null && color.Length is 7 or 9 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
            Assert.Equal(valid ? color : defaults.StrokeColor, actual.StrokeColor);
            Assert.Equal(valid ? color : defaults.FillColor, actual.FillColor);
            Assert.Equal(alignment is "Left" or "Center" or "Right" ? alignment : "Left", actual.TextAlignment);
        }
        Assert.Equal(defaults, EditorPreferences.Normalize(new() { VideoStyle = null! }).VideoStyle);
    }

    // 이전 영상 설정의 범위 보정식을 독립 비교 기준으로 보존합니다.
    private static double Range(double value, double min, double max, double fallback) => double.IsFinite(value) && value >= min && value <= max ? value : fallback;
}
