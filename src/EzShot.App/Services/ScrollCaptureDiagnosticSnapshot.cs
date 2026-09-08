using System.Collections.Immutable;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed record ScrollCaptureDiagnosticException(
    string Type, string Message, ImmutableArray<ScrollCaptureDiagnosticException> InnerExceptions)
{
    public ScrollCaptureForegroundState? ForegroundState { get; init; }
    public string? ForegroundStage { get; init; }
    public nint? ExpectedWindow { get; init; }
    public nint? ActualWindow { get; init; }
    public uint? ExpectedProcessId { get; init; }
    public uint? ActualProcessId { get; init; }
}

public sealed record ScrollCaptureDiagnosticSnapshot
{
    public Guid SessionId { get; init; }
    public string BuildIdentifier { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public TimeSpan Elapsed { get; init; }
    public ScrollCaptureStage Stage { get; init; } = ScrollCaptureStage.Selecting;
    public string Location { get; init; } = "영역 선택";
    public ScrollCaptureStage? LastSucceededStage { get; init; }
    public string? FailureLocation { get; init; }
    public bool IsFailure { get; init; }
    public bool IsCanceled { get; init; }
    public bool IsCompleted { get; init; }
    public bool IsPartial { get; init; }
    public int EstimatedJoinCount { get; init; }
    public ScrollCaptureDiagnosticSnapshot? CollectionStop { get; init; }
    public string? FailureCode { get; init; }
    public string? Observation { get; init; }
    public string? NextAction { get; init; }
    public ScrollCaptureDiagnosticException? Exception { get; init; }
    public ScrollCaptureDiagnosticSnapshot? FailureSnapshot { get; init; }
    public ImmutableArray<ScrollCaptureDiagnosticException> CleanupFailures { get; init; } = [];
    public string? SelectionUnavailableReason { get; init; }
    public ScreenRect? Bounds { get; init; }
    public nint? Window { get; init; }
    public nint? RootWindow { get; init; }
    public uint? ProcessId { get; init; }
    public uint? RootProcessId { get; init; }
    public int? InputX { get; init; }
    public int? InputY { get; init; }
    public int WheelCount { get; init; }
    public int FrameCount { get; init; }
    public int OutputHeight { get; init; }
    public int NoMovementCount { get; init; }
    public ImmutableDictionary<string, string> Measurements { get; init; } = ImmutableDictionary<string, string>.Empty;
}
