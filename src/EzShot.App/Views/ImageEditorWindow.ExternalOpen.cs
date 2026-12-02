using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private bool _externalFileOpening;
    private readonly CancellationTokenSource _externalImageLifetime = new();

    // 탐색기에서 요청한 사진을 기존 창의 확인 알림을 거쳐 엽니다.
    public static async Task OpenExternalFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var window = _current ??= new ImageEditorWindow(null);
        cancellationToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, window._externalImageLifetime.Token);
        window.AppWindow.Show(true);
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        window.Activate();
        window.BringWindowAboveHistory();
        _isHiddenForCaptureOrRecording = false;
        try { await window.ExecuteExternalImageOpenAsync(filePath, path => window.ConfirmExternalImageReplacementAsync(path, linked.Token), linked.Token); }
        catch (OperationCanceledException) when (window._isClosed) { }
    }

    // 기존 입력이 끝날 때까지 기다린 뒤 후보 이미지를 준비하여 편집을 교체합니다.
    internal Task<bool> OpenExternalImageCoreAsync(string filePath, Func<string, Task<bool>> confirm) =>
        ExecuteExternalImageOpenAsync(filePath, confirm, CancellationToken.None);

    // 앱 종료 후 늦게 끝난 요청이 현재 작업을 교체하지 못하게 취소를 확인합니다.
    private async Task<bool> ExecuteExternalImageOpenAsync(string filePath, Func<string, Task<bool>> confirm, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _externalImageLifetime.Token);
        cancellationToken = lifetime.Token;
        while (!_isClosed && (_externalFileOpening || _isOutputActionInProgress || _isSwitchingHistoryItem ||
            _isDeletingHistoryItems || _isEffectApplying || _historyNativeDragActive || _pointerActive ||
            _dropActive || _pixelSelecting || _pixelTransformDragging || _canvasResizeSession is not null ||
            _isScrollPanning || IntegratedResultRoot.XamlRoot is null ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(IntegratedResultRoot.XamlRoot).Any(p => p.IsOpen)))
            await Task.Delay(50, cancellationToken);
        if (_isClosed) return false;
        await _sourceImageLoadTask.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_isClosed) return false;

        _externalFileOpening = _isSwitchingHistoryItem = true;
        EditorInputBlocker? inputBlocker = null;
        var previousSession = _session;
        ShareXEditorSession? candidate = null;
        try
        {
            if (_hasSourceItem && !await confirm(filePath).WaitAsync(cancellationToken)) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed) return false;
            inputBlocker = new EditorInputBlocker(IntegratedResultRoot);
            var png = await DecodeExternalImageAsync(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            var original = await CreateBitmapImageAsync(png);
            candidate = new ShareXEditorSession(png);
            candidate.EnableAnnotationPreview();
            candidate.SelectTool(DefaultUiToolId);
            foreach (var option in _uiPropertyValues) candidate.SetOption(option.Key, option.Value);
            candidate.SetOption("color", _currentColor);
            candidate.SetOption("thickness", GetSelectedThickness());
            candidate.SetOption("fontSize", GetSelectedTextSize());
            var surface = new WriteableBitmap(candidate.Width, candidate.Height);
            using (var bitmap = candidate.Render()) CopyBitmapPixels(bitmap, surface);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed || !await CommitCurrentHistoryEditAsync()) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed) return false;

            var item = ScreenshotHistoryItem.Create(Path.GetFileName(filePath), png, false, DateTimeOffset.Now);
            // 디코딩·엔진·화면 버퍼 준비가 모두 성공한 뒤에만 이전 세션을 해제합니다.
            DisposeSession();
            ++_imageLoadVersion;
            _sourceImageLoadTask = Task.CompletedTask;
            _sourceItem = item;
            _hasSourceItem = true;
            _session = candidate;
            candidate = null;
            _originalImage = original;
            _surfaceBitmap = surface;
            _sourcePixelWidth = _session.Width;
            _sourcePixelHeight = _session.Height;
            _committedHistoryContentVersion = _presentedContentVersion = _session.ContentVersion;
            _session.Changed += SessionChanged;
            ResetEditorUiImageState();
            SelectEditorUiTool(DefaultUiToolId);
            SourceImage.Source = surface;
            EmptyCanvasPlaceholder.Visibility = Visibility.Collapsed;
            AppServices.History.Add(item);
            RestoreHistorySelection(item.Id);
            ApplyInitialFitZoom();
            UpdateOutputActionButtons();
            EditorStatusText.Text = "사진을 열었습니다. 원본 파일은 변경하지 않습니다.";
            return true;
        }
        finally
        {
            candidate?.Dispose();
            _externalFileOpening = _isSwitchingHistoryItem = false;
            inputBlocker?.Dispose();
            if (!_isClosed)
            {
                if (!ReferenceEquals(previousSession, _session))
                    ToolSelectionPanel.IsEnabled = ToolPropertiesPanel.IsEnabled = _session is not null;
                UpdateEditorUiImageState(); UpdateOutputActionButtons();
            }
        }
    }

    // 기존 편집 종료를 명시하고 취소를 기본으로 하는 테마 확인창을 표시합니다.
    private async Task<bool> ConfirmExternalImageReplacementAsync(string filePath, CancellationToken cancellationToken)
    {
        var dialog = CreateExternalImageDialog(filePath);
        using var registration = cancellationToken.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
        cancellationToken.ThrowIfCancellationRequested();
        using (SuspendTopmostForModalDialog())
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    // 표시와 동일한 설정을 사용하는 확인창을 구성합니다.
    private ContentDialog CreateExternalImageDialog(string filePath) => new ContentDialog
        {
            XamlRoot = IntegratedResultRoot.XamlRoot,
            RequestedTheme = IntegratedResultRoot.ActualTheme,
            Title = "현재 편집을 종료할까요?",
            Content = $"현재 사진 편집을 종료하고 ‘{Path.GetFileName(filePath)}’을 엽니다. 필요한 결과는 먼저 저장·내보내 주세요. 계속하시겠습니까?",
            PrimaryButtonText = "새 파일 열기",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Close
        };


    // 원본에 쓰지 않고 EXIF 방향·투명도를 반영한 정지 이미지 PNG를 만듭니다.
    private static async Task<byte[]> DecodeExternalImageAsync(string filePath)
    {
        var decoderId = Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => BitmapDecoder.PngDecoderId,
            ".jpg" or ".jpeg" => BitmapDecoder.JpegDecoderId,
            ".bmp" => BitmapDecoder.BmpDecoderId,
            ".webp" => BitmapDecoder.WebpDecoderId,
            _ => throw new NotSupportedException("PNG, JPG, JPEG, BMP, 정지 WebP 사진만 열 수 있습니다.")
        };
        using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (file.Length <= 0 || file.Length > 256L * 1024 * 1024)
            throw new InvalidDataException("사진 파일은 256MB 이하의 비어 있지 않은 파일이어야 합니다.");
        using var input = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(decoderId, input);
        if (decoder.FrameCount != 1)
            throw new NotSupportedException("여러 프레임이 있는 사진은 지원하지 않습니다. 정지 이미지로 저장해 주세요.");
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || decoder.PixelWidth > 32768 ||
            decoder.PixelHeight > 32768 || (long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000)
            throw new InvalidDataException("사진은 한 변 32768px, 전체 6400만 픽셀 이하여야 합니다.");
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        if (output.Size > int.MaxValue) throw new InvalidDataException("변환한 사진이 너무 큽니다.");
        output.Seek(0);
        using var reader = new DataReader(output);
        await reader.LoadAsync((uint)output.Size);
        var png = new byte[(int)output.Size];
        reader.ReadBytes(png);
        return png;
    }
}
