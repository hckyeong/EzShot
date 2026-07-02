using EzShot.Core.Settings;

namespace EzShot.App.Services;

public sealed record HotkeyRegistrationFailure(AppCommandKind CommandKind, HotkeyGesture Gesture);
