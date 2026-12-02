using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.Activation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace EzShot.App;

public partial class App : Application
{
    private Window? _window;
    private SingleInstanceService? _singleInstanceService;
    private ExternalEditCoordinator? _externalEditCoordinator;
    private readonly CancellationTokenSource _externalOpeningLifetime = new();
    private DispatcherQueue? _activationDispatcher;
    private bool _showMainWindowWhenReady;

    // 앱의 공통 XAML 자원을 초기화합니다.
    public App()
    {
        InitializeComponent();
    }

    // 파일 열기 요청을 접수하고 설정 준비가 끝난 뒤 기존 인스턴스에서 처리합니다.
    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _activationDispatcher = DispatcherQueue.GetForCurrentThread();
        if (!ExternalEditRequest.TryParseArguments(Environment.GetCommandLineArgs().Skip(1).ToArray(),
            out var request, out var error))
        {
            ReportExternalActivationError(new ArgumentException(error));
            Exit();
            return;
        }
        _singleInstanceService = SingleInstanceService.TryStartPrimaryInstance();
        if (_singleInstanceService is null)
        {
            try
            {
                if (request is null) await SingleInstanceService.RequestExistingInstanceActivationAsync();
                else
                {
                    var acknowledgement = await SingleInstanceService.RequestExistingInstanceEditAsync(request);
                    if (!acknowledgement.IsAccepted)
                        ReportExternalActivationError(new IOException(acknowledgement.Message));
                }
            }
            catch (Exception exception) { ReportExternalActivationError(exception); }
            Exit();
            return;
        }

        _externalEditCoordinator = new ExternalEditCoordinator(_activationDispatcher,
            OpenExternalFileAsync, ReportExternalActivationError);
        _singleInstanceService.StartActivationServer(_activationDispatcher,
            ShowMainWindowFromExternalActivation, _externalEditCoordinator.EnqueueAsync,
            ReportExternalActivationError);
        if (request is not null)
        {
            var accepted = await _externalEditCoordinator.EnqueueAsync(request);
            if (!accepted.IsAccepted) ReportExternalActivationError(new IOException(accepted.Message));
        }

        try
        {
            await AppServices.InitializeWindowsSessionAsync();
            await AppServices.LoadSettingsAsync();
        }
        catch (Exception exception)
        {
            // 설정 또는 작업 준비 실패를 경로와 함께 안내하고 이전 파일은 보존한다.
            System.Windows.Forms.MessageBox.Show(
                "설정 또는 작업 목록을 준비하지 못했습니다. 설정 폴더의 쓰기 권한과 관련 파일을 확인한 뒤 다시 실행해 주세요.\n" + AppServices.SettingsPaths.Root + "\n\n" + exception.Message,
                "EzShot 시작 실패", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            _externalEditCoordinator.Dispose();
            _externalEditCoordinator = null;
            _singleInstanceService.Dispose();
            _singleInstanceService = null;
            Exit();
            return;
        }
        _window = new MainWindow();
        _window.Closed += AppWindow_Closed;
        ShowOrHideInitialMainWindow();
        _externalEditCoordinator.SetReady();
    }

    // 검증된 요청을 사진 또는 영상 편집기의 확인·교체 경로로 전달합니다.
    private async Task OpenExternalFileAsync(ExternalEditRequest request)
    {
        var token = _externalOpeningLifetime.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetExtension(request.Path), ".mp4", StringComparison.OrdinalIgnoreCase))
                await VideoEditorWindow.OpenExternalFileAsync(request.Path, token);
            else await ImageEditorWindow.OpenExternalFileAsync(request.Path, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // 초기화 전·통신 실패도 UI 스레드의 명시적인 오류 알림으로 전달합니다.
    private void ReportExternalActivationError(Exception exception)
    {
        if (_activationDispatcher is { HasThreadAccess: false })
        {
            _activationDispatcher.TryEnqueue(() => ReportExternalActivationError(exception));
            return;
        }
        System.Windows.Forms.MessageBox.Show(
            "파일 열기 요청을 처리하지 못했습니다.\n\n" + exception.Message,
            "EzShot", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
    }

    // 일반 재실행은 기존처럼 메인 창을 복원합니다.
    private void ShowMainWindowFromExternalActivation()
    {
        if (_window is MainWindow mainWindow)
        {
            mainWindow.ShowFromExternalActivation();
            return;
        }
        _showMainWindowWhenReady = true;
    }

    // 초기 실행은 트레이로 시작하고 대기 중인 일반 활성화 요청만 표시합니다.
    private void ShowOrHideInitialMainWindow()
    {
        if (_showMainWindowWhenReady && _window is MainWindow mainWindow)
        {
            _showMainWindowWhenReady = false;
            mainWindow.ShowFromExternalActivation();
            return;
        }
        _window?.AppWindow.Hide();
    }

    // 앱 종료 시 외부 요청 큐와 단일 인스턴스 자원을 함께 해제합니다.
    private void AppWindow_Closed(object sender, WindowEventArgs args)
    {
        if (_window is not null)
        {
            _window.Closed -= AppWindow_Closed;
            _window = null;
        }
        _externalOpeningLifetime.Cancel();
        _externalEditCoordinator?.Dispose();
        _externalEditCoordinator = null;
        _singleInstanceService?.Dispose();
        _singleInstanceService = null;
    }
}
