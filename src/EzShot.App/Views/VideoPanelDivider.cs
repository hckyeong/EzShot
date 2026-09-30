using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

// 미리보기 아래에서 세로 높이 조절 커서를 제공하는 드래그 손잡이입니다.
public sealed class VideoPanelDivider : Grid
{
    private InputSystemCursor? _cursor;

    // 시각 트리의 수명에 맞춰 커서를 생성하고 해제합니다.
    public VideoPanelDivider()
    {
        Loaded += DividerLoaded;
        Unloaded += DividerUnloaded;
    }

    // 손잡이 위에서는 위아래 크기 조절 커서를 표시합니다.
    private void DividerLoaded(object sender, RoutedEventArgs e)
    {
        _cursor ??= InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        ProtectedCursor = _cursor;
    }

    // 창에서 분리되면 사용 중인 커서 참조와 자원을 해제합니다.
    private void DividerUnloaded(object sender, RoutedEventArgs e)
    {
        ProtectedCursor = null;
        _cursor?.Dispose();
        _cursor = null;
    }
}
