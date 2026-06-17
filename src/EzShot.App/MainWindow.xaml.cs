using EzShot.App.Services;
using EzShot.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App;

public sealed partial class MainWindow : Window
{
    private readonly TrayService _trayService;
    private Type? _currentPageType;

    public MainWindow()
    {
        InitializeComponent();
        AppServices.MainWindow = this;
        _trayService = new TrayService(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;

        RootNavigation.SelectedItem = CaptureNavigationItem;
        NavigateToPage(typeof(CapturePage));
    }

    private void RootNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag)
        {
            return;
        }

        NavigateToPage(GetPageType(tag));
    }

    private static Type GetPageType(string tag)
    {
        return tag switch
        {
            "capture" => typeof(CapturePage),
            "recording" => typeof(RecordingPage),
            "history" => typeof(HistoryPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(CapturePage)
        };
    }

    private void NavigateToPage(Type pageType)
    {
        if (_currentPageType == pageType)
        {
            return;
        }

        ContentFrame.Navigate(pageType);
        _currentPageType = pageType;
    }

    private void MainWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_trayService.IsExitRequested)
        {
            return;
        }

        args.Cancel = true;
        _trayService.HideWindow();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        AppWindow.Closing -= MainWindow_Closing;
        Closed -= MainWindow_Closed;
        AppServices.History.Clear();
        AppServices.MainWindow = null;
        _trayService.Dispose();
    }
}
