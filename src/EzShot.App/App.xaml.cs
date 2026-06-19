using Microsoft.UI.Xaml;
using EzShot.App.Services;

namespace EzShot.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        await AppServices.LoadSettingsAsync();
        _window = new MainWindow();
        _window.AppWindow.Hide();
    }
}
