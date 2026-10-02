namespace EzShot.Core.VideoEditing;

public enum VideoEffectKind { Rectangle, Ellipse, Line, Arrow, Text, Mosaic, Blur }
public sealed record VideoEffectStyle(string StrokeColor = "#FFFF453A", string FillColor = "#00FFFFFF",
    double StrokeWidth = 4, double Opacity = 1, double FontSize = 32, string FontFamily = "Noto Sans KR",
    string Text = "", string TextAlignment = "Left", double Strength = 16, bool EllipseMask = false,
    bool ArrowAtStart = false, bool ArrowAtEnd = true);
public sealed record VideoEffect(Guid Id, Guid TrackId, VideoEffectKind Kind, TimeSpan Start, TimeSpan End,
    double X, double Y, double Width, double Height, VideoEffectStyle Style, bool IsVisible = true,
    bool FlipX = false, bool FlipY = false);
public sealed record VideoEffectTrack(Guid Id, string Name, bool IsVisible = true);
