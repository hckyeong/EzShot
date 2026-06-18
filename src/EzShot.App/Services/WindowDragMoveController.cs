using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace EzShot.App.Services;

internal sealed class WindowDragMoveController : IDisposable
{
    private readonly FrameworkElement _dragSurface;
    private readonly InputNonClientPointerSource _nonClientPointerSource;

    private bool _isDisposed;

    public WindowDragMoveController(Window window, FrameworkElement dragSurface)
    {
        ArgumentNullException.ThrowIfNull(window);

        _dragSurface = dragSurface ?? throw new ArgumentNullException(nameof(dragSurface));
        _nonClientPointerSource = InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id);

        _dragSurface.Loaded += WindowRoot_Loaded;
        _dragSurface.SizeChanged += WindowRoot_SizeChanged;
        UpdateDragRegions();
    }

    public void UpdateDragRegions()
    {
        if (_isDisposed)
        {
            return;
        }

        var scale = GetRasterizationScale();
        var width = ToPixelLength(_dragSurface.ActualWidth, scale);
        var height = ToPixelLength(_dragSurface.ActualHeight, scale);
        if (width <= 0 || height <= 0)
        {
            ClearDragRegions();
            return;
        }

        var captionRegions = new List<RectInt32>();
        AddCaptionRegion(captionRegions, 0, 0, width, height);

        var passthroughRegions = CreatePassthroughRegions(scale, width, height).ToArray();
        _nonClientPointerSource.SetRegionRects(NonClientRegionKind.Caption, captionRegions.ToArray());
        _nonClientPointerSource.SetRegionRects(NonClientRegionKind.Passthrough, passthroughRegions);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _dragSurface.Loaded -= WindowRoot_Loaded;
        _dragSurface.SizeChanged -= WindowRoot_SizeChanged;
        ClearDragRegions();
    }

    private void WindowRoot_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateDragRegions();
    }

    private void WindowRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDragRegions();
    }

    private void ClearDragRegions()
    {
        _nonClientPointerSource.ClearRegionRects(NonClientRegionKind.Caption);
        _nonClientPointerSource.ClearRegionRects(NonClientRegionKind.Passthrough);
    }

    private IEnumerable<RectInt32> CreatePassthroughRegions(double scale, int windowWidth, int windowHeight)
    {
        foreach (var element in EnumerateFrameworkElements(_dragSurface))
        {
            if (!IsPassthroughElement(element)
                || element.Visibility != Visibility.Visible
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            var region = TryCreateRegion(element, scale, windowWidth, windowHeight);
            if (region is not null)
            {
                yield return region.Value;
            }
        }
    }

    private static IEnumerable<FrameworkElement> EnumerateFrameworkElements(DependencyObject root)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element)
            {
                yield return element;
            }

            foreach (var descendant in EnumerateFrameworkElements(child))
            {
                yield return descendant;
            }
        }
    }

    private static bool IsPassthroughElement(FrameworkElement element)
    {
        return element is ButtonBase
            or Selector
            or Slider
            or MediaPlayerElement
            or TextBox
            or RichEditBox
            or ScrollViewer
            or ScrollBar
            or ListViewBase
            or ListViewItem
            || element.Name is "PreviewSurface" or "PreviewViewport" or "PreviewPlayer";
    }

    private RectInt32? TryCreateRegion(
        FrameworkElement element,
        double scale,
        int windowWidth,
        int windowHeight)
    {
        try
        {
            var bounds = element
                .TransformToVisual(_dragSurface)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

            var left = Math.Clamp(ToPixelFloor(bounds.X, scale), 0, windowWidth);
            var top = Math.Clamp(ToPixelFloor(bounds.Y, scale), 0, windowHeight);
            var right = Math.Clamp(ToPixelCeiling(bounds.X + bounds.Width, scale), 0, windowWidth);
            var bottom = Math.Clamp(ToPixelCeiling(bounds.Y + bounds.Height, scale), 0, windowHeight);
            if (right <= left || bottom <= top)
            {
                return null;
            }

            return new RectInt32(left, top, right - left, bottom - top);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private double GetRasterizationScale()
    {
        return _dragSurface.XamlRoot?.RasterizationScale ?? 1d;
    }

    private static void AddCaptionRegion(List<RectInt32> regions, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        regions.Add(new RectInt32(x, y, width, height));
    }

    private static int ToPixelLength(double value, double scale)
    {
        return Math.Max(0, (int)Math.Round(value * scale, MidpointRounding.AwayFromZero));
    }

    private static int ToPixelFloor(double value, double scale)
    {
        return (int)Math.Floor(value * scale);
    }

    private static int ToPixelCeiling(double value, double scale)
    {
        return (int)Math.Ceiling(value * scale);
    }
}
