using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace EzShot.App.Services;

// 비동기 편집 교체 동안 포인터와 키보드 입력을 막고 이전 활성 상태를 복원합니다.
internal sealed class EditorInputBlocker : IDisposable
{
    private readonly UIElement _root;
    private readonly bool _hitTestVisible;
    private readonly List<(Control Control, bool Enabled)> _controls = new();
    private bool _disposed;

    // 상위 컨트롤만 비활성화하여 하위 컨트롤의 고유 설정을 보존합니다.
    public EditorInputBlocker(UIElement root)
    {
        _root = root;
        _hitTestVisible = root.IsHitTestVisible;
        root.IsHitTestVisible = false;
        DisableControls(root);
    }

    // 컨트롤을 만나면 상속된 비활성 상태를 사용하고 나머지 시각 트리를 순회합니다.
    private void DisableControls(DependencyObject element)
    {
        if (element is Control control)
        {
            _controls.Add((control, control.IsEnabled));
            control.IsEnabled = false;
            return;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            DisableControls(VisualTreeHelper.GetChild(element, i));
    }

    // 성공·실패와 무관하게 사용자 입력 상태를 원래대로 돌립니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _root.IsHitTestVisible = _hitTestVisible;
        foreach (var (control, enabled) in _controls) control.IsEnabled = enabled;
    }
}
