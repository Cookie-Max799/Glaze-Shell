using System.Diagnostics;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GlazeShell.App;

internal enum WindowTransitionKind
{
    OpenFromOverview,
    MinimizeToOverview,
    MinimizeToDock,
}

internal sealed class WindowTransitionWindow : Window
{
    private readonly nint _hwnd;
    private readonly UiFrameLoop _frames;
    private readonly Canvas _surface;
    private readonly Border _fallback;
    private DesktopThumbnail? _thumbnail;
    private readonly List<(DesktopThumbnail Thumbnail, PixelRect Bounds)> _backdrops = [];
    private readonly List<PixelRegion> _frameRegions = new(3);
    private TaskCompletionSource? _completion;
    private nint _sourceWindow;
    private PixelRect _origin;
    private PixelRect _target;
    private PixelRect _viewport;
    private WindowTransitionKind _kind;
    private long _start;
    private long _landingAt;
    private Func<bool>? _canLand;
    private Func<Task>? _land;
    private Task? _landingTask;
    private PixelRect? _lastRegion;
    private bool _backdropsInRegion;
    private long _dockMinimizeAt;
    private bool _dockSawMinimized;
    private PixelRect _dockSource;

    private bool IsOpening => _kind == WindowTransitionKind.OpenFromOverview;

    public WindowTransitionWindow()
    {
        _fallback = new Border { Visibility = Visibility.Collapsed };
        _surface = new Canvas { IsHitTestVisible = false };
        _surface.Children.Add(_fallback);
        Content = _surface;
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: true);
        OverlayWindow.SetNonActivating(_hwnd, true);
        _frames = new UiFrameLoop(DispatcherQueue, RenderFrame);
        Closed += (_, _) => Finish(hide: false);
    }

    public Task PlayAsync(nint window, PixelRect? source, WindowTransitionKind kind,
        Func<bool>? canLand = null, Func<Task>? land = null, string? title = null, ImageSource? snapshot = null, Func<bool>? dockMinimize = null, PixelRect? dockSource = null)
    {
        Finish();
        var live = DesktopThumbnail.CanUseLiveSource(window);
        var isDock = kind == WindowTransitionKind.MinimizeToDock;
        if (isDock && (snapshot is null || dockMinimize is null || dockSource is null)) return Task.CompletedTask;
        var canUseFallback = kind == WindowTransitionKind.OpenFromOverview && land is not null;
        if ((!live && !canUseFallback) ||
            (!OverlayWindow.TryGetWindowBounds(window, out _target) &&
             (!canUseFallback || !OverlayWindow.TryGetRestoreBounds(window, out _target))))
        {
            return Task.CompletedTask;
        }

        if (isDock) _target = _dockSource = dockSource!.Value;
        _origin = source ?? new PixelRect(_target.X + _target.Width / 2, _target.Y + _target.Height / 2, 1, 1);
        _kind = kind;
        var initial = BoundsAt(0);
        var end = BoundsAt(1);
        var left = Math.Min(initial.X, end.X);
        var top = Math.Min(initial.Y, end.Y);
        var right = Math.Max(initial.X + initial.Width, end.X + end.Width);
        var bottom = Math.Max(initial.Y + initial.Height, end.Y + end.Height);
        var backdrops = IsOpening && land is null ? SwitchableApplicationProvider.GetTransitionBackdrops(window, _target) : [];
        foreach (var (_, bounds) in backdrops)
        {
            left = Math.Min(left, bounds.X);
            top = Math.Min(top, bounds.Y);
            right = Math.Max(right, bounds.X + bounds.Width);
            bottom = Math.Max(bottom, bounds.Y + bounds.Height);
        }
        _viewport = new PixelRect(left, top, right - left, bottom - top);
        AppWindow.MoveAndResize(new RectInt32(_viewport.X, _viewport.Y, _viewport.Width, _viewport.Height));

        for (var index = backdrops.Count - 1; index >= 0; index--)
        {
            var (handle, bounds) = backdrops[index];
            if (!DesktopThumbnail.CanUseLiveSource(handle)) continue;
            var area = ToLocal(bounds);
            if (DesktopThumbnail.TryCreate(_hwnd, handle, area.X, area.Y, area.Width, area.Height, 0, fit: false) is { } layer)
            {
                _backdrops.Add((layer, area));
            }
        }
        var local = ToLocal(initial);
        _thumbnail = live && !isDock ? DesktopThumbnail.TryCreate(_hwnd, window, local.X, local.Y, local.Width, local.Height,
            fit: false) : null;
        if (_thumbnail is null)
        {
            if (!canUseFallback && !isDock)
            {
                Finish();
                return Task.CompletedTask;
            }
            ShowFallback(title, snapshot);
        }

        _sourceWindow = window;
        _canLand = canLand;
        _land = land;
        _lastRegion = null;
        _backdropsInRegion = false;
        if (!ApplyFrame(0))
        {
            Finish();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _completion = completion;
        _start = Stopwatch.GetTimestamp();
        if (isDock)
        {
            try
            {
                if (!dockMinimize!())
                {
                    Finish();
                    return completion.Task;
                }
                _dockMinimizeAt = Stopwatch.GetTimestamp();
                _frames.Start();
                RenderDockMinimize();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                completion.TrySetException(exception);
                Finish();
            }
        }
        else
        {
            OverlayWindow.ShowWithoutActivation(_hwnd);
            OverlayWindow.RaiseTopMost(_hwnd);
            _frames.Start();
        }
        return completion.Task;
    }

    private void RenderFrame()
    {
        if (_kind == WindowTransitionKind.MinimizeToDock)
        {
            RenderDockMinimize();
            return;
        }
        if (_landingTask is { } landing)
        {
            if (landing.IsCompleted)
            {
                if (landing.IsFaulted) _completion?.TrySetException(landing.Exception!.InnerExceptions);
                Finish();
            }
            return;
        }
        if (_landingAt != 0)
        {
            if (OverlayWindow.IsActiveWindow(_sourceWindow) || UiFrameLoop.Progress(_landingAt, 84) >= 1) Finish();
            return;
        }
        if (_canLand?.Invoke() == false ||
            (IsOpening && _land is null && !OverlayWindow.IsActiveWindow(_sourceWindow)))
        {
            Finish();
            return;
        }
        var time = UiFrameLoop.Progress(_start, IsOpening ? 310 : 420);
        if (!ApplyFrame(time))
        {
            Finish();
            return;
        }
        if (time >= 1)
        {
            if (_land is { } land)
            {
                _land = null;
                try
                {
                    _landingTask = land();
                    OverlayWindow.RaiseTopMost(_hwnd);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    _completion?.TrySetException(exception);
                    Finish();
                }
            }
            else if (IsOpening) _landingAt = Stopwatch.GetTimestamp();
            else Finish();
            // Opening completes in Finish after the native overlay is hidden.
        }
    }

    private void RenderDockMinimize()
    {
        if (_canLand?.Invoke() == false)
        {
            Finish();
            return;
        }

        var time = UiFrameLoop.Progress(_dockMinimizeAt, DockMinimizeMotion.DurationMilliseconds);
        if (!_dockSawMinimized)
        {
            if (time > DockMinimizeMotion.LatestStartProgress)
            {
                Finish();
                return;
            }
            if (!DesktopThumbnail.IsMinimizedSource(_sourceWindow)) return;
        }
        else if (!DesktopThumbnail.IsMinimizedSource(_sourceWindow))
        {
            Finish();
            return;
        }

        if (time >= 1 || !ApplyFrame(time))
        {
            Finish();
            return;
        }
        if (!_dockSawMinimized)
        {
            _dockSawMinimized = true;
            OverlayWindow.ShowWithoutActivation(_hwnd);
            OverlayWindow.RaiseTopMost(_hwnd);
        }
    }

    private void ShowFallback(string? title, ImageSource? snapshot)
    {
        _fallback.Background = snapshot is null ? new SolidColorBrush(new global::Windows.UI.ViewManagement.UISettings()
            .GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Background)) : null;
        _fallback.Child = snapshot is not null
            ? new Image { Source = snapshot, Stretch = _kind == WindowTransitionKind.MinimizeToDock ? Stretch.Fill : Stretch.UniformToFill }
            : new TextBlock
            {
                Text = title ?? string.Empty,
                Foreground = new SolidColorBrush(new global::Windows.UI.ViewManagement.UISettings()
                    .GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Foreground)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12, 0, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        _fallback.Visibility = Visibility.Visible;
    }

    private PixelRect ToLocal(PixelRect rect) =>
        new(rect.X - _viewport.X, rect.Y - _viewport.Y, rect.Width, rect.Height);

    private bool ApplyFrame(double time)
    {
        var rect = ToLocal(BoundsAt(time));
        var radius = Math.Min(12, Math.Min(rect.Width, rect.Height) / 2);
        var backdropOpacity = (byte)Math.Round(UiFrameLoop.Ease(Math.Clamp((time - 0.06) / 0.56, 0, 1)) * 255);
        var includeBackdrops = _backdrops.Count > 0 && backdropOpacity > 0;
        foreach (var (thumbnail, area) in _backdrops)
        {
            if (!thumbnail.UpdateBounds(area.X, area.Y, area.Width, area.Height, backdropOpacity, fit: false)) return false;
        }
        if (_thumbnail is { } live)
        {
            if (!live.UpdateBounds(rect.X, rect.Y, rect.Width, rect.Height, byte.MaxValue, fit: false)) return false;
        }
        else
        {
            var scale = OverlayWindow.GetScaleFactor(_hwnd);
            Canvas.SetLeft(_fallback, rect.X / scale);
            Canvas.SetTop(_fallback, rect.Y / scale);
            _fallback.Width = rect.Width / scale;
            _fallback.Height = rect.Height / scale;
            _fallback.Opacity = _kind == WindowTransitionKind.MinimizeToDock ? DockMinimizeMotion.OpacityAt(time) : 1;
        }

        if (rect != _lastRegion || includeBackdrops != _backdropsInRegion)
        {
            _frameRegions.Clear();
            if (includeBackdrops)
            {
                foreach (var (_, area) in _backdrops) _frameRegions.Add(new PixelRegion(area, 10));
            }
            _frameRegions.Add(new PixelRegion(rect, radius));
            if (!OverlayWindow.ApplyRoundedRegions(_hwnd, _frameRegions)) return false;
            _lastRegion = rect;
            _backdropsInRegion = includeBackdrops;
        }
        return true;
    }

    private PixelRect BoundsAt(double time)
    {
        if (_kind == WindowTransitionKind.MinimizeToDock)
        {
            var frame = DockMinimizeMotion.BoundsAt(_dockSource.X, _dockSource.Y, _dockSource.Width,
                _dockSource.Height, _origin.X + _origin.Width / 2.0, _origin.Y + _origin.Height / 2.0, time);
            return new PixelRect(frame.X, frame.Y, frame.Width, frame.Height);
        }
        var progress = IsOpening ? time : 1 - time;
        var travel = UiFrameLoop.Ease(progress);
        var width = Mix(_origin.Width, _target.Width, travel);
        var height = Mix(_origin.Height, _target.Height, travel);

        var x = Mix(_origin.X + _origin.Width / 2.0, _target.X + _target.Width / 2.0, travel);
        var y = Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height / 2.0, travel);
        var top = y - height / 2;
        return new PixelRect((int)Math.Round(x - width / 2), (int)Math.Round(top),
            Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
    }

    private static double Mix(double from, double to, double progress) => from + (to - from) * progress;

    private void Finish(bool hide = true)
    {
        _frames.Stop();
        _landingAt = 0;
        _landingTask = null;
        _dockMinimizeAt = 0;
        _dockSawMinimized = false;
        _sourceWindow = 0;
        _canLand = null;
        _land = null;
        if (hide && _completion is not null)
        {
            OverlayWindow.HideWithoutActivation(_hwnd);
        }

        _thumbnail?.Dispose();
        _thumbnail = null;
        _fallback.Visibility = Visibility.Collapsed;
        _fallback.Child = null;
        foreach (var (thumbnail, _) in _backdrops) thumbnail.Dispose();
        _backdrops.Clear();
        _completion?.TrySetResult();
        _completion = null;
    }
}
