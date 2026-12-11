using GlazeShell.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private void RenderRunningApps(IReadOnlyList<RunningAppGroup> applications)
    {
        Rows.Children.Clear();
        if (applications.Count == 0)
        {
            AddHint("Нет открытых несистемных приложений.");
            _adaptiveHeight.RequestMeasure();
            return;
        }

        const int columns = 5;
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (var c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var index = 0; index < applications.Count; index++)
        {
            var app = applications[index];
            var main = app.Windows.Count > 0 ? app.Windows[0] : null;
            var label = CompactText(app.App?.Name ?? main?.ProcessName ?? main?.Title ?? "Приложение", 56);
            var row = index / columns;
            if (index % columns == 0)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var icon = new Grid { Width = 28, Height = 28 };
            icon.Children.Add(new FontIcon { Glyph = "\uE7C4", FontSize = 19, Foreground = Color("GlazePopoverPrimary") });
            var button = new Button
            {
                Style = (Style)Root.Resources["ShelfAction"],
                Content = icon,
                MinWidth = 0,
                MinHeight = 42,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(10),
                Background = Color(main?.IsForeground == true ? "GlazePopoverSelected" : "GlazePopoverCard"),
                Foreground = Color("GlazePopoverPrimary"),
            };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, new ToolTip
            {
                Content = main is null ? label + " · работает в фоне" : label,
                Background = Color("GlazePopoverElevated"),
                Foreground = Color("GlazePopoverPrimary"),
            });

            if (main is null && app.App is { } background)
                button.Click += async (_, _) => await OpenBackgroundAppAsync(background.Id);
            else if (main is not null && app.Windows.Count == 1)
                button.Click += (_, _) => FocusRunningWindow(main);
            else
            {
                var menu = new MenuFlyout();
                foreach (var window in app.Windows)
                {
                    var item = new MenuFlyoutItem { Text = CompactText(window.Title, 70) };
                    item.Click += (_, _) => FocusRunningWindow(window);
                    menu.Items.Add(item);
                }
                button.Flyout = menu;
            }

            Grid.SetRow(button, row);
            Grid.SetColumn(button, index % columns);
            grid.Children.Add(button);
            _ = SetImageAsync(icon, app.Key, 27);
        }
        Rows.Children.Add(grid);
        _adaptiveHeight.RequestMeasure();
    }

    private async Task OpenBackgroundAppAsync(string id)
    {
        var version = _viewVersion;
        try
        {
            var result = await _launcher.LaunchAsync(id);
            if (!CurrentShelfView(version, running: true)) return;
            if (result.Started) ClosePanel(immediate: true);
            else Feedback.Text = "Не удалось открыть приложение.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (CurrentShelfView(version, running: true)) Feedback.Text = "Не удалось открыть приложение.";
        }
    }

    private void FocusRunningWindow(WindowInfo window)
    {
        if (_windows.GetWindow(window.Id) is { } current && current.ProcessId == window.ProcessId &&
            string.Equals(current.ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
            _windows.FocusWindow(window.Id))
            ClosePanel(immediate: true);
        else
            Feedback.Text = "Окно уже закрыто или недоступно.";
    }
}
