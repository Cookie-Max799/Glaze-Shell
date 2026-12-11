using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace GlazeShell.App;

internal sealed class UiFrameLoop
{
    private readonly Action _update;
    private readonly DispatcherQueueTimer _fallback;
    private long _lastFrame;

    internal UiFrameLoop(DispatcherQueue dispatcher, Action update, int fallbackIntervalMs = 32)
    {
        _update = update;
        _fallback = dispatcher.CreateTimer();
        _fallback.Interval = TimeSpan.FromMilliseconds(fallbackIntervalMs);
        _fallback.Tick += (_, _) =>
        {
            if (IsRunning && Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds >= fallbackIntervalMs * .875) Update();
        };
    }

    internal bool IsRunning { get; private set; }

    internal void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        _lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        _fallback.Start();
    }

    internal void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _fallback.Stop();
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object args)
    {
        if (IsRunning && Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds >= 3) Update();
    }

    private void Update()
    {
        _lastFrame = Stopwatch.GetTimestamp();
        _update();
    }

    internal static double Progress(long start, double duration) =>
        Math.Clamp(Stopwatch.GetElapsedTime(start).TotalMilliseconds / duration, 0, 1);

    internal static double Ease(double progress) =>
        progress * progress * progress * (progress * (6 * progress - 15) + 10);
}
