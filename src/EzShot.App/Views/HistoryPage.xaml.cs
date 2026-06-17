using System.Collections.Specialized;
using EzShot.App.Services;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class HistoryPage : Page
{
    private readonly INotifyCollectionChanged _historyChanges = AppServices.History.Items;
    private readonly KeyboardAccelerator _saveAccelerator = new()
    {
        Key = VirtualKey.S,
        Modifiers = VirtualKeyModifiers.Control
    };
    private int _previewRequestVersion;

    public HistoryPage()
    {
        InitializeComponent();
        HistoryListView.ItemsSource = AppServices.History.Items;

        _saveAccelerator.Invoked += SaveAccelerator_Invoked;
        KeyboardAccelerators.Add(_saveAccelerator);

        _historyChanges.CollectionChanged += HistoryItems_CollectionChanged;
        Unloaded += HistoryPage_Unloaded;

        RefreshHistoryState();
    }

    private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshHistoryState();
    }

    private void HistoryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _historyChanges.CollectionChanged -= HistoryItems_CollectionChanged;
        _saveAccelerator.Invoked -= SaveAccelerator_Invoked;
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

    private async void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await SaveSelectedItemAsync();
    }

    private async Task UpdateSelectedItemAsync()
    {
        if (HistoryListView.SelectedItem is not ScreenshotHistoryItem item)
        {
            SelectedTitleText.Text = "선택된 항목 없음";
            SelectedMetaText.Text = string.Empty;
            PreviewImage.Source = null;
            SaveSelectedButton.IsEnabled = false;
            return;
        }

        SelectedTitleText.Text = item.CaptureMode;
        SelectedMetaText.Text = $"{item.CapturedAt:yyyy-MM-dd HH:mm:ss} · 클립보드 복사 {(item.ClipboardCopied ? "성공" : "실패")}";
        SaveSelectedButton.IsEnabled = true;
        var requestVersion = ++_previewRequestVersion;
        await LoadPreviewAsync(item, requestVersion);
    }

    private async Task LoadPreviewAsync(ScreenshotHistoryItem item, int requestVersion)
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(item.PngBytes);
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

            if (AppServices.MainWindow is not { } window)
            {
                HistoryStatusText.Text = "저장 대화상자를 열 수 없습니다.";
                return;
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                HistoryStatusText.Text = "저장이 취소되었습니다.";
                return;
            }

            await FileIO.WriteBytesAsync(file, item.PngBytes);
            HistoryStatusText.Text = $"{file.Name} 저장이 완료되었습니다.";
        }
        catch (Exception ex)
        {
            HistoryStatusText.Text = $"저장에 실패했습니다. {ex.Message}";
        }
    }

    private void RefreshHistoryState()
    {
        var hasItems = AppServices.History.Items.Count > 0;
        EmptyHistoryText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        HistoryListView.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;

        if (!hasItems)
        {
            HistoryListView.SelectedItem = null;
            _ = UpdateSelectedItemAsync();
        }
    }
}
