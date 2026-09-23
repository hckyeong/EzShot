using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class HistoryPage : Page
{
    private const double MinPreviewZoom = 1d;
    private const double MaxPreviewZoom = 8d;
    private const double PreviewWheelZoomStep = 1.12d;
    private const int KeyStatePressed = 0x8000;
    private const int VirtualKeyControl = 0x11;

    private readonly INotifyCollectionChanged _historyChanges = AppServices.History.Items;
    private int _previewRequestVersion;
    private double _previewZoom = MinPreviewZoom;
    private bool _isPreviewDragging;
    private Windows.Foundation.Point _previewDragStart;
    private double _previewDragStartX;
    private double _previewDragStartY;

    public HistoryPage()
    {
        InitializeComponent();
        HistoryListView.ItemsSource = AppServices.History.Items;

        _historyChanges.CollectionChanged += HistoryItems_CollectionChanged;
        Unloaded += HistoryPage_Unloaded;

        RefreshHistoryState(selectLatest: true);
    }

    // 편집 결과 교체 시 현재 선택을 유지하고 새 캡처 추가 시에만 최신 항목을 선택합니다.
    private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshHistoryState(selectLatest: e.Action != NotifyCollectionChangedAction.Replace);
        if (e.Action == NotifyCollectionChangedAction.Replace) _ = UpdateSelectedItemAsync();
    }

    private void HistoryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _historyChanges.CollectionChanged -= HistoryItems_CollectionChanged;
        Unloaded -= HistoryPage_Unloaded;
    }

    private async void HistoryListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        await UpdateSelectedItemAsync();
    }

    private async void SaveSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveSelectedItemAsync();
    }

    private void PreviewSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PreviewSurface.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
    }

    private async void HistoryPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.C && IsPressed(VirtualKeyControl))
        {
            e.Handled = true;
            await CopySelectedItemAsync();
            return;
        }

        if (e.Key == VirtualKey.S && IsPressed(VirtualKeyControl))
        {
            e.Handled = true;
            await SaveSelectedItemAsync();
            return;
        }

        if (e.Key == VirtualKey.Delete)
        {
            e.Handled = true;
            DeleteSelectedItems();
        }
    }

    private async Task UpdateSelectedItemAsync()
    {
        if (HistoryListView.SelectedItem is not ScreenshotHistoryItem item)
        {
            SelectedTitleText.Text = "선택된 항목 없음";
            SelectedMetaText.Text = string.Empty;
            PreviewImage.Source = null;
            SaveSelectedButton.IsEnabled = false;
            ResetPreviewTransform();
            return;
        }

        SelectedTitleText.Text = item.CaptureMode;
        SelectedMetaText.Text = $"{item.CapturedAt:yyyy-MM-dd HH:mm:ss} · 클립보드 복사 {(item.ClipboardCopied ? "성공" : "실패")}";
        SaveSelectedButton.IsEnabled = true;
        ResetPreviewTransform();
        var requestVersion = ++_previewRequestVersion;
        await LoadPreviewAsync(item, requestVersion);
    }

    // 기록의 마지막 확정 편집 결과를 미리보기로 읽습니다.
    private async Task LoadPreviewAsync(ScreenshotHistoryItem item, int requestVersion)
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(item.DisplayPngBytes);
        await writer.StoreAsync();
        await writer.FlushAsync();
        writer.DetachStream();
        stream.Seek(0);

        var image = new BitmapImage();
        await image.SetSourceAsync(stream);

        if (requestVersion != _previewRequestVersion || !ReferenceEquals(HistoryListView.SelectedItem, item))
        {
            return;
        }

        PreviewImage.Source = image;
    }

    private void PreviewSurface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (PreviewImage.Source is null)
        {
            return;
        }

        var wheelDelta = e.GetCurrentPoint(PreviewSurface).Properties.MouseWheelDelta;
        var scale = wheelDelta > 0 ? PreviewWheelZoomStep : 1d / PreviewWheelZoomStep;
        SetPreviewZoom(_previewZoom * scale);
        e.Handled = true;
    }

    private void PreviewSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (PreviewImage.Source is null || _previewZoom <= MinPreviewZoom)
        {
            return;
        }

        _isPreviewDragging = true;
        _previewDragStart = e.GetCurrentPoint(PreviewSurface).Position;
        _previewDragStartX = PreviewTransform.TranslateX;
        _previewDragStartY = PreviewTransform.TranslateY;
        PreviewSurface.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void PreviewSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPreviewDragging)
        {
            return;
        }

        var point = e.GetCurrentPoint(PreviewSurface).Position;
        PreviewTransform.TranslateX = _previewDragStartX + point.X - _previewDragStart.X;
        PreviewTransform.TranslateY = _previewDragStartY + point.Y - _previewDragStart.Y;
        e.Handled = true;
    }

    private void PreviewSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        StopPreviewDragging(e);
    }

    private void PreviewSurface_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        StopPreviewDragging(e);
    }

    private void PreviewSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isPreviewDragging = false;
    }

    private void StopPreviewDragging(PointerRoutedEventArgs e)
    {
        if (!_isPreviewDragging)
        {
            return;
        }

        _isPreviewDragging = false;
        PreviewSurface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void SetPreviewZoom(double zoom)
    {
        _previewZoom = Math.Clamp(zoom, MinPreviewZoom, MaxPreviewZoom);
        PreviewTransform.ScaleX = _previewZoom;
        PreviewTransform.ScaleY = _previewZoom;

        if (_previewZoom <= MinPreviewZoom)
        {
            PreviewTransform.TranslateX = 0;
            PreviewTransform.TranslateY = 0;
            _isPreviewDragging = false;
        }
    }

    private void ResetPreviewTransform()
    {
        _previewZoom = MinPreviewZoom;
        PreviewTransform.ScaleX = MinPreviewZoom;
        PreviewTransform.ScaleY = MinPreviewZoom;
        PreviewTransform.TranslateX = 0;
        PreviewTransform.TranslateY = 0;
        _isPreviewDragging = false;
    }

    // 선택 기록의 마지막 확정 이미지를 복사합니다.
    private async Task CopySelectedItemAsync()
    {
        if (HistoryListView.SelectedItem is not ScreenshotHistoryItem item)
        {
            return;
        }

        var copied = await AppServices.Clipboard.CopyPngAsync(item.DisplayPngBytes);
        HistoryStatusText.Text = copied
            ? "선택한 이미지를 클립보드에 복사했습니다."
            : "클립보드 복사에 실패했습니다.";
    }

    private void DeleteSelectedItems()
    {
        var selectedItems = HistoryListView.SelectedItems
            .OfType<ScreenshotHistoryItem>()
            .ToArray();

        if (selectedItems.Length == 0)
        {
            return;
        }

        AppServices.History.RemoveMany(selectedItems);
        HistoryStatusText.Text = selectedItems.Length == 1
            ? "선택한 캡처를 삭제했습니다."
            : $"{selectedItems.Length}개 캡처를 삭제했습니다.";
    }

    // 선택 기록의 마지막 확정 이미지를 PNG로 저장합니다.
    private async Task SaveSelectedItemAsync()
    {
        if (HistoryListView.SelectedItem is not ScreenshotHistoryItem item)
        {
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = $"EzShot_{item.CapturedAt:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add("PNG 이미지", new List<string> { ".png" });

            var ownerWindowHandle = CaptureHistoryDialog.CurrentWindowHandle;
            if (ownerWindowHandle == nint.Zero && AppServices.MainWindow is not { } window)
            {
                HistoryStatusText.Text = "저장 대화상자를 열 수 없습니다.";
                return;
            }

            if (ownerWindowHandle == nint.Zero)
            {
                ownerWindowHandle = WindowNative.GetWindowHandle(AppServices.MainWindow!);
            }

            InitializeWithWindow.Initialize(picker, ownerWindowHandle);
            StorageFile? file;
            using (CaptureHistoryDialog.SuspendTopmostForModalDialog())
            {
                file = await picker.PickSaveFileAsync();
            }

            if (file is null)
            {
                HistoryStatusText.Text = "저장이 취소되었습니다.";
                return;
            }

            var current = AppServices.History.Items.FirstOrDefault(candidate => candidate.Id == item.Id) ?? item;
            await FileIO.WriteBytesAsync(file, current.DisplayPngBytes);
            HistoryStatusText.Text = $"{file.Name} 저장이 완료되었습니다.";
            OpenSavedFolder(file.Path);
        }
        catch (Exception ex)
        {
            HistoryStatusText.Text = $"저장에 실패했습니다. {ex.Message}";
        }
    }

    private void OpenSavedFolder(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            HistoryStatusText.Text = $"저장은 완료됐지만 저장 폴더를 열 수 없습니다. {ex.Message}";
        }
    }

    private void RefreshHistoryState(bool selectLatest = false)
    {
        var hasItems = AppServices.History.Items.Count > 0;
        EmptyHistoryText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        HistoryListView.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;

        if (!hasItems)
        {
            HistoryListView.SelectedItem = null;
            _ = UpdateSelectedItemAsync();
            return;
        }

        if (selectLatest || HistoryListView.SelectedItem is null)
        {
            HistoryListView.SelectedIndex = 0;
        }
    }

    private static bool IsPressed(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & KeyStatePressed) != 0;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
