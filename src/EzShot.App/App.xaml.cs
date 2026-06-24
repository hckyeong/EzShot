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

        await AppServices.LoadSettingsAsync();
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
