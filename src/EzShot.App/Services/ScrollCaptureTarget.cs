using System.Collections.ObjectModel;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public enum ScrollCaptureTargetSource
{
    UiaDocument,
    NativeScrollBar
}

/// <summary>창 신원과 확인한 스크롤 본문 경계를 분리해 보관합니다.</summary>
public sealed class ScrollCaptureTarget
{
    public UnitRegionSelectionResult WindowSelection { get; }
    public ScreenRect CaptureBounds { get; }
    public long Generation { get; }
    public ReadOnlyCollection<int> RuntimeId { get; }
    public int AutomationProcessId { get; }
    public ScrollCaptureTargetSource Source { get; }
    public nint NativeScrollWindowHandle { get; }
    public string SupportEvidence { get; }

    // 검증된 본문 정보만 복사하고 네이티브 접근성 객체는 보관하지 않습니다.
    internal ScrollCaptureTarget(UnitRegionSelectionResult windowSelection, ScreenRect captureBounds,
        long generation, int[] runtimeId, int automationProcessId = 0,
        ScrollCaptureTargetSource source = ScrollCaptureTargetSource.UiaDocument)
    {
        WindowSelection = windowSelection;
        CaptureBounds = captureBounds;
        Generation = generation;
        RuntimeId = Array.AsReadOnly((int[])runtimeId.Clone());
        AutomationProcessId = automationProcessId;
        Source = source;
        NativeScrollWindowHandle = source == ScrollCaptureTargetSource.NativeScrollBar ? windowSelection.WindowHandle : nint.Zero;
        SupportEvidence = source == ScrollCaptureTargetSource.NativeScrollBar
            ? "표준 세로 스크롤바·유효 스크롤 범위·실제 클라이언트 경계·창 신원 확인"
            : "UIA 웹 문서 루트·세로 스크롤 패턴·물리 경계·창 소유 관계 확인";
    }

    // 표시한 창과 본문을 유지한 채 본문 안의 최종 클릭 위치만 반영합니다.
    public ScrollCaptureTarget WithWindowSelection(UnitRegionSelectionResult selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.WindowHandle != WindowSelection.WindowHandle
            || selection.RootWindowHandle != WindowSelection.RootWindowHandle
            || selection.WindowProcessId != WindowSelection.WindowProcessId
            || selection.RootProcessId != WindowSelection.RootProcessId
            || selection.Candidate.Bounds != WindowSelection.Candidate.Bounds
            || selection.InputPoint.X < CaptureBounds.X || selection.InputPoint.Y < CaptureBounds.Y
            || selection.InputPoint.X >= (long)CaptureBounds.X + CaptureBounds.Width
            || selection.InputPoint.Y >= (long)CaptureBounds.Y + CaptureBounds.Height)
            throw new ArgumentException("최종 클릭 위치가 표시한 스크롤 본문과 일치하지 않습니다.", nameof(selection));
        return new ScrollCaptureTarget(selection, CaptureBounds, Generation, RuntimeId.ToArray(), AutomationProcessId, Source);
    }
}

/// <summary>지원하지 않거나 확인하지 못한 대상을 창 전체로 대체하지 않는 탐지 결과입니다.</summary>
public sealed record ScrollCaptureTargetResolution(ScrollCaptureTarget? Target, string? FailureReason)
{
    public bool IsSupported => Target is not null;
}
