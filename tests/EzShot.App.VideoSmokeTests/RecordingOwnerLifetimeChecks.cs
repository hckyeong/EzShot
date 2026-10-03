using System.Reflection;
using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 사용자 녹화·파일·트레이를 건드리지 않고 실제 제품의 종료 감시 수명을 검사합니다.
    private static async Task RecordingOwnerLifetimeAsync()
    {
        var originalOwner = AppServices.MainWindow;
        try
        {
            await RecordingRegistrationCyclesAsync(1, false);
            await RecordingRegistrationCyclesAsync(20, false);
            await RecordingRegistrationCyclesAsync(20, true);
            await RecordingOwnerReplacementAsync();
            await RecordingCloseWaitAsync(preparing: true, fail: false, hideFirst: false);
            await RecordingCloseWaitAsync(preparing: false, fail: false, hideFirst: false);
            await RecordingCloseWaitAsync(preparing: true, fail: true, hideFirst: false);
            await RecordingCloseWaitAsync(preparing: true, fail: false, hideFirst: true);
            await IdleRecordingCloseAsync();
        }
        finally { AppServices.MainWindow = originalOwner; }
    }

    // 녹화마다 순차 등록·해제하거나 중복 등록해도 메모리 회수 뒤 닫기를 방해하지 않아야 합니다.
    private static async Task RecordingRegistrationCyclesAsync(int cycles, bool duplicate)
    {
        Program.Stage = $"녹화 종료 감시 {cycles}회·중복={duplicate}";
        var owner = NewRecordingTestWindow();
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        var closed = 0;
        owner.Closed += (_, _) => closed++;
        AppServices.MainWindow = owner;
        var page = new RecordingPage();
        try
        {
            for (var i = 0; i < cycles; i++)
            {
                Invoke(page, "AttachRecordingOwner");
                if (duplicate) Invoke(page, "AttachRecordingOwner");
                await CollectRecordingWrappersAsync();
                Invoke(page, "DetachRecordingOwner");
                await CollectRecordingWrappersAsync();
            }
            SendRecordingClose(handle);
            await DispatcherTurnAsync();
            Check(closed == 1 && !IsRecordingWindow(handle), "감시 해제 뒤에도 창 닫기가 취소됐습니다.");
            Check(!Get<bool>(page, "_isRecordingOwnerClosing"), "해제된 감시가 종료 처리에 재진입했습니다.");
            Record(Program.Stage, new { cycles, duplicate, closed, collectedBetweenRegistrationAndRemoval = true });
        }
        finally { if (closed == 0) owner.Close(); }
    }

    // 소유 창 교체 시 이전 창의 감시가 남아 새 창의 정리를 기다리지 않아야 합니다.
    private static async Task RecordingOwnerReplacementAsync()
    {
        Program.Stage = "녹화 소유 창 교체";
        var first = NewRecordingTestWindow();
        var second = NewRecordingTestWindow();
        var firstClosed = false;
        var secondClosed = false;
        first.Closed += (_, _) => firstClosed = true;
        second.Closed += (_, _) => secondClosed = true;
        var page = new RecordingPage();
        var preparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            AppServices.MainWindow = first;
            Invoke(page, "AttachRecordingOwner");
            await CollectRecordingWrappersAsync();
            AppServices.MainWindow = second;
            Invoke(page, "AttachRecordingOwner");
            SetRecordingField(page, "_preparationFinished", preparation);
            SendRecordingClose(WinRT.Interop.WindowNative.GetWindowHandle(first));
            Check(firstClosed && !secondClosed && !Get<bool>(page, "_isRecordingOwnerClosing"), "이전 창의 감시가 새 녹화에 간섭했습니다.");
            preparation.TrySetResult();
            Invoke(page, "DetachRecordingOwner");
            SendRecordingClose(WinRT.Interop.WindowNative.GetWindowHandle(second));
            Check(secondClosed, "교체된 창의 감시를 해제하지 못했습니다.");
            Record(Program.Stage, new { firstClosed, secondClosed });
        }
        finally
        {
            preparation.TrySetResult();
            Invoke(page, "DetachRecordingOwner");
            if (!firstClosed) first.Close();
            if (!secondClosed) second.Close();
        }
    }

    // 준비 취소·이미 진행 중인 중지·실패·트레이 숨김을 실제 닫기 메시지로 검증합니다.
    private static async Task RecordingCloseWaitAsync(bool preparing, bool fail, bool hideFirst)
    {
        Program.Stage = $"녹화 종료 대기·준비={preparing}·실패={fail}·숨김={hideFirst}";
        var owner = NewRecordingTestWindow();
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        var closed = 0;
        owner.Closed += (_, _) => closed++;
        AppServices.MainWindow = owner;
        var page = new RecordingPage();
        using var cancellation = new CancellationTokenSource();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetRecordingField(page, preparing ? "_preparationFinished" : "_stopFinished", finished);
        if (preparing) SetRecordingField(page, "_recordingPreparation", cancellation);
        TypedEventHandler<AppWindow, AppWindowClosingEventArgs> hide = (_, args) => args.Cancel = true;
        var appWindow = hideFirst ? owner.AppWindow : null;
        if (hideFirst) appWindow!.Closing += hide;
        Invoke(page, "AttachRecordingOwner");
        try
        {
            await CollectRecordingWrappersAsync();
            if (hideFirst)
            {
                SendRecordingClose(handle);
                Check(closed == 0 && !cancellation.IsCancellationRequested && !Get<bool>(page, "_isRecordingOwnerClosing"), "트레이 숨김이 녹화 종료로 바뀌었습니다.");
                appWindow!.Closing -= hide;
            }
            for (var i = 0; i < 3; i++) SendRecordingClose(handle);
            Check(closed == 0 && IsRecordingWindow(handle), "녹화 정리 완료 전에 창이 닫혔습니다.");
            Check(Get<bool>(page, "_isRecordingOwnerClosing") && (!preparing || cancellation.IsCancellationRequested), "준비 취소 또는 종료 대기가 시작되지 않았습니다.");
            SetRecordingField(page, "_recordingPreparation", null);
            // 실제 준비·중지의 마지막 단계처럼 감시 해제 후 완료 신호를 전달합니다.
            Invoke(page, "DetachRecordingOwner");
            if (fail) finished.TrySetException(new InvalidOperationException("검사용 정리 실패"));
            else finished.TrySetResult();
            for (var i = 0; i < 10 && closed == 0; i++) await DispatcherTurnAsync();
            Check(closed == 1 && !IsRecordingWindow(handle), "정리 완료 뒤 창이 정확히 한 번 닫히지 않았습니다.");
            Record(Program.Stage, new { preparing, fail, hideFirst, closed, cancellationRequested = cancellation.IsCancellationRequested });
        }
        finally
        {
            finished.TrySetResult();
            if (closed == 0) owner.Close();
        }
    }

    // 정리할 작업이 없는 종료와 소유 창이 없는 오래된 알림은 닫기를 취소하지 않아야 합니다.
    private static async Task IdleRecordingCloseAsync()
    {
        foreach (var stale in new[] { false, true })
        {
            Program.Stage = $"유휴 녹화 종료·오래된 알림={stale}";
            var owner = NewRecordingTestWindow();
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
            var closed = 0;
            owner.Closed += (_, _) => closed++;
            var page = new RecordingPage();
            try
            {
                if (stale)
                {
                    var method = typeof(RecordingPage).GetMethod("RecordingOwner_Closing", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    owner.AppWindow.Closing += method.CreateDelegate<TypedEventHandler<AppWindow, AppWindowClosingEventArgs>>(page);
                }
                else
                {
                    AppServices.MainWindow = owner;
                    Invoke(page, "AttachRecordingOwner");
                }
                await CollectRecordingWrappersAsync();
                SendRecordingClose(handle);
                Check(closed == 1 && !Get<bool>(page, "_isRecordingOwnerClosing"), "유휴 감시가 닫기를 취소했습니다.");
                Record(Program.Stage, new { stale, closed });
            }
            finally { if (closed == 0) owner.Close(); }
        }
    }

    // 회수 중에도 사용자 화면에 표시되지 않는 검사 창을 만듭니다.
    private static Window NewRecordingTestWindow()
    {
        var window = new Window();
        window.AppWindow.Hide();
        PreventTestWindowActivation(window);
        return window;
    }

    // 실사용의 비결정적 메모리 회수를 검사에서는 강제해 이벤트 객체 수명을 재현합니다.
    private static async Task CollectRecordingWrappersAsync()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await DispatcherTurnAsync();
        CheckFocus();
    }

    // 실제 녹화 프로세스 대신 완료 시점만 제어하여 사용자 파일과 입력을 보호합니다.
    private static void SetRecordingField(RecordingPage page, string name, object? value) =>
        typeof(RecordingPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    // 검사 프로세스 소유 창에만 일반 닫기 메시지를 보냅니다.
    private static void SendRecordingClose(nint handle) => SendRecordingCloseMessage(handle, 0x0010, 0, 0);

    // 검사 창이 실제로 파괴됐는지 확인합니다.
    [DllImport("user32.dll", EntryPoint = "IsWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsRecordingWindow(nint handle);

    // 검사 창의 종료 이벤트 경로를 네이티브 메시지로 실행합니다.
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendRecordingCloseMessage(nint handle, uint message, nint wParam, nint lParam);
}
