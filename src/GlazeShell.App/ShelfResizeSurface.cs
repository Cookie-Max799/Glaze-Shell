using GlazeShell.Core.Display;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace GlazeShell.App;

internal sealed class ShelfResizeSurface : IDisposable
{
    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly nint _handle;
    private readonly UiFrameLoop _frames;
    private readonly bool _keepWindowShape;
    private readonly Action? _settled;
    private (int Width, int Height)? _shown;
    private (int Width, int Height)? _observed;
    private int _radius;
    private int _appliedRadius;
    private long _lastResize;

    internal ShelfResizeSurface(Window window, FrameworkElement root, bool keepWindowShape = false, Action? settled = null)
    {
        _window = window;
        _root = root;
        _keepWindowShape = keepWindowShape;
        _settled = settled;
        _handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _frames = new UiFrameLoop(window.DispatcherQueue, Advance);
        root.SizeChanged += OnRootSizeChanged;
    }

    internal void Resize(RectInt32 bounds, int cornerRadiusDips)
    {
        var size = _window.AppWindow.Size;
        _radius = (int)Math.Round(cornerRadiusDips * Scale);
        if (size.Width == bounds.Width && size.Height == bounds.Height)
        {
            if (_keepWindowShape)
            {
                var layout = Measure(size);
                SetVisible(Intersect(_shown ?? layout, layout));
                if (layout.Width < size.Width || layout.Height < size.Height)
                {
                    _lastResize = Environment.TickCount64;
                    _frames.Start();
                }
            }
            var position = _window.AppWindow.Position;
            if (position.X != bounds.X || position.Y != bounds.Y)
                _window.AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
            return;
        }

        var laidOut = Measure(size);
        var safe = Intersect(_shown ?? laidOut, laidOut);
        var next = (Width: bounds.Width, Height: bounds.Height);
        // Keep the new HWND pixels masked until WinUI has painted a matching client.
        SetVisible(Intersect(safe, next));
        _lastResize = Environment.TickCount64;
        _window.AppWindow.MoveAndResize(bounds);
        if (_shown.HasValue) _frames.Start();
    }

    private double Scale => _root.XamlRoot?.RasterizationScale ?? 1;

    private (int Width, int Height) Measure(SizeInt32 native)
    {
        var scale = Scale;
        var client = OverlayWindow.ReadClientSize(_handle) ?? (native.Width, native.Height);
        var frameWidth = Math.Max(0, native.Width - client.Width);
        var frameHeight = Math.Max(0, native.Height - client.Height);
        return (Math.Clamp((int)Math.Round(_root.ActualWidth * scale) + frameWidth, 1, Math.Max(1, native.Width)),
            Math.Clamp((int)Math.Round(_root.ActualHeight * scale) + frameHeight, 1, Math.Max(1, native.Height)));
    }

    private void Advance()
    {
        var native = _window.AppWindow.Size;
        var measured = Measure(native);
        var previous = _observed;
        _observed = measured;
        if (previous is { } rendered)
        {
            if (measured == rendered &&
                measured.Width >= native.Width - 1 && measured.Height >= native.Height - 1 &&
                Environment.TickCount64 - _lastResize >= 40)
            {
                if (_keepWindowShape)
                {
                    SetVisible((native.Width, native.Height));
                    _frames.Stop();
                }
                else Reset();
                _settled?.Invoke();
                return;
            }
            SetVisible(Intersect(measured, rendered));
        }
        if (Environment.TickCount64 - _lastResize > 500)
        {
            _frames.Stop();
            _settled?.Invoke();
        }
    }

    private void SetVisible((int Width, int Height) size)
    {
        if (_shown == size && _appliedRadius == _radius) return;
        var exactBounds = new PixelRect(0, 0, size.Width, size.Height);
        if (OverlayWindow.ApplyRoundedRegion(_handle, new PixelRegion(exactBounds, _radius),
            redraw: true, clip: exactBounds))
        {
            _shown = size;
            _appliedRadius = _radius;
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_shown.HasValue)
        {
            if (!_frames.IsRunning) _observed = null;
            _frames.Start();
        }
    }

    internal void Reset()
    {
        _frames.Stop();
        _observed = null;
        if (_shown.HasValue) _ = OverlayWindow.ClearWindowRegion(_handle);
        _shown = null;
    }

    public void Dispose()
    {
        _root.SizeChanged -= OnRootSizeChanged;
        Reset();
    }

    private static (int Width, int Height) Intersect((int Width, int Height) a, (int Width, int Height) b) =>
        (Math.Min(a.Width, b.Width), Math.Min(a.Height, b.Height));
}
