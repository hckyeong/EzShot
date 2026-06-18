using EzShot.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using Windows.System;
using Windows.Graphics;

namespace EzShot.App.Views;

public sealed partial class CaptureHistoryDialog : Window
{
    private static readonly SizeInt32 InitialWindowSize = new SizeInt32(1040, 720);
    private static CaptureHistoryDialog? _current;
    private static bool _isHiddenForCaptureOrRecording;
    private readonly WindowDragMoveController _windowDragMoveController;

    private CaptureHistoryDialog()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(HiddenTitleBar);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
        }

        _windowDragMoveController = new WindowDragMoveController(this, HistoryWindowRoot);
        AppWindow.Resize(InitialWindowSize);
        HistoryWindowRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(HistoryRoot_KeyDown), true);
        Closed += CaptureHistoryDialog_Closed;
        HistoryFrame.Navigate(typeof(HistoryPage));
    }

    public static Task OpenOrActivateAsync()
    {
        if (_current is not null)
        {
            _current.AppWindow.Show(true);
            _current.Activate();
            _isHiddenForCaptureOrRecording = false;
            return Task.CompletedTask;
        }

        _current = new CaptureHistoryDialog();
        _current.Activate();
        return Task.CompletedTask;
    }

    public static bool HideForCaptureOrRecording()
    {
        if (_current is null)
        {
            return false;
        }

        _current.AppWindow.Hide();
        _isHiddenForCaptureOrRecording = true;
        return true;
    }

    public static void RestoreAfterCaptureOrRecording()
    {
        if (_current is null || !_isHiddenForCaptureOrRecording)
        {
            return;
        }

        _current.AppWindow.Show(true);
        _current.Activate();
        _isHiddenForCaptureOrRecording = false;
    }

    private void CaptureHistoryDialog_Closed(object sender, WindowEventArgs args)
    {
        HistoryWindowRoot.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(HistoryRoot_KeyDown));
        Closed -= CaptureHistoryDialog_Closed;
        _windowDragMoveController.Dispose();
        if (ReferenceEquals(_current, this))
        {
            _current = null;
            _isHiddenForCaptureOrRecording = false;
        }
    }

    private void HistoryWindowRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _windowDragMoveController.UpdateDragRegions();
    }

    private void HistoryRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
        {
            return;
        }

        e.Handled = true;
        Close();
    }
}
