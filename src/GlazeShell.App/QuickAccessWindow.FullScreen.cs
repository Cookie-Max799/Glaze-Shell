using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private RectInt32? _beforeFullScreen;

    private bool IsFullScreen => _beforeFullScreen.HasValue;
    internal bool CanDismissFromOutside => !IsPinned && !IsFullScreen;

    private void OnEnterFullScreen(object sender, RoutedEventArgs e) => SetFullScreen(true);

    private void OnExitFullScreen(object sender, RoutedEventArgs e) => SetFullScreen(false);

    private void OnShelfViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (IsFullScreen && args.NewSize.Height > 0) PreviewHost.Height = args.NewSize.Height;
    }

    private void SetFullScreen(bool enabled, bool returnFocus = true)
    {
        if (_closed || IsFullScreen == enabled) return;

        if (enabled)
        {
            if (!_presented || !IsOpenOrOpening || _hiddenForSwitcher || !_previewOnly || CurrentSlot is null)
                return;

            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            if (display is null) return;
            var bounds = display.OuterBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            EndShelfDrag(commitResize: false);
            EndWindowPreviewPan();
            _adaptiveHeight.Stop();
            ShelfAudioFlyout.Hide();
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            _beforeFullScreen = new RectInt32(position.X, position.Y, size.Width, size.Height);
            ApplyFullScreenChrome();
            ShelfViewport.ChangeView(null, 0, null, disableAnimation: true);
            ResizeShelfWindow(bounds);
            KeepShelfOutOfSwitchers();
            ExitFullScreenButton.Focus(FocusState.Programmatic);
        }
        else
        {
            var previous = _beforeFullScreen!.Value;
            _beforeFullScreen = null;
            ApplyFullScreenChrome();
            if (!_presented || !IsOpenOrOpening) return;

            ResizeShelfWindow(previous);
            KeepShelfOutOfSwitchers();
            _shownAtTick = Environment.TickCount64;
            _receivedInputFocus = returnFocus;
            _adaptiveHeight.Start();
            if (returnFocus) MiniFullScreenButton.Focus(FocusState.Programmatic);
        }
    }

    private void ApplyFullScreenChrome()
    {
        var full = IsFullScreen;
        FullScreenBar.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        Root.Padding = full ? new Thickness(0) : new Thickness(10, 8, 10, 6);
        PreviewFrame.Padding = full ? new Thickness(0) : new Thickness(2);
        PreviewFrame.BorderThickness = full ? new Thickness(0) : new Thickness(1);
        PreviewFrame.CornerRadius = new CornerRadius(full ? 0 : 19);
        ShelfViewport.VerticalScrollBarVisibility = full ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ShelfViewport.VerticalScrollMode = full ? ScrollMode.Disabled : ScrollMode.Auto;
        UpdateShelfChrome();
        UpdateWindowSurfaceClip();
    }
}
