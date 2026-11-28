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
    Open,
    Minimize,
    Close,
}

internal sealed class WindowTransitionWindow : Window
{
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _timer;
    private DesktopThumbnail? _thumbnail;
    private TaskCompletionSource? _completion;
    private PixelRect _origin;
    private PixelRect _target;
    private WindowTransitionKind _kind;
    private long _start;
    private int _duration;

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
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += OnTick;
        Closed += (_, _) => Finish(hide: false);
    }

    public Task PlayAsync(nint window, PixelRect? source, WindowTransitionKind kind)
    {
        Finish();
        if (!OverlayWindow.TryGetWindowBounds(window, out _target))
        {
            return Task.CompletedTask;
        }

        _origin = source ?? new PixelRect(_target.X + _target.Width / 2, _target.Y + _target.Height / 2, 1, 1);
        _kind = kind;
        _duration = kind == WindowTransitionKind.Close ? 195 : 400;
        var initial = kind == WindowTransitionKind.Open ? BoundsAt(0) : _target;
        Place(initial);
        _thumbnail = DesktopThumbnail.TryCreate(_hwnd, window, 0, 0, initial.Width, initial.Height,
            kind == WindowTransitionKind.Open ? (byte)0 : byte.MaxValue);
        if (_thumbnail is null)
        {
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _completion = completion;
        _start = Environment.TickCount64;
        OverlayWindow.ShowWithoutActivation(_hwnd);
        _timer.Start();
        return completion.Task;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        var time = Math.Clamp((Environment.TickCount64 - _start) / (double)_duration, 0, 1);
        if (time >= 1)
        {
            Finish();
            return;
        }

        var rect = BoundsAt(time);
        var opacity = _kind == WindowTransitionKind.Open ? Math.Min(1, time * 2.2) : 1 - time;
        Place(rect);
        _ = _thumbnail?.UpdateBounds(0, 0, rect.Width, rect.Height, (byte)Math.Round(opacity * 255), fit: _kind != WindowTransitionKind.Minimize);
    }

    private void Place(PixelRect rect)
    {
        AppWindow.MoveAndResize(new RectInt32(rect.X, rect.Y, rect.Width, rect.Height));
        var radius = Math.Min(12, Math.Min(rect.Width, rect.Height) / 2);
        _ = OverlayWindow.ApplyRoundedRegions(_hwnd, [new PixelRect(0, 0, rect.Width, rect.Height)], radius);
    }

    private PixelRect BoundsAt(double time)
    {
        // Separate horizontal contraction gives the return motion a tapered profile.
        var spring = 1 + 2.56 * Math.Pow(time - 1, 3) + 1.56 * Math.Pow(time - 1, 2);
        var widthScale = _kind switch
        {
            WindowTransitionKind.Open => Mix(0.1, 1, spring),
            WindowTransitionKind.Minimize => Mix(1, 0.1, Math.Pow(time, 0.82)),
            _ => Mix(1, 0.95, time),
        };
        var heightScale = _kind == WindowTransitionKind.Minimize ? Mix(1, 0.1, time * time) : widthScale;
        var travel = _kind switch
        {
            WindowTransitionKind.Open => Math.Min(1, spring),
            WindowTransitionKind.Minimize => 1 - time * time,
            _ => 1,
        };
        var x = Mix(_origin.X + _origin.Width / 2.0, _target.X + _target.Width / 2.0, travel);
        var y = Mix(_origin.Y + _origin.Height / 2.0, _target.Y + _target.Height / 2.0, travel);
        var width = Math.Max(1, (int)Math.Round(_target.Width * widthScale));
        var height = Math.Max(1, (int)Math.Round(_target.Height * heightScale));
        return new PixelRect((int)Math.Round(x - width / 2.0), (int)Math.Round(y - height / 2.0), width, height);
    }

    private static double Mix(double from, double to, double progress) => from + (to - from) * progress;

    private void Finish(bool hide = true)
    {
        _timer.Stop();
        _thumbnail?.Dispose();
        _thumbnail = null;
        if (hide && _completion is not null)
        {
            AppWindow.Hide();
        }

        _completion?.TrySetResult();
        _completion = null;
    }
}
