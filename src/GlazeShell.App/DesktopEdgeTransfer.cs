using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Windows.Graphics;
using System.Diagnostics;

namespace GlazeShell.App;

internal sealed class DesktopEdgeTransfer : IDisposable
{
    private readonly WindowMoveMonitor _monitor;
    private readonly DispatcherQueueTimer _timer;
    private readonly UiFrameLoop _transition;
    private readonly UiFrameLoop _edgeMotion;
    private readonly UiFrameLoop _previewMotion;
    private readonly Action<bool> _showLayouts;
    private readonly Action<bool> _showTopZones;
    private readonly Func<bool> _edgeTransferEnabled;
    private readonly string _arrangementMarker;
    private readonly Func<int, int, int?> _getLayout;
    private readonly Action<int?> _highlightLayout;
    private readonly Func<bool> _reduceMotion;
    private readonly Action<nint> _keepPanelsAbove;
    private Window? _guide;
    private Border? _surface;
    private nint _guideHandle;
    private nint _window;
    private PixelRect _start;
    private PixelRect _screen;
    private PixelRect _work;
    private IReadOnlyList<VirtualDesktopSlot> _desktops = [];
    private Guid? _target;
    private int _direction;
    private bool _guideTransfer;
    private int? _guideLayout;
    private long _armedAt;
    private long _releasedAt;
    private bool _disposed;
    private bool _restoreArrangement;
    private int _edgeMotionDirection;
    private long _edgeMotionStart;
    private long _previewMotionStart;
    private bool _edgeMotionHiding;
    private double _edgeMotionFrom;
    private double _edgeMotionAmount;
    private long _transitionStart;
    private (nint Window, Guid Desktop)? _pendingMove;

    internal DesktopEdgeTransfer(DispatcherQueue dispatcher, Action<bool> showLayouts,
        Func<int, int, int?> getLayout, Action<int?> highlightLayout, Func<bool> reduceMotion,
        Action<nint> keepPanelsAbove, Action<bool> showTopZones, Func<bool> edgeTransferEnabled,
        string arrangementMarker)
    {
        _showLayouts = showLayouts;
        _getLayout = getLayout;
        _highlightLayout = highlightLayout;
        _reduceMotion = reduceMotion;
        _keepPanelsAbove = keepPanelsAbove;
        _showTopZones = showTopZones;
        _edgeTransferEnabled = edgeTransferEnabled;
        _arrangementMarker = arrangementMarker;
        _transition = new UiFrameLoop(dispatcher, RenderTransition);
        _edgeMotion = new UiFrameLoop(dispatcher, RenderEdgeMotion);
        _previewMotion = new UiFrameLoop(dispatcher, RenderPreviewMotion);
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => Update();
        _monitor = new WindowMoveMonitor((hwnd, starting) => dispatcher.TryEnqueue(() => OnMove(hwnd, starting)));
    }

    private void OnMove(nint hwnd, bool starting)
    {
        if (_disposed) return;
        if (starting)
        {
            if (_transition.IsRunning) return;
            Reset();
            if (!OverlayWindow.IsLeftButtonDown() || !WindowMoveMonitor.TryGetScreen(hwnd, out _screen) ||
                !OverlayWindow.TryGetWindowBounds(hwnd, out _start) ||
                !WindowMoveMonitor.TryGetWorkArea(hwnd, out _work)) return;
            _desktops = _edgeTransferEnabled() ? VirtualDesktopStrip.Read() : [];
            _window = hwnd;
            SuspendWindowArrangement();
            _timer.Start();
            return;
        }

        if (_window != hwnd) return;
        if (OverlayWindow.IsLeftButtonDown())
        {
            Reset();
            return;
        }
        var destination = _target;
        var direction = _direction;
        var hasPointer = OverlayWindow.TryGetCursorScreenPosition(out var x, out var y);
        var layout = hasPointer ? _getLayout(x, y) : null;
        var commit = _armedAt != 0 && Environment.TickCount64 - _armedAt >= 180 &&
            hasPointer && Edge(x, y, 9) == direction;
        Reset(keepPanels: commit && destination is not null);
        if (commit && destination is { } id)
        {
            StartTransition(hwnd, id, direction);
        }
        else if (layout is { } zone)
        {
            WindowMoveMonitor.Place(hwnd, LayoutBounds(zone));
        }
    }

    private int Edge(int x, int y, int distance) =>
        y < _screen.Y || y >= _screen.Y + _screen.Height ? 0 :
        Math.Abs(x - _screen.X) <= distance ? -1 :
        Math.Abs(x - (_screen.X + _screen.Width - 1)) <= distance ? 1 : 0;

    private void Update()
    {
        if (!OverlayWindow.IsLeftButtonDown())
        {
            if (_releasedAt == 0) _releasedAt = Environment.TickCount64;
            else if (Environment.TickCount64 - _releasedAt >= 120) Reset();
            return;
        }
        _releasedAt = 0;
        var direction = 0;
        int? layout = null;
        var nearTransferEdge = false;
        if (OverlayWindow.TryGetWindowBounds(_window, out var bounds) &&
            bounds.Width == _start.Width && bounds.Height == _start.Height &&
            OverlayWindow.TryGetCursorScreenPosition(out var x, out var y))
        {
            if (Math.Abs(bounds.X - _start.X) + Math.Abs(bounds.Y - _start.Y) >= 8)
            {
                _showLayouts(true);
                _showTopZones(y >= _screen.Y && y - _screen.Y <= Math.Max(100, _screen.Height / 8));
                layout = _getLayout(x, y);
                direction = layout is null && _desktops.Count > 1 ? Edge(x, y, 42) : 0;
                nearTransferEdge = direction != 0 && Edge(x, y, 9) == direction;
            }
        }
        _highlightLayout(layout);
        var target = direction == 0 ? null : VirtualDesktopStrip.AdjacentDesktop(_desktops, direction);
        var transferGuide = target is not null && nearTransferEdge;
        if (target != _target || direction != _direction || transferGuide != _guideTransfer || layout != _guideLayout)
        {
            var wasTransferGuide = _guideTransfer;
            _target = target;
            _direction = direction;
            _guideTransfer = transferGuide;
            _guideLayout = layout;
            _armedAt = 0;
            _edgeMotion.Stop();
            _previewMotion.Stop();
            if (layout is { } zone) ShowLayoutGuide(zone);
            else if (transferGuide) ShowEdgeGuide(direction);
            else if (wasTransferGuide && !_reduceMotion())
            {
                _edgeMotionHiding = true;
                _edgeMotionFrom = _edgeMotionAmount;
                _edgeMotionStart = Stopwatch.GetTimestamp();
                _edgeMotion.Start();
            }
            else if (_guideHandle != 0) OverlayWindow.HideWithoutActivation(_guideHandle);
        }
        if (transferGuide)
            _armedAt = _armedAt == 0 ? Environment.TickCount64 : _armedAt;
        else
            _armedAt = 0;
    }

    private void EnsureGuide()
    {
        if (_guide is null)
        {
            _surface = new Border { IsHitTestVisible = false };
            _guide = new Window { Content = _surface };
            _guide.AppWindow.IsShownInSwitchers = false;
            _guideHandle = WinRT.Interop.WindowNative.GetWindowHandle(_guide);
            OverlayWindow.MakeTopMostToolWindow(_guideHandle);
            OverlayWindow.SetNonActivating(_guideHandle, true);
        }
    }

    private PixelRect LayoutBounds(int zone)
    {
        if (zone == 0) return _work;
        var half = _work.Width / 2;
        return zone < 0 ? _work with { Width = half } :
            new PixelRect(_work.X + half, _work.Y, _work.Width - half, _work.Height);
    }

    private void ShowLayoutGuide(int zone)
    {
        EnsureGuide();
        _surface!.Opacity = _reduceMotion() ? 1 : 0;
        _surface.Background = (Brush)Application.Current.Resources["GlazeGlassBrush"];
        _surface.CornerRadius = new CornerRadius(10);
        _surface.BorderBrush = (Brush)Application.Current.Resources["GlazeAccentBrush"];
        _surface.BorderThickness = new Thickness(1);
        ShowOverlay(LayoutBounds(zone));
        if (!_reduceMotion())
        {
            _previewMotionStart = Stopwatch.GetTimestamp();
            _previewMotion.Start();
        }
    }

    private void RenderPreviewMotion()
    {
        var time = _reduceMotion() ? 1 : UiFrameLoop.Progress(_previewMotionStart, 165);
        _surface!.Opacity = 1 - Math.Pow(1 - time, 3);
        if (time >= 1) _previewMotion.Stop();
    }

    private void ShowEdgeGuide(int direction)
    {
        EnsureGuide();
        _surface!.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
        _surface.CornerRadius = new CornerRadius(8);
        _surface.BorderThickness = new Thickness(0);
        _edgeMotionFrom = _edgeMotionHiding && _edgeMotionDirection == direction ? _edgeMotionAmount : 0;
        _edgeMotionHiding = false;
        _edgeMotionDirection = direction;
        _edgeMotionStart = Stopwatch.GetTimestamp();
        RenderEdgeMotion();
        if (!_reduceMotion()) _edgeMotion.Start();
    }

    private void RenderEdgeMotion()
    {
        var time = _reduceMotion() ? 1 : UiFrameLoop.Progress(_edgeMotionStart, _edgeMotionHiding ? 150 : 220);
        var eased = 1 - Math.Pow(1 - time, 3);
        var progress = _edgeMotionHiding ? _edgeMotionFrom * (1 - eased) :
            _edgeMotionFrom + (1 - _edgeMotionFrom) * eased;
        _edgeMotionAmount = progress;
        var width = (int)Math.Round(2 + 5 * progress);
        var height = Math.Max(1, (int)Math.Round(_screen.Height * (0.18 + 0.32 * progress)));
        _surface!.Opacity = progress;
        ShowOverlay(new PixelRect(_edgeMotionDirection < 0 ? _screen.X : _screen.X + _screen.Width - width,
            _screen.Y + (_screen.Height - height) / 2, width, height));
        if (time < 1) return;
        _edgeMotion.Stop();
        if (_edgeMotionHiding) OverlayWindow.HideWithoutActivation(_guideHandle);
    }

    private void ShowOverlay(PixelRect bounds)
    {
        _guide!.AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        OverlayWindow.ShowWithoutActivation(_guideHandle);
        _keepPanelsAbove(_guideHandle);
    }

    private void StartTransition(nint hwnd, Guid desktop, int direction)
    {
        if (_reduceMotion())
        {
            CompleteTransfer(hwnd, desktop);
            _showLayouts(false);
            return;
        }
        EnsureGuide();
        _surface!.Opacity = 1;
        _surface.Background = (Brush)Application.Current.Resources["GlazePanelCardBrush"];
        _surface.CornerRadius = new CornerRadius(0);
        _surface.BorderThickness = new Thickness(0);
        _direction = direction;
        _pendingMove = (hwnd, desktop);
        _transitionStart = Stopwatch.GetTimestamp();
        _transition.Start();
    }

    private void RenderTransition()
    {
        var time = UiFrameLoop.Progress(_transitionStart, 420);
        var entering = time < 0.5;
        var progress = !entering && _pendingMove is not null ? 1 :
            UiFrameLoop.Ease(entering ? time * 2 : (1 - time) * 2);
        var width = Math.Max(1, (int)Math.Round(_screen.Width * progress));
        var left = (_direction < 0) == entering;
        ShowOverlay(new PixelRect(left ? _screen.X : _screen.X + _screen.Width - width,
            _screen.Y, width, _screen.Height));
        if (!entering && _pendingMove is { } pending)
        {
            _pendingMove = null;
            CompleteTransfer(pending.Window, pending.Desktop);
        }
        if (time < 1) return;
        _transition.Stop();
        Reset();
    }

    private static void CompleteTransfer(nint hwnd, Guid desktop)
    {
        if (VirtualDesktopStrip.TryMoveWindow(hwnd, desktop)) _ = VirtualDesktopStrip.TrySwitch(desktop);
    }

    private void Reset(bool keepPanels = false)
    {
        _timer.Stop();
        _window = 0;
        _target = null;
        _direction = 0;
        _guideTransfer = false;
        _guideLayout = null;
        _armedAt = 0;
        _releasedAt = 0;
        _edgeMotion.Stop();
        _edgeMotionHiding = false;
        _previewMotion.Stop();
        _showTopZones(false);
        if (_restoreArrangement)
        {
            RestoreWindowArrangement(_arrangementMarker);
            _restoreArrangement = false;
        }
        if (!keepPanels) _showLayouts(false);
        if (_guideHandle != 0) OverlayWindow.HideWithoutActivation(_guideHandle);
    }

    private void SuspendWindowArrangement()
    {
        if (!WindowMoveMonitor.TryGetWindowArrangement(out var enabled) || !enabled) return;
        try
        {
            using (File.Create(_arrangementMarker)) { }
            _restoreArrangement = WindowMoveMonitor.SetWindowArrangement(false);
            if (!_restoreArrangement) File.Delete(_arrangementMarker);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(exception);
        }
    }

    internal static void RestoreWindowArrangement(string marker)
    {
        try
        {
            if (File.Exists(marker) && WindowMoveMonitor.SetWindowArrangement(true)) File.Delete(marker);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(exception);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _monitor.Dispose();
        _transition.Stop();
        _pendingMove = null;
        Reset();
        _guide?.Close();
    }
}
