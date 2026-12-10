using GlazeShell.Core.Models;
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
        if (_editSlot is { } edit) EditorTitle.Text = $"Добавить в слот {edit}";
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
            Content = title,
            CornerRadius = new CornerRadius(8),
            Background = Color(active ? "GlazePopoverSelected" : "GlazePopoverElevated"),
            Foreground = Color("GlazePopoverPrimary"),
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
            if (_readOnly) return;
            _editSlot = number;
            _selected = null;
            AppPicker.Text = Address.Text = "";
            WindowChoices.Children.Clear();
            Feedback.Text = "";
            StopShelfPreview();
            RenderShelf();
            return;
        }

        if (!StoreShelf(_layout with { SelectedSlot = number })) return;
        _editSlot = null;
        RenderShelf();
        _ = ActivateShelfSelectionAsync();
    }

    private void OnShelfOverview(object sender, RoutedEventArgs args)
    {
        if (_layout.SelectedSlot is not null && !StoreShelf(_layout with { SelectedSlot = null })) return;
        _editSlot = null;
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
        if (!StoreShelf(_layout.Put(slot) with { SelectedSlot = slot.Number })) return;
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
        if (selected)
        {
            StopShelfPreview();

        }
        ReleaseWebsiteTab(number);
        RenderShelf();
    }

    private async void OnChooseRunningWindow(object sender, RoutedEventArgs args)
    {
        if (_editSlot is not { } number) return;
        try
        {
            var windows = await Task.Run(RunningWindows);
            if (_closed || !IsOpenOrOpening || _editSlot != number) return;
            WindowChoices.Children.Clear();
            if (windows.Length == 0) Feedback.Text = "Нет открытых окон для закрепления.";
            foreach (var window in windows)
                WindowChoices.Children.Add(ShelfButton(CompactText(window.Title, 48), () => PinOpenWindow(number, window)));
            _adaptiveHeight.RequestMeasure();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { if (!_closed && _editSlot == number) Feedback.Text = "Не удалось получить открытые окна."; }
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
