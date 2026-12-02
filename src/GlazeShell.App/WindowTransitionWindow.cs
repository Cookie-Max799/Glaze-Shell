using System.Diagnostics;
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
    OpenFromIcon,
    OpenFromOverview,
    OpenQuick,
    MinimizeToIcon,
    MinimizeToOverview,
    Close,
}

internal sealed class WindowTransitionWindow : Window
{
    private readonly nint _hwnd;
    private readonly UiFrameLoop _frames;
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
    private int _duration;
    private long _landingAt;
    private PixelRect? _lastRegion;
    private bool _backdropsInRegion;

    private bool IsOpening => _kind is WindowTransitionKind.OpenFromIcon or WindowTransitionKind.OpenFromOverview or WindowTransitionKind.OpenQuick;
    private bool UsesIcon => _kind is WindowTransitionKind.OpenFromIcon or WindowTransitionKind.MinimizeToIcon;

    public WindowTransitionWindow()
    {
        Content = new Border { IsHitTestVisible = false, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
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

    public Task PlayAsync(nint window, PixelRect? source, WindowTransitionKind kind)
    {
        Finish();
        if (!DesktopThumbnail.CanUseLiveSource(window) || !OverlayWindow.TryGetWindowBounds(window, out _target))
        {
            return Task.CompletedTask;
        }

        _origin = source ?? new PixelRect(_target.X + _target.Width / 2, _target.Y + _target.Height / 2, 1, 1);
        _kind = kind;
        if (kind == WindowTransitionKind.OpenQuick)
        {
            var inset = Math.Clamp(Math.Min(_target.Width, _target.Height) / 24, 3, 32);
            _origin = new PixelRect(_target.X + inset, _target.Y + inset,
                Math.Max(1, _target.Width - inset * 2), Math.Max(1, _target.Height - inset * 2));
        }
        _duration = kind switch
        {
            WindowTransitionKind.OpenQuick => 155,
            WindowTransitionKind.Close => 210,
            _ => UsesIcon ? 445 : 420,
        };
        var initial = BoundsAt(0);
        var end = BoundsAt(1);
        var left = Math.Min(initial.X, end.X);
        var top = Math.Min(initial.Y, end.Y);
        var right = Math.Max(initial.X + initial.Width, end.X + end.Width);
        var bottom = Math.Max(initial.Y + initial.Height, end.Y + end.Height);
        var backdrops = IsOpening && kind != WindowTransitionKind.OpenQuick ? SwitchableApplicationProvider.GetTransitionBackdrops(window, _target) : [];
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
        _thumbnail = DesktopThumbnail.TryCreate(_hwnd, window, local.X, local.Y, local.Width, local.Height,
            IsOpening && UsesIcon ? (byte)80 : byte.MaxValue, fit: false);
        if (_thumbnail is null)
        {
            Finish();
            return Task.CompletedTask;
        }

        _sourceWindow = window;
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
        OverlayWindow.ShowWithoutActivation(_hwnd);
        OverlayWindow.RaiseTopMost(_hwnd);
        _frames.Start();
        return completion.Task;
    }

    private void RenderFrame()
    {
        if (_landingAt != 0)
        {
            if (OverlayWindow.IsActiveWindow(_sourceWindow) || UiFrameLoop.Progress(_landingAt, 84) >= 1) Finish();
            return;
        }
        var time = UiFrameLoop.Progress(_start, _duration);
        if ((time >= 1 && !DesktopThumbnail.CanUseLiveSource(_sourceWindow)) || !ApplyFrame(time))
        {
            Finish();
            return;
        }
        if (time >= 1)
        {
            if (IsOpening) _landingAt = Stopwatch.GetTimestamp();
            else Finish();
            _completion?.TrySetResult();
        }
    }

    private PixelRect ToLocal(PixelRect rect) =>
        new(rect.X - _viewport.X, rect.Y - _viewport.Y, rect.Width, rect.Height);

    private bool ApplyFrame(double time)
    {
        var rect = ToLocal(BoundsAt(time));
        var progress = IsOpening ? time : 1 - time;
        var opacity = _kind == WindowTransitionKind.Close ? 1 - UiFrameLoop.Ease(time)
            : UsesIcon ? Mix(0.25, 1, UiFrameLoop.Ease(Math.Min(1, progress * 2.4)))
            : 1;
        var radius = Math.Min(12, Math.Min(rect.Width, rect.Height) / 2);
        var backdropOpacity = (byte)Math.Round(UiFrameLoop.Ease(Math.Clamp((time - 0.06) / 0.56, 0, 1)) * 255);
        var includeBackdrops = _backdrops.Count > 0 && backdropOpacity > 0;
        foreach (var (thumbnail, area) in _backdrops)
        {
            if (!thumbnail.UpdateBounds(area.X, area.Y, area.Width, area.Height, backdropOpacity, fit: false)) return false;
        }
        if (_thumbnail?.UpdateBounds(rect.X, rect.Y, rect.Width, rect.Height,
            (byte)Math.Round(opacity * 255), fit: false) != true) return false;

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
        var progress = IsOpening ? time : 1 - time;
        var travel = UiFrameLoop.Ease(progress);
        var width = Mix(_origin.Width, _target.Width, travel);
        var height = Mix(_origin.Height, _target.Height, travel);

        if (UsesIcon)
        {
            width = Mix(Math.Clamp((double)_origin.Width, 12, 96), _target.Width, travel);
            height = Mix(3, _target.Height, travel);
        }
        else if (_kind == WindowTransitionKind.Close)
        {
            travel = 1;
            width = _target.Width * Mix(1, 0.95, UiFrameLoop.Ease(time));
            height = _target.Height * Mix(1, 0.95, UiFrameLoop.Ease(time));
        }

        var x = Mix(_origin.X + _origin.Width / 2.0, _target.X + _target.Width / 2.0, travel);
        var y = Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height / 2.0, travel);
        var top = UsesIcon
            ? Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height, travel) - height
            : y - height / 2;
        return new PixelRect((int)Math.Round(x - width / 2), (int)Math.Round(top),
            Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
    }

    private static double Mix(double from, double to, double progress) => from + (to - from) * progress;

    private void Finish(bool hide = true)
    {
        _frames.Stop();
        _landingAt = 0;
        _sourceWindow = 0;
        if (hide && _completion is not null)
        {
            OverlayWindow.HideWithoutActivation(_hwnd);
        }

        _thumbnail?.Dispose();
        _thumbnail = null;
        foreach (var (thumbnail, _) in _backdrops) thumbnail.Dispose();
        _backdrops.Clear();
        _completion?.TrySetResult();
        _completion = null;
    }
}
