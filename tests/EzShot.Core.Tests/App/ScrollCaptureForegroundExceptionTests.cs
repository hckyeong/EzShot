using EzShot.App.Services;

namespace EzShot.Core.Tests.App;

public sealed class ScrollCaptureForegroundExceptionTests
{
    // 같은 대상, 전경 없음, PID 미확인과 두 프로세스 종류를 독립적으로 분류합니다.
    [Theory]
    [InlineData(10, 20, 30, ScrollCaptureForegroundState.Target)]
    [InlineData(0, 0, 30, ScrollCaptureForegroundState.Unavailable)]
    [InlineData(11, 0, 30, ScrollCaptureForegroundState.UnknownProcess)]
    [InlineData(11, 30, 30, ScrollCaptureForegroundState.EzShotWindow)]
    [InlineData(11, 20, 30, ScrollCaptureForegroundState.OtherWindow)]
    public void Classify_Distinguishes_Observed_Foreground_States(
        int actualWindow, uint actualProcessId, uint currentProcessId, ScrollCaptureForegroundState expected)
    {
        Assert.Equal(expected, ScrollCaptureForegroundException.Classify(
            (nint)10, (nint)actualWindow, actualProcessId, currentProcessId));
    }

    // 전경 없는 상태와 PID 미확인을 자체 프로세스 창으로 오인하지 않습니다.
    [Theory]
    [InlineData(0, ScrollCaptureForegroundState.Unavailable)]
    [InlineData(11, ScrollCaptureForegroundState.UnknownProcess)]
    public void Missing_Process_Identity_Does_Not_Match_Unknown_Current_Process(
        int actualWindow, ScrollCaptureForegroundState expected)
    {
        Assert.Equal(expected, ScrollCaptureForegroundException.Classify(
            (nint)10, (nint)actualWindow, 0, 0));
    }

    // 실패 자료는 속성에 남기고 사용자에게는 단계나 창 식별자를 노출하지 않습니다.
    [Theory]
    [InlineData(0, 0, "캡처 대상 창의 활성 상태를 확인하지 못했습니다.")]
    [InlineData(12345, 0, "캡처 대상 창의 활성 상태를 확인하지 못했습니다.")]
    [InlineData(12345, 77, "EzShot 창이 활성화되어 스크롤 캡처를 중단했습니다.")]
    [InlineData(12345, 88, "다른 창으로 전환되어 스크롤 캡처를 중단했습니다.")]
    public void Exception_Preserves_Evidence_Separately_From_Message(
        int actualWindow, uint actualProcessId, string expectedMessage)
    {
        var exception = new ScrollCaptureForegroundException(
            (nint)54321, (nint)actualWindow, 99, actualProcessId, 77, "휠 전송 직전");

        Assert.Equal((nint)54321, exception.ExpectedWindow);
        Assert.Equal((nint)actualWindow, exception.ActualWindow);
        Assert.Equal(99u, exception.ExpectedProcessId);
        Assert.Equal(actualProcessId, exception.ActualProcessId);
        Assert.Equal("휠 전송 직전", exception.Stage);
        Assert.Equal(expectedMessage, exception.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(exception);
    }
}
