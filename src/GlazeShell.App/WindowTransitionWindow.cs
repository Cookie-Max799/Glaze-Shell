using System.Diagnostics;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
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
    internal Action<nint>? KeepPanelsAbove { get; init; }
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _timer;
    private DesktopThumbnail? _thumbnail;
    private readonly List<(DesktopThumbnail Thumbnail, PixelRect Bounds)> _backdrops = [];
    private readonly List<PixelRegion> _frameRegions = new(3);
    private TaskCompletionSource? _completion;
    private PixelRect _origin;
    private PixelRect _target;
    private PixelRect _viewport;
    private WindowTransitionKind _kind;
    private long _start;
    private int _duration;
    private long _lastFrame;
    private PixelRect? _lastRegion;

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
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(32);
        _timer.Tick += OnTick;
        Closed += (_, _) => Finish(hide: false);
    }

    public Task PlayAsync(nint window, PixelRect? source, WindowTransitionKind kind)
    {
        Finish();
        if (!OverlayWindow.TryGetWindowBounds(window, out _target) &&
            !OverlayWindow.TryGetRestoreBounds(window, out _target))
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
            WindowTransitionKind.OpenQuick => 135,
            WindowTransitionKind.Close => 195,
            _ => UsesIcon ? 560 : 480,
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

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _completion = completion;
        _start = Stopwatch.GetTimestamp();
        _lastFrame = _start;
        _lastRegion = null;
        ApplyFrame(0);
        OverlayWindow.ShowWithoutActivation(_hwnd);
        OverlayWindow.RaiseTopMost(_hwnd);
        if (kind == WindowTransitionKind.OpenFromOverview)
        {
            KeepPanelsAbove?.Invoke(_hwnd);
        }
        CompositionTarget.Rendering += OnRendering;
        _timer.Start();
        return completion.Task;
    }

    private void OnRendering(object? sender, object args) => RenderFrame();

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds >= 24)
        {
            RenderFrame();
        }
    }

    private void RenderFrame()
    {
        _lastFrame = Stopwatch.GetTimestamp();
        var time = Math.Clamp(Stopwatch.GetElapsedTime(_start).TotalMilliseconds / _duration, 0, 1);
        ApplyFrame(time);
        if (time >= 1)
        {
            StopRendering();
            var completed = _completion;
            completed?.TrySetResult();
            // Keep the landing frame until the caller can hand focus to the native window.
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(_completion, completed))
                {
                    Finish();
                }
            }))
            {
                Finish();
            }
        }
    }

    private PixelRect ToLocal(PixelRect rect) =>
        new(rect.X - _viewport.X, rect.Y - _viewport.Y, rect.Width, rect.Height);

    private void ApplyFrame(double time)
    {
        var rect = ToLocal(BoundsAt(time));
        var progress = IsOpening ? time : 1 - time;
        var opacity = _kind == WindowTransitionKind.Close ? 1 - time
            : _kind == WindowTransitionKind.OpenQuick ? Mix(0.25, 1, Smooth(progress))
            : UsesIcon ? Mix(0.32, 1, Smooth(Math.Min(1, progress * 3)))
            : 1;
        var radius = Math.Min(12, Math.Min(rect.Width, rect.Height) / 2);
        if (_backdrops.Count > 0)
        {
            _frameRegions.Clear();
            var pulse = Math.Sin(time * Math.PI);
            var visibility = _kind == WindowTransitionKind.OpenFromOverview ? Smooth(Math.Min(1, time * 3)) : 1;
            for (var index = 0; index < _backdrops.Count; index++)
            {
                var (thumbnail, original) = _backdrops[index];
                var inset = (int)Math.Round((index + 1) * 5 * pulse);
                var area = new PixelRect(original.X + inset, original.Y + inset,
                    Math.Max(1, original.Width - inset * 2), Math.Max(1, original.Height - inset * 2));
                _ = thumbnail.UpdateBounds(area.X, area.Y, area.Width, area.Height,
                    (byte)Math.Round(visibility * 255), fit: false);
                if (visibility > 0) _frameRegions.Add(new PixelRegion(area, 10));
            }
            _frameRegions.Add(new PixelRegion(rect, radius));
            _ = OverlayWindow.ApplyRoundedRegions(_hwnd, _frameRegions);
        }
        else if (rect != _lastRegion)
        {
            _ = OverlayWindow.ApplyRoundedRegions(_hwnd, [rect], radius);
            _lastRegion = rect;
        }
        _ = _thumbnail?.UpdateBounds(rect.X, rect.Y, rect.Width, rect.Height,
            (byte)Math.Round(opacity * 255), fit: false);
    }

    private PixelRect BoundsAt(double time)
    {
        var progress = IsOpening ? time : 1 - time;
        var travel = Smooth(progress);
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
            width = _target.Width * Mix(1, 0.95, time);
            height = _target.Height * Mix(1, 0.95, time);
        }

        var x = Mix(_origin.X + _origin.Width / 2.0, _target.X + _target.Width / 2.0, travel);
        var y = Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height / 2.0, travel);
        var top = UsesIcon
            ? Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height, travel) - height
            : y - height / 2;
        return new PixelRect((int)Math.Round(x - width / 2), (int)Math.Round(top),
            Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
    }

    private static double Smooth(double progress) => progress * progress * (3 - 2 * progress);

    private static double Mix(double from, double to, double progress) => from + (to - from) * progress;

    private void StopRendering()
    {
        _timer.Stop();
        CompositionTarget.Rendering -= OnRendering;
    }

    private void Finish(bool hide = true)
    {
        StopRendering();
        _thumbnail?.Dispose();
        _thumbnail = null;
        foreach (var (thumbnail, _) in _backdrops) thumbnail.Dispose();
        _backdrops.Clear();
        if (hide && _completion is not null)
        {
            AppWindow.Hide();
        }

        _completion?.TrySetResult();
        _completion = null;
    }
}
