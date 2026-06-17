using System.Text.Json.Serialization;

namespace EzShot.Core.Settings;

public sealed record HotkeyGesture
{
    public static HotkeyGesture None { get; } = new(false, false, false, false, string.Empty);

    private readonly string _key = string.Empty;

    public HotkeyGesture(bool ctrl, bool shift, bool alt, bool win, string? key)
    {
        Ctrl = ctrl;
        Shift = shift;
        Alt = alt;
        Win = win;
        Key = NormalizeKey(key);
    }

    public bool Ctrl { get; init; }

    public bool Shift { get; init; }

    public bool Alt { get; init; }

    public bool Win { get; init; }

    public string Key
    {
        get => _key;
        init => _key = NormalizeKey(value);
    }

    [JsonIgnore]
    public bool IsAssigned => Key.Length > 0;

    [JsonIgnore]
    public string DisplayText
    {
        get
        {
            if (!IsAssigned)
            {
                return "없음";
            }

            var parts = new List<string>();

            if (Ctrl)
            {
                parts.Add("Ctrl");
            }

            if (Shift)
            {
                parts.Add("Shift");
            }

            if (Alt)
            {
                parts.Add("Alt");
            }

            if (Win)
            {
                parts.Add("Win");
            }

            parts.Add(Key);

            return string.Join(" + ", parts);
        }
    }

    private static string NormalizeKey(string? key)
    {
        var normalizedKey = key?.Trim().ToUpperInvariant() ?? string.Empty;

        if (normalizedKey.Length > 1)
        {
            throw new ArgumentException("단축키 키는 단일 문자만 지원합니다.", nameof(key));
        }

        return normalizedKey;
    }
}
