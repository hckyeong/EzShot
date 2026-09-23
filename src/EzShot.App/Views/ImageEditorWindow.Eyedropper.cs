using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private Action<Color>? _eyedropperApply;
    private ShareXEditorSession? _eyedropperSession;
    private int _eyedropperLoadVersion, _colorEditorsVersion;
    private long _eyedropperRevision;
    private string _eyedropperLabel = "", _eyedropperPreviousStatus = "";
    private Point? _eyedropperPoint;
    private bool _eyedropperEscapePendingRelease;

    // 기존 색상 입력기에 공통 스포이드 버튼을 추가하고 닫힌 팝업의 오래된 요청은 무시합니다.
    private StackPanel CreateEyedropperPickerContent(ColorPicker picker, string label, Flyout? flyout = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        AutomationProperties.SetName(picker, label);
        var button = new Button { Content = "스포이드", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(button, label + " 스포이드");
        ToolTipService.SetToolTip(button, "이미지에서 색상 선택 · Esc로 취소");
        button.Click += (_, _) =>
        {
            var version = _colorEditorsVersion;
            var loadVersion = _imageLoadVersion;
            var session = _session;
            flyout?.Hide();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isClosed && version == _colorEditorsVersion && loadVersion == _imageLoadVersion && ReferenceEquals(session, _session))
                    BeginEyedropper(label, color => picker.Color = color);
            });
        };
        panel.Children.Add(button);
        return panel;
    }

    // 펜·도형·텍스트 등 현재 도구 색상을 이미지에서 선택합니다.
    private void CommonEyedropperButton_Click(object sender, RoutedEventArgs e) =>
        BeginEyedropper("도구 색상", ApplySampledToolColor);

    // 기존 색상 선택 경로에 임의 색상을 전달하여 현재 주석과 다음 그리기에 함께 반영합니다.
    private void ApplySampledToolColor(Color color)
    {
        SetSelectedComboValue(ColorSelector, FormatSampleColor(color), true);
        EndAnnotationOptionInput(ColorSelector);
    }

    // 편집 입력을 완료하고 현재 이미지와 수신 색상 입력기를 한 번의 추출 작업으로 고정합니다.
    private void BeginEyedropper(string label, Action<Color> apply)
    {
        if (_isClosed || _session is null || _isEffectApplying || OriginalViewButton.IsChecked == true) return;
        CancelEyedropper();
        CommitInlineTextEdit();
        CancelImageDrop();
        CancelCanvasResize();
        if (EditorEffectPanel.Visibility != Visibility.Visible) RenderSession();
        if (_surfaceBitmap is null) return;
        _eyedropperPreviousStatus = EditorStatusText.Text;
        _eyedropperLabel = label;
        _eyedropperSession = _session;
        _eyedropperRevision = _session.Revision;
        _eyedropperLoadVersion = _imageLoadVersion;
        _eyedropperApply = apply;
        _eyedropperPoint = null;
        ColorSampleLayer.SetSamplingActive(true);
        EditorStatusText.Text = $"{label} 스포이드 · 이미지 클릭으로 적용 · Esc 또는 오른쪽 클릭으로 취소";
        FocusEditorRootForKeyboardShortcuts();
    }

    // 화면 배율과 스크롤에 독립적인 이미지 내부 좌표에서 표시 버퍼의 한 픽셀만 읽습니다.
    private Color? SampleDisplayedColor(Point point)
    {
        var bitmap = _surfaceBitmap;
        var width = ImageSurface.Width;
        var height = ImageSurface.Height;
        if (bitmap is null || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
            point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height) return null;
        var x = Math.Min(bitmap.PixelWidth - 1, (int)Math.Floor(point.X / width * bitmap.PixelWidth));
        var y = Math.Min(bitmap.PixelHeight - 1, (int)Math.Floor(point.Y / height * bitmap.PixelHeight));
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Position = checked(((long)y * bitmap.PixelWidth + x) * 4);
        Span<byte> bgra = stackalloc byte[4];
        stream.ReadExactly(bgra);
        return Color.FromArgb(bgra[3], UnpremultiplySample(bgra[2], bgra[3]),
            UnpremultiplySample(bgra[1], bgra[3]), UnpremultiplySample(bgra[0], bgra[3]));
    }

    // 미리 곱한 알파를 되돌려 반투명 픽셀의 색상이 어둡게 추출되지 않게 합니다.
    private static byte UnpremultiplySample(byte channel, byte alpha) => alpha == 0 ? (byte)0 :
        (byte)Math.Min(255, (channel * 255 + alpha / 2) / alpha);

    // 투명도를 포함한 색상값을 도구와 배경이 공유하는 문자열 형식으로 표시합니다.
    private static string FormatSampleColor(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    // 다른 기록이나 편집 변경 뒤에는 이전 색상 입력기로 값을 전달하지 않습니다.
    private bool IsEyedropperTargetCurrent() => !_isClosed && _eyedropperApply is not null &&
        ReferenceEquals(_eyedropperSession, _session) && _imageLoadVersion == _eyedropperLoadVersion &&
        _session?.Revision == _eyedropperRevision && !_isEffectApplying;

    // 유효한 이미지 픽셀을 선택했을 때만 추출을 끝내고 해당 색상 입력기에 한 번 적용합니다.
    private bool CompleteEyedropper(Point point)
    {
        if (!IsEyedropperTargetCurrent()) { CancelEyedropper(); return false; }
        if (SampleDisplayedColor(point) is not { } color) return false;
        var apply = _eyedropperApply!;
        var label = _eyedropperLabel;
        CancelEyedropper(restoreStatus: false);
        apply(color);
        EndAnnotationOptionDisplay();
        EditorStatusText.Text = $"{label}: {FormatSampleColor(color)} 적용";
        return true;
    }

    // 포인터 이동은 색상값만 미리 표시하며 이미지나 옵션을 변경하지 않습니다.
    private void ColorSampleLayer_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (!IsEyedropperTargetCurrent()) { CancelEyedropper(); return; }
        _eyedropperPoint = e.GetCurrentPoint(ImageSurface).Position;
        if (SampleDisplayedColor(_eyedropperPoint.Value) is { } color)
            EditorStatusText.Text = $"{_eyedropperLabel} 스포이드 · {FormatSampleColor(color)} · 클릭으로 적용 · Esc로 취소";
    }

    // 스포이드 클릭을 그리기로 전달하지 않고 왼쪽은 확정, 오른쪽은 취소합니다.
    private void ColorSampleLayer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        var point = e.GetCurrentPoint(ImageSurface);
        if (point.Properties.IsRightButtonPressed) CancelEyedropper();
        else if (point.Properties.IsLeftButtonPressed) CompleteEyedropper(point.Position);
    }

    // 취소와 수명 종료 시 색상을 바꾸지 않고 입력 계층과 콜백을 정리합니다.
    private void CancelEyedropper(bool restoreStatus = true)
    {
        if (_eyedropperApply is null) return;
        _eyedropperApply = null;
        _eyedropperSession = null;
        _eyedropperPoint = null;
        ColorSampleLayer.SetSamplingActive(false);
        if (restoreStatus) EditorStatusText.Text = _eyedropperPreviousStatus;
    }

    // 속성 입력기를 다시 만들 때 팝업에서 예약된 스포이드 요청도 무효화합니다.
    private void InvalidateColorEditors()
    {
        CancelEyedropper();
        _colorEditorsVersion++;
    }

    // 추출 중 편집 단축키를 막고 Esc는 추출만 취소하며 Enter는 마지막 위치의 색을 확정합니다.
    private bool HandleEyedropperKey(KeyRoutedEventArgs e)
    {
        if (_eyedropperEscapePendingRelease && e.Key == VirtualKey.Escape) { e.Handled = true; return true; }
        if (_eyedropperApply is null) return false;
        e.Handled = true;
        if (e.Key == VirtualKey.Escape)
        {
            _eyedropperEscapePendingRelease = true;
            CancelEyedropper();
        }
        else if (e.Key == VirtualKey.Enter && _eyedropperPoint is { } point) CompleteEyedropper(point);
        return true;
    }

    // 취소에 사용한 Escape 키를 놓으면 다음 독립 입력부터 기존 편집기 동작을 허용합니다.
    private void Eyedropper_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) _eyedropperEscapePendingRelease = false;
    }
}
