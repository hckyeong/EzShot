namespace EzShot.Core.Settings;

public sealed record HotkeyGesture(bool Ctrl, bool Shift, bool Alt, bool Win, string Key)
{
    public static HotkeyGesture None { get; } = new(false, false, false, false, string.Empty);

    public bool IsAssigned => !string.IsNullOrWhiteSpace(Key);

    public string DisplayText
    {
        get
        {
            if (!IsAssigned)
            {
                return string.Empty;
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

            parts.Add(Key.Trim().ToUpperInvariant());

            return string.Join(" + ", parts);
        }
    }
}
