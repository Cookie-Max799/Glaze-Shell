using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private void OnAdaptiveTooltipOpened(object sender, RoutedEventArgs args)
    {
        if (sender is not ToolTip tooltip) return;
        // Let the popup finish layout while transparent so sampling does not read the tooltip itself.
        tooltip.Opacity = 0;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_closed || !tooltip.IsOpen) return;

            var pixels = !_themes.HighContrast && _themes.TransparencyEnabled &&
                         TooltipScreenBounds(tooltip) is { } area
                ? ScreenLuminance.Sample(area.X, area.Y, area.Width, area.Height)
                : null;
            var colors = _themes.GetTooltipColors(pixels);
            tooltip.Background = new SolidColorBrush(colors.Fill);
            tooltip.BorderBrush = new SolidColorBrush(colors.Border);
            var foreground = new SolidColorBrush(colors.Text);
            tooltip.Foreground = foreground;
            if (tooltip.Content is TextBlock text) text.Foreground = foreground;
            tooltip.Opacity = 1;
        })) tooltip.Opacity = 1;
    }

    private void OnAdaptiveTooltipClosed(object sender, RoutedEventArgs args)
    {
        if (sender is ToolTip tooltip) tooltip.Opacity = 0;
    }

    private RectInt32? TooltipScreenBounds(ToolTip tooltip)
    {
        if (_monitorTarget.Target is not { } target ||
            !OverlayWindow.TryGetWindowBounds(_hwnd, out var host))
            return null;

        var monitor = target.Bounds;
        var width = Math.Clamp((int)Math.Round(Math.Max(60, tooltip.ActualWidth) * _scale), 1, monitor.Width);
        var height = Math.Clamp((int)Math.Round(Math.Max(20, tooltip.ActualHeight) * _scale), 1, monitor.Height);

        if (tooltip.ActualWidth > 0 && tooltip.ActualHeight > 0)
        {
            try
            {
                var origin = tooltip.TransformToVisual(Root).TransformPoint(new Point(0, 0));
                if (double.IsFinite(origin.X) && double.IsFinite(origin.Y))
                {
                    var x = host.X + (int)Math.Round(origin.X * _scale);
                    var y = host.Y + (int)Math.Round(origin.Y * _scale);
                    // A detached WinUI popup can report its own origin (0,0), not the host's.
                    if (y >= _screenTop + 1 && x >= monitor.X - width && x < (monitor.X + monitor.Width) &&
                        y < (monitor.Y + monitor.Height))
                        return ClipTooltip(x, y);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // Approximate the native placement from its anchor when the popup is detached.
            }
        }

        if (tooltip.PlacementTarget is FrameworkElement anchor)
        {
            try
            {
                var bounds = anchor.TransformToVisual(Root).TransformBounds(
                    new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
                if (double.IsFinite(bounds.X) && double.IsFinite(bounds.Y))
                    return ClipTooltip(host.X + (int)Math.Round((bounds.X + bounds.Width / 2) * _scale) - width / 2,
                        host.Y + (int)Math.Round((bounds.Y + bounds.Height + 4) * _scale));
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
            }
        }

        if (!OverlayWindow.TryGetCursorScreenPosition(out var cursorX, out var cursorY)) return null;
        return ClipTooltip(cursorX - width / 2,
            Math.Max(cursorY + 9, host.Y + (int)Math.Round(BarHeight * _scale)));

        RectInt32 ClipTooltip(int left, int top) => new(
            Math.Clamp(left, monitor.X, (monitor.X + monitor.Width) - width),
            Math.Clamp(top, monitor.Y, (monitor.Y + monitor.Height) - height), width, height);
    }
}
