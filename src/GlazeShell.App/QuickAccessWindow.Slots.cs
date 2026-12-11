using GlazeShell.Core.Models;
using GlazeShell.Windows.Applications;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private void RenderShelf()
    {
        SlotStrip.Children.Clear();
        var last = Math.Min(QuickAccessEntry.Limit, Math.Max(4,
            Math.Max(_editSlot ?? 0, _layout.Slots.Select(slot => slot.Number).DefaultIfEmpty().Max() + 1)));
        for (var number = 1; number <= last; number++)
        {
            var index = number;
            var slot = _layout.Slots.FirstOrDefault(item => item.Number == index);
            var active = _editSlot == index || _editSlot is null && _layout.SelectedSlot == index;
            var button = ShelfButton(slot is null ? $"{index} +" : $"{index} · {ShortLabel(slot.Entry.Name)}",
                () => SelectSlot(index), active);
            AutomationProperties.SetName(button, slot is null ? $"Слот {index}: добавить" : $"Слот {index}: {slot.Entry.Name}");
            SlotStrip.Children.Add(button);
        }

        Editor.Visibility = _editSlot is not null ? Visibility.Visible : Visibility.Collapsed;
        PreviewPane.Visibility = CurrentSlot is not null ? Visibility.Visible : Visibility.Collapsed;
        RemoveSlotButton.IsEnabled = CurrentSlot is not null && !_readOnly;
        Rows.Visibility = !RunningMode && (_editSlot is not null || CurrentSlot is not null) ? Visibility.Collapsed : Visibility.Visible;
        if (_editSlot is { } edit)
            EditorTitle.Text = _layout.Slots.Any(slot => slot.Number == edit) ? $"Изменить слот {edit}" : $"Добавить в слот {edit}";
        EditSlotButton.IsEnabled = CurrentSlot is not null && !_readOnly;
        if (CurrentSlot is { } current) PreviewTitle.Text = $"{current.Number} · {current.Entry.Name}";
        WebsitePersistence.Visibility = CurrentSlot is { Entry.IsWebsite: true } ? Visibility.Visible : Visibility.Collapsed;
        WebsitePersistence.IsEnabled = !_readOnly;
        WebsitePersistence.IsOn = CurrentSlot?.RemembersWebsite == true;

        Rows.Children.Clear();
        if (Rows.Visibility == Visibility.Visible)
        {
            if (_layout.Slots.Count == 0) AddHint("Слоты пока пусты. Нажми «1 +» или кнопку «+».");
            foreach (var slot in _layout.Slots)
            {
                var icon = AddRow($"{slot.Number} · {slot.Entry.Name}", slot.Entry.IsWebsite ? new Uri(slot.Entry.Target).Host : "Окно приложения",
                    slot.Entry.IsWebsite ? "\uE774" : "\uE7C4", () => SelectSlot(slot.Number), () => RemoveSlot(slot.Number));
                if (!slot.Entry.IsWebsite) _ = SetImageAsync(icon, slot.ExecutablePath);
            }
        }

        UpdateShelfChrome();
        ShowShelfAudio();
        _adaptiveHeight.RequestMeasure();
    }

    private void OnWebsitePersistenceToggled(object sender, RoutedEventArgs args)
    {
        if (!_loaded || RunningMode || CurrentSlot is not { Entry.IsWebsite: true } slot ||
            slot.RemembersWebsite == WebsitePersistence.IsOn) return;
        if (!StoreShelf(_layout.Put(slot with { SaveWebsiteSession = WebsitePersistence.IsOn })))
        {
            WebsitePersistence.IsOn = slot.RemembersWebsite;
            return;
        }
        ReleaseWebsiteTab(slot.Number);
        _ = ActivateShelfSelectionAsync();
    }

    private static string ShortLabel(string title) => title.Length <= 11 ? title : title[..10] + "…";

    private Button ShelfButton(string title, Action action, bool active = false)
    {
        var button = new Button
        {
            Style = (Style)Root.Resources["ShelfAction"],
            Content = title,
            CornerRadius = new CornerRadius(8),
            Background = Color(active ? "GlazePopoverSelected" : "GlazePopoverElevated"),
            Foreground = Color("GlazePopoverPrimary"),
            FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Padding = new Thickness(9, 4, 9, 4),
            MinHeight = 28,
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void SelectSlot(int number)
    {
        if (_layout.Slots.All(slot => slot.Number != number))
        {
            BeginSlotEdit(number);
            return;
        }

        if (!StoreShelf(_layout with { SelectedSlot = number })) return;
        _editSlot = null;
        RenderShelf();
        _ = ActivateShelfSelectionAsync();
    }

    private void OnEditShelfSlot(object sender, RoutedEventArgs args)
    {
        if (CurrentSlot is { } slot) BeginSlotEdit(slot.Number);
    }

    private void BeginSlotEdit(int number)
    {
        if (_readOnly || RunningMode || !IsOpenOrOpening) return;
        var previous = _layout.Slots.FirstOrDefault(slot => slot.Number == number);
        _editSlot = number;
        _selected = null;
        AppPicker.Text = previous is { Entry.IsWebsite: false } ? previous.Entry.Name : "";
        Address.Text = previous is { Entry.IsWebsite: true } ? previous.Entry.Target : "";
        WindowChoices.Children.Clear();
        Feedback.Text = "";
        StopShelfPreview(keepTemporary: previous?.Number == _layout.SelectedSlot);
        RenderShelf();
    }

    private void OnCancelShelfEdit(object sender, RoutedEventArgs args)
    {
        if (_editSlot is null) return;
        _editSlot = null;
        WindowChoices.Children.Clear();
        Feedback.Text = "";
        RenderShelf();
        _ = ActivateShelfSelectionAsync();
    }

    private void OnShelfOverview(object sender, RoutedEventArgs args)
    {
        if (_layout.SelectedSlot is not null && !StoreShelf(_layout with { SelectedSlot = null })) return;
        _editSlot = null;
        SetPreviewOnly(false);
        StopShelfPreview();
        RenderShelf();
    }

    private void OnAddShelfSlot(object sender, RoutedEventArgs args)
    {
        var number = Enumerable.Range(1, QuickAccessEntry.Limit)
            .FirstOrDefault(candidate => _layout.Slots.All(slot => slot.Number != candidate));
        if (number == 0) Feedback.Text = "Все 16 слотов заняты.";
        else SelectSlot(number);
    }

    private void PinSlot(QuickAccessSlot slot, WindowInfo? window = null)
    {
        if (!CanEditOpenSource(slot.Number, _previewVersion)) return;
        var previous = _layout.Slots.FirstOrDefault(existing => existing.Number == slot.Number);
        if (!StoreShelf(_layout.Put(slot) with { SelectedSlot = slot.Number })) return;
        if (previous?.GetWebsiteProfileName() != slot.GetWebsiteProfileName()) _shelfWebAudio.Remove(slot.Number);
        if (previous != slot) ReleaseWebsiteTab(slot.Number);
        _slotWindows.Remove(slot.Number);
        if (window is not null && TryReadWindow(window, out var identity))
            _slotWindows[slot.Number] = (window.Id, identity);
        _editSlot = null;
        RenderShelf();
        _ = ActivateShelfSelectionAsync();
    }

    private void OnRemoveShelfSlot(object sender, RoutedEventArgs args)
    {
        if (CurrentSlot is { } slot) RemoveSlot(slot.Number);
    }

    private void RemoveSlot(int number)
    {
        var selected = _layout.SelectedSlot == number;
        if (!StoreShelf(_layout.Remove(number))) return;
        _slotWindows.Remove(number);
        _shelfWebAudio.Remove(number);
        if (selected)
        {
            StopShelfPreview();

        }
        ReleaseWebsiteTab(number);
        RenderShelf();
    }

    private async void OnChooseRunningWindow(object sender, RoutedEventArgs args)
    {
        var version = _previewVersion;
        if (_editSlot is not { } number || !CanEditOpenSource(number, version)) return;
        try
        {
            var windows = await Task.Run(RunningWindows);
            if (!CanEditOpenSource(number, version)) return;
            WindowChoices.Children.Clear();
            Feedback.Text = windows.Length == 0 ? "Нет открытых окон. Проверяю фоновые приложения…" : "";
            foreach (var window in windows)
            {
                var app = _catalog.FirstOrDefault(entry => string.Equals(entry.ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                var label = app?.Name ?? window.ProcessName ?? "Окно";
                var title = CompactText(window.Title, 160);
                var button = ShelfButton($"{CompactText(label, 18)} · {CompactText(title, 30)}", () =>
                {
                    if (CanEditOpenSource(number, version)) PinOpenWindow(number, window);
                });
                AutomationProperties.SetName(button, $"{label}: {title}");
                ToolTipService.SetToolTip(button, title);
                WindowChoices.Children.Add(button);
            }
            _adaptiveHeight.RequestMeasure();

            var visible = windows.Select(window => window.ExecutablePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var catalog = _catalog.Length > 0 ? _catalog : (await _applications.DiscoverAsync()).ToArray();
            if (!CanEditOpenSource(number, version)) return;
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var candidates = catalog.Where(app => app.IsLaunchable && !app.IsSystemApplication &&
                app.ExecutablePath is { } path && !visible.Contains(path) &&
                RunningAppsLayout.IncludeApplicationPath(path, windowsDir)).ToArray();
            var active = await Task.Run(() => ProcessInspector.RunningCatalogPaths(candidates.Select(app => app.ExecutablePath!)));
            if (!CanEditOpenSource(number, version)) return;
            var background = candidates.Where(app => active.Contains(app.ExecutablePath!))
                .DistinctBy(app => app.ExecutablePath, StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
            if (background.Length > 0)
            {
                WindowChoices.Children.Add(new TextBlock { Text = "В фоне", Foreground = Color("GlazePopoverSecondary") });
                foreach (var app in background)
                    WindowChoices.Children.Add(ShelfButton(CompactText(app.Name, 42), () =>
                    {
                        if (CanEditOpenSource(number, version))
                            PinSlot(new(number, new(CompactText(app.Name, 80), app.Id, false), app.ExecutablePath));
                    }));
            }
            Feedback.Text = windows.Length == 0 && background.Length == 0 ? "Нет открытых окон или фоновых приложений." : "";
            _adaptiveHeight.RequestMeasure();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (CanEditOpenSource(number, version) && WindowChoices.Children.Count == 0)
                Feedback.Text = "Не удалось получить открытые окна.";
        }
    }

    private void PinOpenWindow(int number, WindowInfo window)
    {
        if (!TryReadWindow(window, out _) || window.ExecutablePath is null)
        { Feedback.Text = "Окно уже закрыто."; return; }
        var app = _catalog.FirstOrDefault(app => string.Equals(app.ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        var title = CompactText(window.Title, 2048);
        PinSlot(new(number, new(CompactText(title, 80), app?.Id ?? "window:" + Guid.NewGuid().ToString("N"), false),
            window.ExecutablePath, title), window);
    }
}
