using EzShot.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace EzShot.App;

public partial class App : Application
{
    private Window? _window;
    private SingleInstanceService? _singleInstanceService;
    private bool _showMainWindowWhenReady;

    public App()
    {
        InitializeComponent();
    }

    // 단일 인스턴스와 Windows 작업 세션을 준비한 뒤 캡처 기능을 시작한다.
    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _singleInstanceService = SingleInstanceService.TryStartPrimaryInstance();
        if (_singleInstanceService is null)
        {
            await SingleInstanceService.RequestExistingInstanceActivationAsync();
            Exit();
            return;
        }

        _singleInstanceService.StartActivationServer(
            DispatcherQueue.GetForCurrentThread(),
            ShowMainWindowFromExternalActivation);

        try
        {
            await AppServices.InitializeWindowsSessionAsync();
            await AppServices.LoadSettingsAsync();
        }
        catch (Exception exception)
        {
            // 정리 실패 상태에서 이전 편집을 다시 저장하지 않도록 시작을 중단하고 재시도를 안내한다.
            System.Windows.Forms.MessageBox.Show(
                "작업 목록을 준비하지 못했습니다. 관련 파일을 사용하는 프로그램을 닫고 EzShot을 다시 실행해 주세요.\n\n" + exception.Message,
                "EzShot 시작 실패", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            _singleInstanceService.Dispose();
            _singleInstanceService = null;
            Exit();
            return;
        }
        _window = new MainWindow();
        _window.Closed += AppWindow_Closed;
        ShowOrHideInitialMainWindow();
    }

    private void ShowMainWindowFromExternalActivation()
    {
        if (_window is MainWindow mainWindow)
        {
            mainWindow.ShowFromExternalActivation();
            return;
        }

        _showMainWindowWhenReady = true;
    }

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

    private void AppWindow_Closed(object sender, WindowEventArgs args)
    {
        if (_window is not null)
        {
            _window.Closed -= AppWindow_Closed;
            _window = null;
        }

        _singleInstanceService?.Dispose();
        _singleInstanceService = null;
    }
}
