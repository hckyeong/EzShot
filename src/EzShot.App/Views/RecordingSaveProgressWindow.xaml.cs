using EzShot.App.Services;
using EzShot.Infrastructure.Recording;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace EzShot.App.Views;

public sealed partial class RecordingSaveProgressWindow : Window
{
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

        AppWindow.Resize(WindowSizingPolicy.GetRecordingSaveProgressWindowSize(AppWindow));
    }

    public void UpdateProgress(FfmpegProgress progress)
    {
        var percentage = Math.Clamp(progress.Percentage, 0d, 100d);
        SavingProgressBar.Value = percentage;
        SavingPercentText.Text = $"{percentage:0}%";
    }
}
