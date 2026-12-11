using System.Diagnostics;
using GlazeShell.Core.Display;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;

namespace GlazeShell.App;

/// <summary>Measures the content, not the current scroll viewport, and animates the native bottom edge.</summary>
internal sealed class AdaptivePopupHeight
{
    private readonly Window _window;
    private readonly FrameworkElement _content;
    private readonly Thickness _padding;
    private readonly Func<bool> _reduceMotion;
    private readonly UiFrameLoop _frameLoop;
    private readonly Action<RectInt32>? _resize;
    private bool _visible;
    private bool _measureQueued;
    private double _scale = 1;
    private int _from;
    private int _target;
    private long _started;

    internal AdaptivePopupHeight(Window window, FrameworkElement content, Thickness padding, Func<bool> reduceMotion,
        Action<RectInt32>? resize = null)
    {
        _window = window;
        _content = content;
        _padding = padding;
        _reduceMotion = reduceMotion;
        _resize = resize;
        _frameLoop = new UiFrameLoop(window.DispatcherQueue, Animate);
        _content.SizeChanged += (_, _) => RequestMeasure();
        window.Closed += (_, _) => Stop();
    }

    internal int InitialHeight(int width, int left, int top, double scale)
    {
        _scale = Math.Max(0.1, scale);
        return Measure(width, left, top);
    }

    internal void Start()
    {
        _visible = true;
        _target = _window.AppWindow.Size.Height;
        RequestMeasure();
    }

    internal void Stop()
    {
        _visible = false;
        _frameLoop.Stop();
    }

    internal void RequestMeasure()
    {
        if (!_visible || _measureQueued) return;
        _measureQueued = _window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _measureQueued = false;
            if (!_visible) return;
            var size = _window.AppWindow.Size;
            var position = _window.AppWindow.Position;
            var height = Measure(size.Width, position.X, position.Y);
            if (height == _target) return;
            _from = size.Height;
            _target = height;
            _started = Stopwatch.GetTimestamp();
            if (_reduceMotion()) { Apply(_target); _frameLoop.Stop(); }
            else _frameLoop.Start();
        });
    }

    private int Measure(int width, int left, int top)
    {
        var inner = Math.Max(1, width / _scale - _padding.Left - _padding.Right);
        _content.Measure(new Size(inner, double.PositiveInfinity));
        var height = (_content.DesiredSize.Height + _padding.Top + _padding.Bottom) * _scale;
        var display = DisplayArea.GetFromPoint(new PointInt32(left + width / 2, top), DisplayAreaFallback.Nearest)
            ?? DisplayArea.Primary;
        var work = display.WorkArea;
        var available = work.Y + work.Height - top - (8 * _scale);
        return Math.Max(1, (int)Math.Ceiling(PopupHeightMotion.Fit(height, available)));
    }

    private void Animate()
    {
        if (!_visible) { _frameLoop.Stop(); return; }
        var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        var done = _reduceMotion() || elapsed >= PopupHeightMotion.DurationMilliseconds;
        var height = done ? _target :
            (int)Math.Round(PopupHeightMotion.Interpolate(_from, _target, elapsed));
        Apply(height);
        if (done) _frameLoop.Stop();
    }

    private void Apply(int height)
    {
        var size = _window.AppWindow.Size;
        if (size.Height == height) return;
        if (_resize is null)
        {
            _window.AppWindow.Resize(new SizeInt32(size.Width, height));
            return;
        }
        var position = _window.AppWindow.Position;
        _resize(new RectInt32(position.X, position.Y, size.Width, height));
    }
}
