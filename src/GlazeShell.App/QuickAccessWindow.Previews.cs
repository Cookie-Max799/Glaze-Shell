using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Launcher = Windows.System.Launcher;

namespace GlazeShell.App;

[SuppressMessage("Design", "CA1001", Justification = "Closing the window disposes the owned desktop thumbnail.")]
public sealed partial class QuickAccessWindow
{
    private readonly Dictionary<int, (string Id, PreviewWindowIdentity Identity)> _slotWindows = [];
    private const int RetainedWebsiteTabs = 3;
    private readonly Dictionary<int, (ShelfWebsitePreview Preview, long Used)> _websiteTabs = [];
    private long _websiteTabOrder;
    private ShelfWebsitePreview? _webPreview;
    private DesktopThumbnail? _livePreview;
    private DispatcherQueueTimer? _previewTimer;
    private int _previewVersion;
    private long _nextSnapshot;
    private bool _snapshotBusy;
    private double _previewScale = 1;

    private async Task ActivateShelfSelectionAsync()
    {
        var selected = CurrentSlot;
        var keepTemporary = selected is { Entry.IsWebsite: true } &&
            _websiteTabs.TryGetValue(selected.Number, out var savedTab) && ReferenceEquals(savedTab.Preview, _webPreview);
        StopShelfPreview(keepTemporary);
        var version = _previewVersion;
        if (_closed || RunningMode || !IsOpenOrOpening || CurrentSlot is not { } slot) return;
        try
        {
            if (slot.Entry.IsWebsite)
            {
                if (QuickAccessEntry.ParseWebsite(slot.Entry.Target) is not { } uri) return;
                _webPreview = GetWebsiteTab(slot.Number);
                var audio = WebsiteAudio(slot.Number);
                _webPreview.SetPreviewAudio(audio.Volume / 100d, audio.Muted);
                if (slot.GetWebsiteProfileName() is { } profileName)
                    await _webPreview.ShowAsync(uri, profileName, slot.RemembersWebsite, slot.GetWebsiteNavigationName());
                return;
            }

            _webPreview = null;
            PreviewStatus.Text = "Ищу окно…";
            if (_slotWindows.TryGetValue(slot.Number, out var saved) && saved.Identity.Exists)
            {
                StartWindowPreview(slot.Number);
                return;
            }

            _slotWindows.Remove(slot.Number);
            var appPath = slot.ExecutablePath ?? _catalog.FirstOrDefault(app =>
                string.Equals(app.Id, slot.Entry.Target, StringComparison.OrdinalIgnoreCase))?.ExecutablePath;
            if (appPath is null)
            {
                var app = await _applications.GetAsync(slot.Entry.Target);
                if (!StillPreviewing(slot, version)) return;
                appPath = app?.ExecutablePath;
            }

            var windows = await Task.Run(RunningWindows);
            if (!StillPreviewing(slot, version)) return;
            var matching = windows.Where(window => appPath is not null &&
                string.Equals(appPath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase)).ToArray();
            var exact = slot.WindowTitle is null ? matching : matching.Where(slot.Matches).ToArray();
            if (exact.Length == 1 && TryReadWindow(exact[0], out var identity))
            {
                _slotWindows[slot.Number] = (exact[0].Id, identity);
                StartWindowPreview(slot.Number);
                return;
            }

            PreviewStatus.Text = matching.Length > 0 ? "Выбери нужное окно ниже." : "Окно не открыто или недоступно.";
            foreach (var window in matching)
            {
                var item = window;
                PreviewWindowChoices.Children.Add(ShelfButton(CompactText(item.Title, 48), () =>
                {
                    if (TryReadWindow(item, out var chosen))
                    {
                        var bound = slot with { ExecutablePath = item.ExecutablePath, WindowTitle = CompactText(item.Title, 2048) };
                        if (!StoreShelf(_layout.Put(bound))) return;
                        _slotWindows[slot.Number] = (item.Id, chosen);
                        PreviewWindowChoices.Children.Clear();
                        PreviewWindowChoices.Visibility = Visibility.Collapsed;
                        StartWindowPreview(slot.Number);
                    }
                }));
            }
            PreviewWindowChoices.Children.Add(ShelfButton("Обновить окна", () => _ = ActivateShelfSelectionAsync()));
            PreviewWindowChoices.Visibility = _previewOnly ? Visibility.Collapsed : Visibility.Visible;
            _adaptiveHeight.RequestMeasure();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { if (StillPreviewing(slot, version)) PreviewStatus.Text = "Не удалось показать предпросмотр."; }
    }

    private ShelfWebsitePreview GetWebsiteTab(int slotNumber)
    {
        if (!_websiteTabs.TryGetValue(slotNumber, out var item))
        {
            if (_websiteTabs.Count >= RetainedWebsiteTabs)
                ReleaseWebsiteTab(_websiteTabs.MinBy(pair => pair.Value.Used).Key);

            item = (new ShelfWebsitePreview(PreviewHost,
                message => { if (IsVisibleWebsiteSlot(slotNumber)) PreviewStatus.Text = message; },
                address =>
                {
                    if (!IsVisibleWebsiteSlot(slotNumber)) return;
                    WebsiteOrigin.Text = address;
                    WebsiteOrigin.Visibility = _previewOnly || string.IsNullOrEmpty(address) ? Visibility.Collapsed : Visibility.Visible;
                }), 0);
        }

        _websiteTabs[slotNumber] = (item.Preview, ++_websiteTabOrder);
        return item.Preview;
    }

    private bool IsVisibleWebsiteSlot(int number) =>
        !_closed && !RunningMode && IsOpenOrOpening && CurrentSlot is { Entry.IsWebsite: true } slot && slot.Number == number;

    private void ReleaseWebsiteTab(int number)
    {
        if (!_websiteTabs.Remove(number, out var item)) return;
        if (ReferenceEquals(_webPreview, item.Preview)) _webPreview = null;
        item.Preview.Reset();
    }

    private void ReleaseAllWebsiteTabs()
    {
        foreach (var number in _websiteTabs.Keys.ToArray()) ReleaseWebsiteTab(number);
    }

    private bool StillPreviewing(QuickAccessSlot slot, int version) =>
        !_closed && !RunningMode && IsOpenOrOpening && _previewVersion == version && CurrentSlot == slot;

    private static bool TryReadWindow(WindowInfo window, out PreviewWindowIdentity identity)
    {
        identity = default;
        if (!long.TryParse(window.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle)) return false;
        identity = PreviewWindowIdentity.Read((nint)handle);
        return identity.Exists && identity.ProcessId == window.ProcessId;
    }

    private void StartWindowPreview(int number)
    {
        _previewTimer?.Stop();
        _livePreview?.Dispose();
        _livePreview = null;
        PreviewStatus.Text = "Загружаю миниатюру…";
        _nextSnapshot = 0;
        _previewTimer ??= MakePreviewTimer();
        _previewTimer.Start();
        _ = RefreshWindowPreviewAsync(number);
        _ = RefreshWindowAudioAsync();
    }

    private DispatcherQueueTimer MakePreviewTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(90);
        timer.Tick += (_, _) =>
        {
            if (CurrentSlot is { Entry.IsWebsite: false } slot) _ = RefreshWindowPreviewAsync(slot.Number);
            else timer.Stop();
        };
        return timer;
    }

    private void StopShelfPreview(bool keepTemporary = false)
    {
        _previewVersion++;
        InvalidateShelfAudio();
        _previewTimer?.Stop();
        _webPreview?.Hide();
        if (!keepTemporary && _webPreview is { IsTemporary: true } temporary)
        {
            var owned = _websiteTabs.FirstOrDefault(pair => ReferenceEquals(pair.Value.Preview, temporary));
            if (owned.Key != 0) ReleaseWebsiteTab(owned.Key);
        }
        WebsiteOrigin.Text = string.Empty;
        WebsiteOrigin.Visibility = Visibility.Collapsed;
        _livePreview?.Dispose();
        _livePreview = null;
        SnapshotImage.Source = null;
        ResetWindowPreviewZoom();
        PreviewStatus.Text = "";
        PreviewWindowChoices.Children.Clear();
        PreviewWindowChoices.Visibility = Visibility.Collapsed;
    }

    private async void OnOpenPreviewExternally(object sender, RoutedEventArgs args)
    {
        if (CurrentSlot is not { } slot) return;
        try
        {
            bool opened;
            if (slot.Entry.IsWebsite)
                opened = QuickAccessEntry.ParseWebsite(slot.Entry.Target) is { } uri && await Launcher.LaunchUriAsync(uri);
            else if (_slotWindows.TryGetValue(slot.Number, out var saved) && saved.Identity.Exists)
                opened = _windows.FocusWindow(saved.Id);
            else
                opened = await _applications.GetAsync(slot.Entry.Target) is { } app && (await _launcher.LaunchAsync(app.Id)).Started;

            if (_closed || CurrentSlot != slot) return;
            if (opened && !IsPinned) ClosePanel(immediate: true);
            else if (!opened) Feedback.Text = "Не удалось открыть: попробуй запустить приложение вручную и обновить слот.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { if (!_closed && CurrentSlot == slot) Feedback.Text = "Не удалось открыть отдельно."; }
    }
}
