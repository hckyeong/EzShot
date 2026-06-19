using EzShot.Infrastructure.Recording;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace EzShot.App.Views;

public sealed partial class RecordingSaveProgressWindow : Window
{
    private static readonly SizeInt32 InitialWindowSize = new SizeInt32(440, 180);

    public RecordingSaveProgressWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(HiddenTitleBar);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsAlwaysOnTop = true;
        }

        AppWindow.Resize(InitialWindowSize);
    }

    public void UpdateProgress(FfmpegProgress progress)
    {
        var percentage = Math.Clamp(progress.Percentage, 0d, 100d);
        SavingProgressBar.Value = percentage;
        SavingPercentText.Text = $"{percentage:0}%";
    }
}
