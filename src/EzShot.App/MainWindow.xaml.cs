using EzShot.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App;

public sealed partial class MainWindow : Window
{
    private Type? _currentPageType;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");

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
}
