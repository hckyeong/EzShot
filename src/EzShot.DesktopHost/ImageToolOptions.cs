using System.Globalization;
using System.Text.Json;
using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.ImageEffects;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;

namespace EzShot.DesktopHost;

internal static class ImageInput
{
    // 선택 속성이 존재하지 않으면 명시한 기본값으로 회복합니다.
    internal static JsonElement Get(JsonElement args, string key) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var value)
        ? value : default;

    // 작은 메타데이터 문자열의 종류와 최대 길이를 검사합니다.
    internal static string String(JsonElement args, string key, int limit = 32767, string? fallback = null)
    {
        var value = Get(args, key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined && fallback is not null) return fallback;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && text.Length <= limit && !text.Contains('\0')) return text;
        throw new ArgumentException($"'{key}' 입력값이 올바르지 않습니다.");
    }

    // 부동 소수점 입력은 유한한 값만 받습니다.
    internal static double Number(JsonElement args, string key, double? fallback = null)
    {
        var value = Get(args, key);
        if (value.ValueKind == JsonValueKind.Undefined && fallback.HasValue) return fallback.Value;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{key}' 숫자 입력이 올바르지 않습니다.");
    }

    // 편집기의 세대와 캔버스의 여백을 정수로 읽습니다.
    internal static long Integer(JsonElement args, string key)
    {
        var value = Get(args, key);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var integer)) return integer;
        throw new ArgumentException($"'{key}' 정수 입력이 올바르지 않습니다.");
    }

    // 선택적 불리언은 켜진 값만 참으로 해석합니다.
    internal static bool Flag(JsonElement args, string key) => Get(args, key).ValueKind == JsonValueKind.True;

    // 포인터 좌표가 실제 작업 영역과 여백 한도 안에 있는지 확인합니다.
    internal static SKPoint Point(JsonElement args)
    {
        double x = Number(args, "x"), y = Number(args, "y");
        if (Math.Abs(x) > 98_304 || Math.Abs(y) > 98_304) throw new ArgumentOutOfRangeException(nameof(args), "이미지 좌표가 너무 멉니다.");
        return new((float)x, (float)y);
    }

    // 알 수 없는 항목을 다른 기록으로 바꾸지 않도록 식별자를 검증합니다.
    internal static Guid? Id(JsonElement args, string key = "id")
    {
        var value = Get(args, key);
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id)) return id;
        throw new ArgumentException("캡처 식별자가 올바르지 않습니다.");
    }
}

internal sealed record ImageParameter(string Key, string Label, string Kind, object Value,
    double? Min = null, double? Max = null, double? Step = null, string[]? Choices = null, bool Folder = false)
{
    // 도구 옵션은 기존 UI의 값과 수치 범위만 통과합니다.
    internal object Read(JsonElement value)
    {
        if (Kind is "number" or "slider" && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) &&
            double.IsFinite(number) && number >= Min && number <= Max) return number;
        if (Kind == "check" && value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= 32767 } text && !text.Contains('\0'))
        {
            if (Kind is "text" or "file") return text;
            if (Kind == "choice" && Choices?.Contains(text, StringComparer.Ordinal) == true) return text;
            if (Kind == "color" && SKColor.TryParse(text, out _)) return text;
        }
        throw new ArgumentException($"'{Label}' 설정값이 올바르지 않습니다.");
    }
}

internal static class ImageToolOptions
{
    internal static readonly ImageParameter[] Common =
    [
        new("color", "색상", "color", "#FFE5484D"),
        new("thickness", "선 굵기", "number", 4, 1, 128, 1),
        new("fontSize", "글자 크기", "number", 24, 1, 512, 1)
    ];

    // 기존 편집기의 도구별 레이블·형식·기본값을 HTML 입력에 같은 의미로 전달합니다.
    internal static ImageParameter[] For(string tool, int width, int height)
    {
        ImageParameter Choice(string key, string label, params string[] items) => new(tool + "." + key, label, "choice", items[0], Choices: items);
        ImageParameter Number(string key, string label, double value, double min, double max) => new(tool + "." + key, label, "number", value, min, max, 1);
        ImageParameter Color(string key, string label) => new(tool + "." + key, label, "color", "#FFFFFFFF");
        return tool switch
        {
            "Rectangle" or "Ellipse" => [Choice("fill", "채우기", "없음", "단색")],
            "Arrow" => [Choice("arrowhead", "화살촉", "끝에 표시", "양쪽에 표시")],
            "Text" or "SpeechBalloon" => [Choice("alignment", "정렬", "왼쪽", "가운데", "오른쪽"), new(tool + ".fontFamily", "글꼴", "text", "Noto Sans KR")],
            "Step" => [Number("number", "시작 번호", 1, 1, 999)],
            "Emoji" => [Choice("emoji", "이모지", "미소", "확인", "주의", "별"), Number("size", "크기", 48, 8, 256)],
            "Cursor" => [Choice("cursor", "모양", "화살표", "손 모양", "텍스트 커서"), Number("size", "크기", 48, 8, 256)],
            "Highlight" => [Number("opacity", "불투명도 (%)", 35, 1, 100)],
            "Blur" => [Number("strength", "흐림 강도", 10, 1, 100)],
            "Pixelate" => [Number("blockSize", "모자이크 크기 (px)", 12, 2, 100)],
            "Magnify" => [Number("scale", "확대 배율", 2, 1, 10)],
            "Spotlight" => [Number("darkness", "주변 어둡기 (%)", 60, 0, 100)],
            "Crop" => [Choice("ratio", "비율", "자유", "원본", "1:1", "16:9", "4:3")],
            "CutOut" => [Choice("direction", "제거 방향", "가로 구간", "세로 구간")],
            "Rotate" => [Choice("angle", "각도", "오른쪽 90°", "왼쪽 90°", "180°")],
            "Flip" => [Choice("direction", "방향", "좌우", "상하")],
            "Resize" => [Number("width", "너비 (px)", width, 1, 32768), Number("height", "높이 (px)", height, 1, 32768), Choice("ratio", "비율", "원본 비율 유지", "자유")],
            "CanvasSize" => [Number("width", "너비 (px)", width, 1, 32768), Number("height", "높이 (px)", height, 1, 32768)],
            "AutoCrop" => [Number("tolerance", "색상 허용 범위", 10, 0, 100)],
            "Background" => [Choice("background", "배경", "단색", "그라데이션", "투명"), Color("color", "배경색"), Color("color2", "보조 색상")],
            "BucketFill" => [Color("color", "채우기 색"), Number("tolerance", "허용 범위", 32, 0, 255), Number("opacity", "불투명도 (%)", 100, 0, 100), Choice("region", "범위", "인접 영역", "같은 색 전체")],
            "Padding" => [Number("padding", "여백 (px)", 24, 0, 512)],
            "RoundedCorners" => [Number("radius", "반경 (px)", 16, 0, 256)],
            "Shadow" => [Number("blur", "그림자 흐림", 24, 0, 100), Number("opacity", "불투명도 (%)", 40, 0, 100)],
            _ => []
        };
    }

    // 도구 목록과 실제 ShareX 효과의 원본 메타데이터를 직렬화합니다.
    internal static object Catalog() => new
    {
        ImageEditorUiCatalog.Groups, ImageEditorUiCatalog.Tools, common = Common,
        parameters = ImageEditorUiCatalog.Tools.ToDictionary(tool => tool.Id, tool => For(tool.Id, 1, 1)),
        effects = ShareXEffectCatalog.All.Select(effect => new
        {
            effect.Id, effect.Name, effect.Category, parameters = effect.Parameters.Select(Describe).ToArray()
        }).ToArray()
    };

    // 효과 매개변수는 원본의 타입, 기본값과 허용 범위를 보존합니다.
    private static ImageParameter Describe(EffectParameter parameter)
    {
        var label = ShareXEffectCatalog.Localize(parameter.Label);
        return parameter switch
        {
            SliderEffectParameter p => new(p.Key, label, "slider", p.DefaultValue, p.Minimum, p.Maximum, Math.Max(.001, p.TickFrequency)),
            NumericEffectParameter p => new(p.Key, label, "number", p.DefaultValue, (double)p.Minimum, (double)p.Maximum, (double)p.Increment),
            CheckboxEffectParameter p => new(p.Key, label, "check", p.DefaultValue),
            EnumEffectParameter p => new(p.Key, label, "enum", p.DefaultIndex, Choices: p.Options.Select(option => ShareXEffectCatalog.Localize(option.Label)).ToArray()),
            ColorEffectParameter p => new(p.Key, label, "color", $"#{p.DefaultValue.Alpha:X2}{p.DefaultValue.Red:X2}{p.DefaultValue.Green:X2}{p.DefaultValue.Blue:X2}"),
            TextEffectParameter p => new(p.Key, label, "text", p.DefaultValue),
            FilePathEffectParameter p => new(p.Key, label, "file", p.DefaultValue, Folder: p.Key == "image_folder"),
            _ => throw new NotSupportedException("지원하지 않는 효과 설정입니다.")
        };
    }

    // 실제 효과만 생성하며 열거형 인덱스는 엔진이 보유한 원래 값으로 바꿉니다.
    internal static ImageEffect CreateEffect(string id, JsonElement values)
    {
        var effect = ShareXEffectCatalog.Find(id) ?? throw new ArgumentException("알 수 없는 이미지 효과입니다.");
        var options = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in effect.Parameters)
        {
            var value = ImageInput.Get(values, parameter.Key);
            if (value.ValueKind == JsonValueKind.Undefined) continue;
            if (parameter is EnumEffectParameter choice)
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var index) || index < 0 || index >= choice.Options.Count)
                    throw new ArgumentException("효과 목록에서 값을 선택하세요.");
                options.Add(parameter.Key, choice.Options[index].Value);
            }
            else
            {
                var description = Describe(parameter);
                options.Add(parameter.Key, description.Read(value));
            }
        }
        return effect.Create(options);
    }
}
