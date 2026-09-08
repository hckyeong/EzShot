namespace EzShot.App.Services;

public enum ScrollCaptureForegroundState
{
    Target,
    Unavailable,
    UnknownProcess,
    EzShotWindow,
    OtherWindow
}

public sealed class ScrollCaptureForegroundException : InvalidOperationException
{
    public nint ExpectedWindow { get; }
    public nint ActualWindow { get; }
    public uint ExpectedProcessId { get; }
    public uint ActualProcessId { get; }
    public string Stage { get; }
    public ScrollCaptureForegroundState ForegroundState { get; }

    // 사용자 메시지와 별도로 실패 시점의 창 식별자와 호출 단계를 메모리에 보존합니다.
    internal ScrollCaptureForegroundException(
        nint expectedWindow,
        nint actualWindow,
        uint expectedProcessId,
        uint actualProcessId,
        uint currentProcessId,
        string stage)
        : base(GetMessage(Classify(expectedWindow, actualWindow, actualProcessId, currentProcessId)))
    {
        ExpectedWindow = expectedWindow;
        ActualWindow = actualWindow;
        ExpectedProcessId = expectedProcessId;
        ActualProcessId = actualProcessId;
        Stage = stage;
        ForegroundState = Classify(expectedWindow, actualWindow, actualProcessId, currentProcessId);
    }

    // 관측한 전경 창과 프로세스만으로 일치·미확인·자체 창·다른 창 상태를 분류합니다.
    internal static ScrollCaptureForegroundState Classify(
        nint expectedWindow, nint actualWindow, uint actualProcessId, uint currentProcessId)
    {
        if (actualWindow == nint.Zero)
        {
            return ScrollCaptureForegroundState.Unavailable;
        }

        if (actualWindow == expectedWindow)
        {
            return ScrollCaptureForegroundState.Target;
        }

        if (actualProcessId == 0)
        {
            return ScrollCaptureForegroundState.UnknownProcess;
        }

        return actualProcessId == currentProcessId
            ? ScrollCaptureForegroundState.EzShotWindow
            : ScrollCaptureForegroundState.OtherWindow;
    }

    // 확인된 사실만 안내하고 네이티브 식별자는 사용자 메시지에 포함하지 않습니다.
    private static string GetMessage(ScrollCaptureForegroundState state)
    {
        return state switch
        {
            ScrollCaptureForegroundState.EzShotWindow => "EzShot 창이 활성화되어 스크롤 캡처를 중단했습니다.",
            ScrollCaptureForegroundState.OtherWindow => "다른 창으로 전환되어 스크롤 캡처를 중단했습니다.",
            _ => "캡처 대상 창의 활성 상태를 확인하지 못했습니다."
        };
    }
}
