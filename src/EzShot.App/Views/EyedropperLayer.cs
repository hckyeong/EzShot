using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

// 색상 추출 중 이미지 위에서만 십자 커서를 사용하는 투명 입력 계층입니다.
public sealed class EyedropperLayer : Grid
{
    private InputSystemCursor? _cursor;

    // 로드와 언로드에 맞춰 추출 중에만 커서를 소유합니다.
    public EyedropperLayer()
    {
        Loaded += LayerLoaded;
        Unloaded += LayerUnloaded;
    }

    // 실제 추출을 시작할 때만 십자 커서를 생성하고 취소 시 바로 해제합니다.
    internal void SetSamplingActive(bool active)
    {
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active && IsLoaded) LayerLoaded(this, new RoutedEventArgs());
        else if (!active) LayerUnloaded(this, new RoutedEventArgs());
    }

    // 보이는 추출 계층에만 색상 선택 위치를 알리는 십자 커서를 지정합니다.
    private void LayerLoaded(object sender, RoutedEventArgs e)
    {
        if (Visibility != Visibility.Visible) return;
        _cursor ??= InputSystemCursor.Create(InputSystemCursorShape.Cross);
        ProtectedCursor = _cursor;
    }

    // 커서 참조를 먼저 해제하여 폐기한 커서가 입력 계층에 남지 않게 합니다.
    private void LayerUnloaded(object sender, RoutedEventArgs e)
    {
        ProtectedCursor = null;
        _cursor?.Dispose();
        _cursor = null;
    }
}
