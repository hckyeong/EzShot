using System.Text.Json;
using EzShot.Core.Settings;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private static readonly HashSet<string> ImageColorNames = ["color", "Background.color", "Background.color2", "BucketFill.color"];

    // 설치 폴더의 SID별 편집기 환경설정에서 이미지 도구 기본값만 반환합니다.
    private Dictionary<string, object> GetImagePreferences()
    {
        var preferences = Preferences;
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, number) in preferences.ImageNumbers) values.Add(key, number);
        foreach (var (key, choice) in preferences.ImageChoices) values.Add(key, choice);
        foreach (var (key, color) in preferences.ImageColors) values.Add(key, color);
        return values;
    }

    // 여러 속성 변경을 기존 타입별 허용 목록과 원자 저장 정책을 통해 한 번 병합합니다.
    private async Task<HostResponse> SaveImagePreferencesAsync(JsonElement args, CancellationToken token)
    {
        var changes = ImageInput.Get(args, "values");
        if (changes.ValueKind != JsonValueKind.Object || changes.EnumerateObject().Take(65).Count() > 64)
            throw new ArgumentException("이미지 기본 설정이 올바르지 않습니다.");
        await ChangePreferencesAsync(previous =>
        {
            var numbers = new Dictionary<string, double>(previous.ImageNumbers);
            var choices = new Dictionary<string, string>(previous.ImageChoices);
            var colors = new Dictionary<string, string>(previous.ImageColors);
            foreach (var property in changes.EnumerateObject())
            {
                var key = property.Name;
                var value = property.Value;
                if (EditorPreferences.NumberRanges.TryGetValue(key, out var range) &&
                    value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) &&
                    double.IsFinite(number) && number >= range.Min && number <= range.Max)
                    numbers[key] = number;
                else if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 128 } text)
                {
                    if (EditorPreferences.Choices.TryGetValue(key, out var allowed) && (allowed.Length == 0 || allowed.Contains(text)))
                        choices[key] = text;
                    else if (ImageColorNames.Contains(key) && (text.Length is 7 or 9) && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit))
                        colors[key] = text;
                }
            }
            return previous with { ImageNumbers = numbers, ImageChoices = choices, ImageColors = colors };
        }, token);
        return new(GetImagePreferences());
    }
}
