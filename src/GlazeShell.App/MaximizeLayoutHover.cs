using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace GlazeShell.App;

internal sealed class MaximizeLayoutHover : IDisposable
{
    private const int DwellMs = 460;
    private const int PointerGraceMs = 600;
    private readonly DispatcherQueueTimer _timer;
    private readonly Func<bool> _reduceMotion;
    private Window? _popup;
    private SnapLayoutPicker? _picker;
    private nint _handle;
    private nint _candidate;
    private nint _target;
    private nint _lastForeground;
    private (int X, int Y) _lastPoint;
    private bool _lastHit;
    private bool _wasMaximized;
    private long _hoverSince;
    private long _lastInside;
    private PixelRect _bounds;

    internal MaximizeLayoutHover(DispatcherQueue queue, Func<bool> reduceMotion)
    {
        _reduceMotion = reduceMotion;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(90);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    private void Tick()
    {
        if (!OverlayWindow.TryGetCursorScreenPosition(out var x, out var y)) return;
        var now = Environment.TickCount64;
        var foreground = MaximizeButtonHitTest.ForegroundWindow;
        var inside = _target != 0 && x >= _bounds.X && x < _bounds.X + _bounds.Width &&
            y >= _bounds.Y && y < _bounds.Y + _bounds.Height;

        if (MaximizeButtonHitTest.IsEscapeDown ||
            (OverlayWindow.IsLeftButtonDown() && !inside) ||
            (_target != 0 && (_target != foreground || _wasMaximized != MaximizeButtonHitTest.IsMaximized(_target))))
        {
            Hide();
            _candidate = 0;
            _lastForeground = 0;
            return;
        }

        if (inside)
        {
            _lastInside = now;
            return;
        }

        if ((x, y) != _lastPoint || foreground != _lastForeground)
        {
            _lastPoint = (x, y);
            _lastForeground = foreground;
            _lastHit = MaximizeButtonHitTest.IsOverButton(foreground, x, y);
        }

        if (!_lastHit)
        {
            _candidate = 0;
            if (_target != 0 && now - _lastInside >= PointerGraceMs) Hide();
            return;
        }

        if (_target != 0)
        {
            _lastInside = now;
            return;
        }

        if (_candidate != foreground)
        {
            _candidate = foreground;
            _hoverSince = now;
        }
        else if (now - _hoverSince >= DwellMs)
        {
            if (MaximizeButtonHitTest.IsOverButton(foreground, x, y))
                Show(foreground, x, y, now);
            else
            {
                _candidate = 0;
                _lastHit = false;
            }
        }
    }

    private void Show(nint window, int x, int y, long now)
    {
        if (!WindowMoveMonitor.TryGetWorkArea(window, out var work)) return;
        if (_popup is null)
        {
            _picker = new SnapLayoutPicker();
            _picker.LayoutInvoked += Select;
            _popup = new Window { Content = _picker };
            _popup.AppWindow.IsShownInSwitchers = false;
            if (_popup.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            _handle = WinRT.Interop.WindowNative.GetWindowHandle(_popup);
            OverlayWindow.MakeTopMostToolWindow(_handle, useRedirectionBitmap: true);
            OverlayWindow.SetNonActivating(_handle, true);
        }

        var scale = OverlayWindow.GetScaleFactor(window);
        var width = Math.Min(work.Width, (int)Math.Round(330 * scale));
        var height = (int)Math.Ceiling(84 * scale);
        var left = Math.Clamp(x - width + (int)Math.Round(44 * scale), work.X, work.X + work.Width - width);
        var belowButton = y + (int)Math.Ceiling(36 * scale);
        var belowCaption = OverlayWindow.TryGetWindowBounds(window, out var frame)
            ? frame.Y + (int)Math.Ceiling(62 * scale) : belowButton;
        var top = Math.Max(work.Y, Math.Max(belowButton, belowCaption));
        if (width <= 0 || top + height > work.Y + work.Height) return;

        _bounds = new PixelRect(left, top, width, height);
        _target = window;
        _wasMaximized = MaximizeButtonHitTest.IsMaximized(window);
        _lastInside = now;
        _popup.AppWindow.MoveAndResize(new RectInt32(left, top, width, height));
        var radius = (int)Math.Round(18 * scale);
        _ = OverlayWindow.ApplyRoundedRegions(_handle, [new PixelRegion(new PixelRect(0, 0, width - 1, height - 1), radius)]);
        _picker!.Reveal(_reduceMotion(), fixedBackdrop: true);
        OverlayWindow.ShowWithoutActivation(_handle);
    }

    private void Select(int layout)
    {
        var window = _target;
        Hide();
        _candidate = 0;
        _ = MaximizeButtonHitTest.TryPlace(window, layout);
    }

    private void Hide()
    {
        if (_target == 0) return;
        _target = 0;
        _picker?.Reset();
        OverlayWindow.HideWithoutActivation(_handle);
    }

    public void Dispose()
    {
        _timer.Stop();
        Hide();
        _popup?.Close();
    }
}
