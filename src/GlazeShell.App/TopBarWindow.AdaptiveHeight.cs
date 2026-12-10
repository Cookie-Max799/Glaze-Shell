using System.Diagnostics;
using GlazeShell.Core.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private sealed class InlineHeight(double value)
    {
        internal double From = value;
        internal double Target = value;
        internal long Started;
        internal bool Running;
    }

    private readonly Dictionary<FrameworkElement, InlineHeight> _inlineHeight = [];
    private UiFrameLoop? _inlineHeightLoop;

    private double ApplyAnimatedInlineHeight(FrameworkElement element, double target, double cap)
    {
        target = PopupHeightMotion.Fit(target, cap);
        if (!_inlineHeight.TryGetValue(element, out var motion))
            _inlineHeight.Add(element, motion = new InlineHeight(target));

        var now = Stopwatch.GetTimestamp();
        if (Math.Abs(motion.Target - target) >= 0.25)
        {
            motion.From = ReadInlineHeight(motion, now);
            motion.Target = target;
            motion.Started = now;
            motion.Running = !_themes.ReduceMotion;
        }

        if (motion.Running && (_themes.ReduceMotion ||
            Stopwatch.GetElapsedTime(motion.Started, now).TotalMilliseconds >= PopupHeightMotion.DurationMilliseconds))
            motion.Running = false;

        if (motion.Running)
        {
            _inlineHeightLoop ??= new UiFrameLoop(DispatcherQueue, ContinueInlineHeightMotion);
            _inlineHeightLoop.Start();
        }
        var height = PopupHeightMotion.Fit(ReadInlineHeight(motion, now), cap);
        height = Math.Round(height * _scale) / _scale;
        if (!double.IsFinite(element.Height) || Math.Abs(element.Height - height) >= 0.05)
            element.Height = height;
        return height;
    }

    private static double ReadInlineHeight(InlineHeight state, long now) => state.Running
        ? PopupHeightMotion.Interpolate(state.From, state.Target, Stopwatch.GetElapsedTime(state.Started, now).TotalMilliseconds)
        : state.Target;

    private void ContinueInlineHeightMotion()
    {
        if (_closed || !_inlineHeight.Values.Any(motion => motion.Running))
        { _inlineHeightLoop?.Stop(); return; }
        QueueOverlayBoundsUpdate();
    }

    private void ForgetInlineHeight(FrameworkElement element)
    {
        if (_inlineHeight.Remove(element)) element.ClearValue(FrameworkElement.HeightProperty);
    }

    private static double MeasureInlineContent(Border panel, double width)
    {
        var inset = panel.Padding.Left + panel.Padding.Right + panel.BorderThickness.Left + panel.BorderThickness.Right;
        var verticalInset = panel.Padding.Top + panel.Padding.Bottom + panel.BorderThickness.Top + panel.BorderThickness.Bottom;
        var child = panel.Child is ScrollViewer { Content: FrameworkElement content } ? content : panel.Child as FrameworkElement;
        if (child is null) return verticalInset;
        child.Measure(new Size(Math.Max(1, width - inset), double.PositiveInfinity));
        return child.DesiredSize.Height + verticalInset;
    }
}
