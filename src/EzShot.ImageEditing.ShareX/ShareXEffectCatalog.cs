using System.Globalization;
using ShareX.ImageEditor.Core.ImageEffects;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

// 원본의 효과 등록 기준과 매개변수를 한국어 UI에 연결합니다.
public static class ShareXEffectCatalog
{
    private static readonly Lazy<IReadOnlyList<ShareXEffectDefinition>> Definitions = new(Discover);
    public static IReadOnlyList<ShareXEffectDefinition> All => Definitions.Value;

    // 고정 원본의 효과 식별자로 정의를 찾습니다.
    public static ShareXEffectDefinition? Find(string id) => All.FirstOrDefault(item => item.Id == id);

    // 원본 설정 이름을 검증한 한국어 표시 문자열로 변환합니다.
    public static string Localize(string label) => ShareXEffectLocalization.Translate(label);

    // 원본 DiscoveredEffectRegistry와 같은 생성자 조건으로 실제 효과를 수집합니다.
    private static IReadOnlyList<ShareXEffectDefinition> Discover()
    {
        var definitions = typeof(ImageEffectBase).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                typeof(ImageEffectBase).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => new ShareXEffectDefinition(type))
            .OrderBy(item => item.Category, StringComparer.CurrentCulture)
            .ThenBy(item => item.Name, StringComparer.CurrentCulture).ToArray();
        if (definitions.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Length)
            throw new InvalidOperationException("효과 식별자가 중복되어 있습니다.");
        return Array.AsReadOnly(definitions);
    }
}

// 효과별 원본 설정의 값 범위와 생성 규칙을 보관합니다.
public sealed class ShareXEffectDefinition
{
    private readonly Type _effectType;
    public string Id { get; }
    public string Name { get; }
    public string Category { get; }
    public IReadOnlyList<EffectParameter> Parameters { get; }

    // 실제 효과의 식별자와 매개변수를 읽되 편집 이미지는 변경하지 않습니다.
    internal ShareXEffectDefinition(Type type)
    {
        _effectType = type;
        var effect = (ImageEffectBase)Activator.CreateInstance(type)!;
        Id = effect.Id;
        Name = ShareXEffectLocalization.EffectName(effect.Id);
        Category = effect.Category switch
        {
            ImageEffectCategory.Manipulations => "변형",
            ImageEffectCategory.Adjustments => "색상 조정",
            ImageEffectCategory.Filters => "필터",
            ImageEffectCategory.Drawings => "그리기·꾸미기",
            _ => throw new InvalidOperationException("정의되지 않은 효과 분류입니다.")
        };
        Parameters = Array.AsReadOnly(effect.Parameters.ToArray());
    }

    // 사용자 값을 검증한 뒤 원본 매개변수 적용 함수로 새 효과를 구성합니다.
    public ImageEffectBase Create(IReadOnlyDictionary<string, object?>? values = null)
    {
        if (values is not null && values.Keys.Any(key => !Parameters.Any(parameter => parameter.Key == key)))
            throw new ArgumentException("이 효과에서 지원하지 않는 설정입니다.", nameof(values));
        var effect = (ImageEffectBase)Activator.CreateInstance(_effectType)!;
        foreach (var parameter in Parameters)
        {
            var value = values is not null && values.TryGetValue(parameter.Key, out var supplied)
                ? supplied : GetDefault(parameter);
            parameter.Apply(effect, Validate(parameter, value));
        }
        return effect;
    }

    // 설정 컨트롤의 초기값을 원본 정의에서 읽습니다.
    public static object GetDefault(EffectParameter parameter) => parameter switch
    {
        SliderEffectParameter value => value.DefaultValue,
        NumericEffectParameter value => value.DefaultValue,
        CheckboxEffectParameter value => value.DefaultValue,
        EnumEffectParameter value => value.Options[value.DefaultIndex].Value,
        ColorEffectParameter value => value.DefaultValue,
        TextEffectParameter value => value.DefaultValue,
        FilePathEffectParameter value => value.DefaultValue,
        _ => throw new NotSupportedException("지원하지 않는 효과 설정 유형입니다.")
    };

    // 범위를 벗어난 수치와 잘못된 색상·선택·파일 입력을 실행 전에 거절합니다.
    private static object Validate(EffectParameter parameter, object? value)
    {
        var label = ShareXEffectCatalog.Localize(parameter.Label);
        switch (parameter)
        {
            case SliderEffectParameter slider:
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (!double.IsFinite(number) || number < slider.Minimum || number > slider.Maximum)
                    throw new ArgumentOutOfRangeException(parameter.Key, $"{label}: {slider.Minimum}~{slider.Maximum} 범위의 값을 입력하세요.");
                return number;
            case NumericEffectParameter numeric:
                var decimalValue = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                if (decimalValue < numeric.Minimum || decimalValue > numeric.Maximum)
                    throw new ArgumentOutOfRangeException(parameter.Key, $"{label}: {numeric.Minimum}~{numeric.Maximum} 범위의 값을 입력하세요.");
                return decimalValue;
            case CheckboxEffectParameter:
                return value is bool boolean ? boolean : throw new ArgumentException($"{label}: 선택 값을 확인하세요.");
            case EnumEffectParameter choice:
                return choice.Options.FirstOrDefault(option => Equals(option.Value, value))?.Value
                    ?? throw new ArgumentException($"{label}: 목록의 값을 선택하세요.");
            case ColorEffectParameter:
                if (value is SKColor color) return color;
                if (value is string text && SKColor.TryParse(text, out var parsedColor)) return parsedColor;
                throw new ArgumentException($"{label}: 올바른 색상 값을 입력하세요.");
            case TextEffectParameter:
                return value as string ?? throw new ArgumentException($"{label}: 문자를 입력하세요.");
            case FilePathEffectParameter:
                if (value is not string path || string.IsNullOrWhiteSpace(path))
                    throw new ArgumentException($"{label}: 사용할 파일을 선택하세요.");
                var expanded = Environment.ExpandEnvironmentVariables(path);
                if (parameter.Key == "image_folder")
                {
                    if (!Directory.Exists(expanded)) throw new ArgumentException($"{label}: 폴더를 찾을 수 없습니다.");
                    if (!Directory.EnumerateFiles(expanded).Any(file => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }
                        .Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)))
                        throw new ArgumentException($"{label}: 이미지가 있는 폴더를 선택하세요.");
                    return expanded;
                }
                if (!File.Exists(expanded)) throw new ArgumentException($"{label}: 파일을 찾을 수 없습니다.");
                using (var bitmap = SKBitmap.Decode(expanded))
                {
                    if (bitmap is null) throw new ArgumentException($"{label}: 읽을 수 있는 이미지 파일을 선택하세요.");
                }
                return expanded;
            default:
                throw new NotSupportedException("지원하지 않는 효과 설정 유형입니다.");
        }
    }

    // 목록 컨트롤에는 한국어 효과 이름을 표시합니다.
    public override string ToString() => Name;
}
