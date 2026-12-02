using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace GlazeShell.App;

internal static class TopBarPopupMotion
{
    internal const double HideMilliseconds = 255;
    private static readonly ConditionalWeakTable<UIElement, Storyboard> Running = new();

    internal static void Show(UIElement element, bool reduceMotion) => Animate(element, true, reduceMotion, null);

    internal static void Hide(UIElement element, bool reduceMotion, Action completed) =>
        Animate(element, false, reduceMotion, completed);

    private static void Animate(UIElement element, bool showing, bool reduceMotion, Action? completed)
    {
        var opacity = element.Opacity;
        var previousOffset = (element.RenderTransform as TranslateTransform)?.Y ?? 0;
        var reversing = Running.TryGetValue(element, out var previous);
        if (previous is not null)
        {
            previous.Stop();
            Running.Remove(element);
        }

        if (reduceMotion)
        {
            element.Opacity = 1;
            element.RenderTransform = null;
            completed?.Invoke();
            return;
        }

        var fromOpacity = showing && !reversing ? 0 : opacity;
        var fromOffset = showing && !reversing ? -8 : previousOffset;
        element.Opacity = fromOpacity;
        var translation = new TranslateTransform { Y = fromOffset };
        element.RenderTransform = translation;
        var time = TimeSpan.FromMilliseconds(showing ? 300 : HideMilliseconds);
        var storyboard = new Storyboard();
        var slide = new DoubleAnimation
        {
            From = fromOffset,
            To = showing ? 0 : -6,
            Duration = time,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(slide, translation);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.Y));
        storyboard.Children.Add(slide);

        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = showing ? 1 : 0,
            Duration = time,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
        storyboard.Children.Add(fade);

        Running.Add(element, storyboard);
        storyboard.Completed += (_, _) =>
        {
            if (!Running.TryGetValue(element, out var current) || current != storyboard)
            {
                return;
            }

            Running.Remove(element);
            element.Opacity = showing ? 1 : 0;
            translation.Y = showing ? 0 : -6;
            storyboard.Stop();
            completed?.Invoke();
        };
        storyboard.Begin();
    }
}
