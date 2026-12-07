using GlazeColor = GlazeShell.Core.Theming.GlazeColor;
using GlazeShell.Core.Theming;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;
using Windows.UI;

namespace GlazeShell.App.Theming;

internal static class SurfaceControlPalette
{
    private static readonly ConditionalWeakTable<FrameworkElement, Dictionary<string, SolidColorBrush>> Owned = new();
    private static readonly ConditionalWeakTable<FrameworkElement, HashSet<object>> Authored = new();
    private static readonly ConditionalWeakTable<FrameworkElement, DirectPaint> DirectColors = new();
    private sealed record DirectPaint(bool Background, bool Foreground);
    private static readonly ConditionalWeakTable<ComboBox, object> WatchedDropdowns = new();
    private static readonly string[] ButtonKinds = ["Button", "ToggleButton", "RepeatButton", "ComboBox"];
    private static readonly string[] ButtonStates = ["", "PointerOver", "Pressed", "Disabled"];

    internal static void Apply(FrameworkElement element, GlazeTheme text, GlazeTheme inset, Color fill,
        Color? highContrast, Color? highContrastSecondary)
    {
        if (element is Control && !OwnsNativeTemplateKeys(element)) return;

        var primary = highContrast ?? inset.TextPrimary;
        var secondary = highContrastSecondary ?? highContrast ?? inset.TextSecondary;
        var muted = highContrastSecondary ?? highContrast ?? inset.TextMuted;
        var accent = highContrast ?? inset.AccentForeground;
        var focus = highContrast ?? inset.AccentForeground;
        var neutral = highContrast.HasValue ? fill : inset.Elevated;
        var hover = highContrast.HasValue ? fill : GlazePalette.Mix(neutral, inset.DefaultAccent, 0.10);
        var pressed = highContrast.HasValue ? fill : GlazePalette.Mix(neutral, inset.DefaultAccent, 0.18);
        var border = highContrast ?? ToColor(OverviewContrast.Separator(
            new GlazeColor(neutral.R, neutral.G, neutral.B), new GlazeColor(secondary.R, secondary.G, secondary.B)));
        var popupEdge = highContrast ?? ToColor(OverviewContrast.Separator(
            new GlazeColor(fill.R, fill.G, fill.B), new GlazeColor(secondary.R, secondary.G, secondary.B)));
        if (highContrast is null)
        {
            primary = GlazePalette.EnsureContrast(primary, neutral, hover, pressed);
            muted = GlazePalette.EnsureContrast(muted, neutral, hover, pressed);
            secondary = GlazePalette.EnsureContrast(secondary, neutral, hover, pressed);
            accent = GlazePalette.EnsureContrast(accent, neutral, hover, pressed);
            focus = accent;
            border = GlazePalette.WithAlpha(primary, 0x90);
        }

        if (element is not Control || element is ContentDialog or MenuFlyoutPresenter or FlyoutPresenter)
        {
            Set(element, "TextFillColorPrimaryBrush", highContrast ?? text.TextPrimary);
            Set(element, "TextFillColorSecondaryBrush", highContrastSecondary ?? highContrast ?? text.TextSecondary);
            Set(element, "TextFillColorTertiaryBrush", highContrastSecondary ?? highContrast ?? text.TextMuted);
            Set(element, "TextFillColorDisabledBrush", muted);
            Set(element, "SystemControlForegroundBaseHighBrush", primary);
            Set(element, "SystemControlForegroundBaseMediumBrush", secondary);
            Set(element, "ApplicationPageBackgroundThemeBrush", fill);
            Set(element, "MenuFlyoutPresenterBackground", fill);
            Set(element, "MenuFlyoutPresenterBorderBrush", popupEdge);
            Set(element, "FlyoutPresenterBackground", fill);
            Set(element, "ContentDialogBackground", fill);
            Set(element, "ComboBoxDropDownBackground", fill);
            Set(element, "ComboBoxDropDownBorderBrush", popupEdge);
            Set(element, "ToolTipBackground", fill);
            Set(element, "ToolTipForeground", primary);
            Set(element, "ToolTipBorderBrush", popupEdge);
        }

        if (element is ContentDialog or MenuFlyoutPresenter or FlyoutPresenter)
        {
            ((Control)element).Background = Get(element, "GlazeScopedTransientFill", fill);
            ((Control)element).Foreground = Get(element, "GlazeScopedTransientText", primary);
        }

        if (element is ComboBox combo)
        {
            _ = WatchedDropdowns.GetValue(combo, key =>
            {
                key.DropDownOpened += (_, _) => ThemeApplicator.ApplyTransientTheme(key);
                return new object();
            });
        }
        if (element is Control control && element is Button or ToggleButton or RepeatButton or ComboBox or TextBox)
        {
            var direct = DirectColors.GetValue(element, _ => new DirectPaint(
                control.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue,
                control.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue ||
                ReferenceEquals(control.Foreground, Application.Current.Resources["GlazeTextPrimaryBrush"])));
            if (direct.Background)
            {
                var painted = Get(element, "GlazeNativeDirectFill", element is TextBox ? fill : neutral);
                if (!ReferenceEquals(control.Background, painted)) control.Background = painted;
            }
            if (direct.Foreground)
            {
                var ink = Get(element, "GlazeNativeDirectText", control.IsEnabled ? primary : muted);
                if (!ReferenceEquals(control.Foreground, ink)) control.Foreground = ink;
            }
        }

        foreach (var kind in ButtonKinds)
        {
            if (element is Control && !IsKind(element, kind)) continue;
            for (var i = 0; i < ButtonStates.Length; i++)
            {
                var state = ButtonStates[i];
                Set(element, kind + "Background" + state, i is 1 ? hover : i is 2 ? pressed : neutral);
                Set(element, kind + "Foreground" + state, i is 3 ? muted : primary);
                Set(element, kind + "BorderBrush" + state, kind == "ComboBox" ? focus : border);
                if (kind == "ToggleButton" && i < 3)
                {
                    Set(element, kind + "BackgroundChecked" + state, pressed);
                    Set(element, kind + "ForegroundChecked" + state, primary);
                    Set(element, kind + "BorderBrushChecked" + state, focus);
                }
            }
        }

        if (element is ComboBox || element is not Control)
        {
            Set(element, "ComboBoxDropDownBackground", fill);
            Set(element, "ComboBoxBackgroundFocused", neutral);
            Set(element, "ComboBoxForegroundFocused", primary);
            Set(element, "ComboBoxBackgroundFocusedPressed", pressed);
            Set(element, "ComboBoxForegroundFocusedPressed", primary);
            Set(element, "ComboBoxItemForeground", primary);
            Set(element, "ComboBoxItemForegroundSelected", primary);
            Set(element, "ComboBoxItemBackgroundPointerOver", hover);
            Set(element, "ComboBoxItemBackgroundSelected", pressed);
            Set(element, "ComboBoxItemBackgroundSelectedPointerOver", pressed);
        }
        if (element is TextBox || element is not Control)
        {
            foreach (var state in ButtonStates)
            {
                Set(element, "TextControlBackground" + state, fill);
                Set(element, "TextControlBorderBrush" + state, focus);
                Set(element, "TextControlForeground" + state, primary);
                Set(element, "TextControlPlaceholderForeground" + state, secondary);
            }
            Set(element, "TextControlBackgroundFocused", fill);
            Set(element, "TextControlBorderBrushFocused", focus);
            Set(element, "TextControlForegroundFocused", primary);
            Set(element, "TextControlPlaceholderForegroundFocused", secondary);
        }

        if (element is Slider || element is not Control)
        {
            Set(element, "SliderTrackFill", GlazePalette.WithAlpha(primary, 0x80));
            Set(element, "SliderTrackValueFill", accent);
            Set(element, "SliderTrackValueFillPointerOver", accent);
            Set(element, "SliderThumbBackground", accent);
        }

        if (element is MenuFlyoutItemBase || element is not Control)
        {
            Set(element, "MenuFlyoutItemForeground", primary);
            Set(element, "MenuFlyoutItemForegroundPointerOver", primary);
            Set(element, "MenuFlyoutItemForegroundPressed", primary);
            Set(element, "MenuFlyoutItemBackgroundPointerOver", hover);
            Set(element, "MenuFlyoutItemBackgroundPressed", pressed);
        }
    }

    private static Color ToColor(GlazeColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static bool OwnsNativeTemplateKeys(FrameworkElement element) =>
        element is Button or ToggleButton or RepeatButton or ComboBox or TextBox or Slider
            or ContentDialog or MenuFlyoutPresenter or MenuFlyoutItemBase or FlyoutPresenter;

    private static bool IsKind(FrameworkElement element, string kind) => kind switch
    {
        "Button" => element is Button,
        "ToggleButton" => element is ToggleButton,
        "RepeatButton" => element is RepeatButton,
        "ComboBox" => element is ComboBox,
        _ => false
    };

    internal static void ApplyTextInputForeground(TextBox box, SolidColorBrush primary, SolidColorBrush secondary)
    {
        foreach (var suffix in new[] { "", "PointerOver", "Focused" })
        {
            Set(box, "TextControlForeground" + suffix, primary.Color);
            Set(box, "TextControlPlaceholderForeground" + suffix, secondary.Color);
        }
    }

    private static SolidColorBrush Get(FrameworkElement element, string key, Color color)
    {
        var owned = Owned.GetOrCreateValue(element);
        if (!owned.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(color);
            owned.Add(key, brush);
        }
        else if (brush.Color != color) brush.Color = color;
        return brush;
    }

    private static void Set(FrameworkElement element, string key, Color color)
    {
        var authored = Authored.GetValue(element, x => x.Resources.Keys.ToHashSet());
        if (authored.Contains(key)) return;
        var brush = Get(element, key, color);
        if (!element.Resources.TryGetValue(key, out var found) || !ReferenceEquals(found, brush))
            element.Resources[key] = brush;
    }
}
