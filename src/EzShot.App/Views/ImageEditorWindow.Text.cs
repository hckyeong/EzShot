using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SkiaSharp;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private ShareXEditorSession? _inlineTextSession;
    private Guid? _inlineAnnotationId;
    private SKPoint _inlineTextPosition;
    private string _inlineTextToolId = "Text";
    private bool _inlineComposing;
    private bool _inlineCompositionEnding;
    private bool _completingInlineText;

    // 새 텍스트는 빈 입력기로 시작하고 기존 주석은 내용과 글꼴·굵기를 복원합니다.
    private void BeginInlineTextEdit(SKPoint position, Annotation? selected = null)
    {
        if (_session is not { } session || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible) return;
        CompleteInlineTextEdit();
        _inlineTextSession = session;
        _inlineAnnotationId = selected?.Id;
        _inlineTextPosition = position;
        _inlineTextToolId = selected is SpeechBalloonAnnotation ? "SpeechBalloon" : selected is TextAnnotation ? "Text" : session.ToolId;
        InlineTextEditor.Text = selected switch
        {
            TextAnnotation text => text.Text,
            SpeechBalloonAnnotation balloon => balloon.Text,
            _ => string.Empty
        };
        var fontSize = selected switch
        {
            TextAnnotation text => text.FontSize,
            SpeechBalloonAnnotation balloon => balloon.FontSize,
            _ => GetSelectedTextSize()
        };
        _synchronizingSelection = true;
        try { TextSizeNumberBox.Value = fontSize; }
        finally { _synchronizingSelection = false; }
        var family = selected switch
        {
            TextAnnotation text => text.FontFamily,
            SpeechBalloonAnnotation balloon => balloon.FontFamily,
            _ => Convert.ToString(session.GetOption(_inlineTextToolId + ".fontFamily")) ?? "Noto Sans KR"
        };
        var bold = selected switch { TextAnnotation text => text.IsBold, SpeechBalloonAnnotation balloon => balloon.IsBold, _ => false };
        InlineTextEditor.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(family);
        InlineTextEditor.FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
        UpdateInlineTextLayout();
        InlineTextEditor.Visibility = Visibility.Visible;
        InlineTextEditor.Focus(FocusState.Programmatic);
        InlineTextEditor.SelectAll();
        EditorStatusText.Text = "이미지에 직접 입력하세요. Enter로 확정, Shift+Enter로 줄바꿈, Esc로 취소합니다.";
    }

    // 배율이 달라져도 입력 중인 텍스트의 원본 위치와 글자 크기를 따라 표시합니다.
    private void UpdateInlineTextLayout()
    {
        if (_inlineTextSession is null) return;
        InlineTextEditor.FontSize = Math.Clamp(GetSelectedTextSize() * _imageZoom, 12, 100);
        Canvas.SetLeft(InlineTextEditor, Math.Max(0, _inlineTextPosition.X * _imageZoom));
        Canvas.SetTop(InlineTextEditor, Math.Max(0, _inlineTextPosition.Y * _imageZoom));
    }

    // 속성 입력으로 이동할 때 내용을 확정한 텍스트를 선택해 글자 크기를 계속 수정할 수 있게 합니다.
    private void CompleteInlineTextForPropertyInput()
    {
        if (_inlineTextSession is not { } session || _inlineComposing || _completingInlineText) return;
        var id = _inlineAnnotationId;
        var count = session.Core.Annotations.Count;
        CompleteInlineTextEdit();
        if (!ReferenceEquals(session, _session) || _isClosed) return;
        var annotation = id is not null
            ? session.Core.Annotations.FirstOrDefault(item => item.Id == id)
            : session.Core.Annotations.Count == count + 1 ? session.Core.Annotations.Last() : null;
        if (annotation is not null) session.Core.Select(annotation);
    }

    // 텍스트 도구에서도 선택의 손잡이·본문은 먼저 조작하고 빈 곳에서만 새 입력을 시작합니다.
    private bool ShouldBeginInlineTextEdit(SKPoint point) =>
        _session is { ToolId: "Text" or "SpeechBalloon" } session && !session.CanInteractWithSelection(point);

    // 선택·텍스트 도구에서 텍스트를 두 번 클릭하면 기존 주석의 내용을 재편집합니다.
    private void ImageSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var selected = _session?.Core.SelectedAnnotation;
        if (selected is not TextAnnotation && selected is not SpeechBalloonAnnotation || _session?.ToolId is not ("Select" or "Text" or "SpeechBalloon")) return;
        BeginInlineTextEdit(new SKPoint(selected.GetBounds().Left, selected.GetBounds().Top), selected);
        e.Handled = true;
    }

    // 한글 조합과 Shift+Enter 줄바꿈은 입력기에 맡기고 Enter는 확정, Esc는 취소합니다.
    private void InlineTextEditor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_inlineComposing || _inlineCompositionEnding) return;
        if (e.Key == VirtualKey.Enter)
        {
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0) return;
            e.Handled = true;
            CompleteInlineTextEdit();
            FocusEditorRootForKeyboardShortcuts();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelInlineTextEdit();
            FocusEditorRootForKeyboardShortcuts();
        }
    }

    // 한글 조합이 시작되면 편집기 명령으로 키를 소비하지 않습니다.
    private void InlineTextEditor_TextCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _inlineComposing = true;

    // 조합 종료와 같은 키 이벤트가 주석 확정까지 연쇄되지 않도록 한 차례 보호합니다.
    private void InlineTextEditor_TextCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _inlineComposing = false;
        _inlineCompositionEnding = true;
        DispatcherQueue.TryEnqueue(() => _inlineCompositionEnding = false);
    }

    // 속성으로 이동하면 선택을 유지하고 다른 곳으로 이동하면 기존처럼 텍스트를 확정합니다.
    private void InlineTextEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_completingInlineText) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _inlineTextSession is null) return;
            var focused = FocusManager.GetFocusedElement(IntegratedResultRoot.XamlRoot);
            if (_inlineComposing || ReferenceEquals(focused, InlineTextEditor)) return;
            if (IsEventSourceWithinElement(focused, ToolPropertiesPanel)) CompleteInlineTextForPropertyInput();
            else CompleteInlineTextEdit();
        });
    }

    // 텍스트는 실제 글자 경계로 한 번 확정하고 입력기와 선택 손잡이를 함께 해제합니다.
    private void CompleteInlineTextEdit()
    {
        if (_inlineTextSession is not { } session || _inlineComposing || _completingInlineText) return;
        _completingInlineText = true;
        var annotationId = _inlineAnnotationId;
        var content = InlineTextEditor.Text;
        var width = (float)Math.Max(180 / _imageZoom, InlineTextEditor.ActualWidth / _imageZoom);
        var height = (float)Math.Max(GetSelectedTextSize() * 1.5, InlineTextEditor.ActualHeight / _imageZoom);
        CancelInlineTextEdit();
        try
        {
            if (!ReferenceEquals(session, _session) || _isClosed) return;
            if (annotationId is not null && session.Core.SelectedAnnotation?.Id != annotationId) return;
            if (_inlineTextToolId == "Text")
            {
                session.CommitText(_inlineTextPosition, content, annotationId);
            }
            else if (annotationId is not null)
            {
                if (session.Core.SelectedAnnotation?.Id != annotationId) return;
                SetEditorOption(_inlineTextToolId + ".text", content);
            }
            else if (!string.IsNullOrWhiteSpace(content))
            {
                session.SelectTool(_inlineTextToolId);
                SetEditorOption(_inlineTextToolId + ".text", content);
                session.PointerPressed(_inlineTextPosition);
                session.PointerMoved(new SKPoint(_inlineTextPosition.X + width, _inlineTextPosition.Y + height));
                session.PointerReleased(new SKPoint(_inlineTextPosition.X + width, _inlineTextPosition.Y + height));
            }
            session.Core.Deselect();
            _displayedSelectionRevision = -1;
            DrawSelectionHandles();
        }
        catch (Exception ex) { if (ReferenceEquals(session, _session)) EditorStatusText.Text = $"텍스트를 적용할 수 없습니다. {ex.Message}"; }
        finally { _completingInlineText = false; }
    }

    // 입력기를 비우고 닫되 이미 확정된 주석 내용과 원본은 보존합니다.
    private void CancelInlineTextEdit()
    {
        _inlineTextSession = null;
        _inlineAnnotationId = null;
        _inlineComposing = _inlineCompositionEnding = false;
        if (InlineTextEditor is not null)
        {
            InlineTextEditor.Visibility = Visibility.Collapsed;
            InlineTextEditor.Text = string.Empty;
        }
    }
}
