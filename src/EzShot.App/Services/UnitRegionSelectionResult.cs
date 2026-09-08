using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.App.Services;

/// <summary>단위영역 후보와 실제 입력 대상 정보를 함께 보관합니다.</summary>
public sealed record UnitRegionSelectionResult(
    UnitRegionCandidate Candidate,
    nint WindowHandle,
    nint RootWindowHandle,
    uint WindowProcessId,
    uint RootProcessId,
    PointInt32 InputPoint);
