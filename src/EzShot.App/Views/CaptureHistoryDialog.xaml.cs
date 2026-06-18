using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class CaptureHistoryDialog : ContentDialog
{
    public CaptureHistoryDialog()
    {
        InitializeComponent();
        HistoryFrame.Navigate(typeof(HistoryPage));
    }
}
