namespace EzShot.App.Services;

/// <summary>호출 지점에서 확인한 스크롤 캡처 실패 코드와 원래 예외를 보관합니다.</summary>
public sealed class ScrollCaptureOperationException : InvalidOperationException
{
    internal const string CleanupFailureKey = "EzShot.ScrollCapture.CleanupFailure";
    public string Code { get; }

    // 확인된 실패 코드와 원인 예외를 변형하지 않고 전달합니다.
    public ScrollCaptureOperationException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}
