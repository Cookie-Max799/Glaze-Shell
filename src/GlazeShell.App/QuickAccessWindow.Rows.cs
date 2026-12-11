using GlazeShell.App.Presentation;
using GlazeShell.Windows.Applications;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private readonly Dictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);
    private Task _iconQueue = Task.CompletedTask;

    private Grid AddRow(string title, string subtitle, string glyph, Action invoke, Action? remove = null)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        icon.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, Foreground = Color("GlazePopoverAccent") });
        content.Children.Add(icon);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Color("GlazePopoverPrimary"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (subtitle.Length > 0) labels.Children.Add(new TextBlock { Text = subtitle, FontSize = 11,
            Foreground = Color("GlazePopoverSecondary"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(labels, 1);
        content.Children.Add(labels);
        var button = new Button
        {
            Style = (Style)Root.Resources["ShelfAction"],
            Content = content,
            Foreground = Color("GlazePopoverPrimary"),
            MinHeight = 42, Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10), Background = Color("GlazePopoverCard") };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => invoke();
        row.Children.Add(button);
        if (remove is not null)
        {
            var delete = new Button
            {
                Style = (Style)Root.Resources["ShelfAction"],
                Foreground = Color("GlazePopoverPrimary"),
                Background = Color("GlazePopoverElevated"),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 12, Foreground = Color("GlazePopoverPrimary") },
                VerticalAlignment = VerticalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
            AutomationProperties.SetName(delete, $"Открепить {title}");
            ToolTipService.SetToolTip(delete, "Открепить");
            Grid.SetColumn(delete, 1);
            delete.Click += (_, _) => remove();
            row.Children.Add(delete);
        }
        Rows.Children.Add(row);
        return icon;
    }

    private async Task SetImageAsync(Grid icon, string? path, double iconSize = 22)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return;
        const int size = 64;
        var previous = _iconQueue;
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _iconQueue = queued.Task;
        await previous;
        try
        {
            if (_closed || !IsOpenOrOpening) return;
            if (!_icons.TryGetValue(path, out var image))
            {
                var pixels = await Task.Run(() => ShellIconProvider.TryGetIcon(path, size));
                if (_closed || pixels is null || IconBitmap.Create(pixels, size) is not { } source) return;
                if (_icons.Count >= 128) _icons.Clear();
                image = _icons[path] = source;
            }
            icon.Children.Clear();
            icon.Children.Add(new Image { Width = iconSize, Height = iconSize, Source = image, Stretch = Stretch.Uniform });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
        finally { queued.SetResult(); }
    }
}
