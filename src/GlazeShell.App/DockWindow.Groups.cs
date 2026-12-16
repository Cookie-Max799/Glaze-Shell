using GlazeShell.Core.Display;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Settings;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private readonly ISettingsManager _groupSettings;
    private readonly IApplicationManager _groupApplications;
    private readonly IApplicationLauncher _groupLauncher;
    private readonly ShelfBank _leftShelves = new(DockGroupSide.Left);
    private readonly ShelfBank _rightShelves = new(DockGroupSide.Right);
    private IReadOnlyList<DockAppGroup> _groupConfig = [];
    private MonitorBounds? _groupScreen;
    private MonitorBounds? _groupWork;
    private long _groupNextWorkArea;
    private bool _groupEdgeOverWindows;

    private (bool? Light, GlazeShell.Core.Theming.GlassBackdrop? Sample) ReadDockGroupPalette() =>
        (_dockLightBackground, _dockSample);

    private void UpdateGroupConfig(UserSettings settings, bool repaint = true)
    {
        _groupEdgeOverWindows = settings.DockGroupsEdgeOverWindows;
        var next = settings.DockEnabled && settings.DockGroupsEnabled ? settings.DockAppGroups : [];
        if (!_groupConfig.SequenceEqual(next))
        {
            _groupConfig = next;
            SetGroups(_leftShelves);
            SetGroups(_rightShelves);
        }

        if (repaint) RefreshGroupPalette();

        void SetGroups(ShelfBank bank)
        {
            var groups = next.Where(group => group.Side == bank.Side).ToArray();
            if (bank.Groups.SequenceEqual(groups)) return;
            bank.Groups = groups;
            bank.Dirty = true;
            if (groups.Length == 0) bank.Close();
        }
    }

    private void RefreshGroupPalette()
    {
        foreach (var shelf in _leftShelves.Shelves.Values) shelf.RefreshTheme();
        foreach (var shelf in _rightShelves.Shelves.Values) shelf.RefreshTheme();
        _leftShelves.Pager?.RefreshTheme();
        _rightShelves.Pager?.RefreshTheme();
    }

    private bool ObserveGroupShelves(bool cursorAvailable, int x, int y)
    {
        if (_groupConfig.Count == 0) return false;
        // Like the Dock, reserve only the shelf's own footprint, not the whole desktop.
        var allow = !_suppressed && !_nativeHiddenForHandoff &&
            !_overviewVisible && !_taskViewHidden && !_windowSwitch.Pending && !_windowSwitch.Closing &&
            !(_foreignForeground && (_foregroundHwnd == 0 || ShellForeground.IsTaskSwitchUi(_foregroundHwnd))) &&
            Microsoft.UI.Xaml.Application.Current is not App { IsStartMenuOpen: true };
        if (!allow)
        {
            _leftShelves.Hide();
            _rightShelves.Hide();
            return false;
        }

        var now = Environment.TickCount64;
        if (now >= _groupNextWorkArea || _groupScreen is null || _groupWork is null)
        {
            var display = DisplayArea.GetFromPoint(new global::Windows.Graphics.PointInt32(_dockLeft + _dockWidth / 2, _dockTop),
                DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
            var outer = display.OuterBounds;
            var area = display.WorkArea;
            _groupScreen = _monitorTarget.Target?.Bounds ?? new MonitorBounds(outer.X, outer.Y, outer.Width, outer.Height);
            _groupWork = area.Width > 0 && area.Height > 0 ? new MonitorBounds(area.X, area.Y, area.Width, area.Height) : _groupScreen;
            _groupNextWorkArea = now + 750;
        }

        var screen = _groupScreen;
        var work = _groupWork;
        var height = Math.Min(290, work.Height / _deviceScale - 8);
        var showIdleStrips = _desktopForeground || _reveal > 0.01;
        var dockExplicitlyRevealed = _revealUntil > DateTimeOffset.UtcNow;
        var screenBottom = screen.Y + screen.Height;
        return Check(_leftShelves) | Check(_rightShelves);

        bool Check(ShelfBank bank)
        {
            if (bank.Groups.Length == 0) return false;
            var next = DockGroupLayout.Pack(screen, work, _dockLeft, _dockWidth, _deviceScale,
                bank.Side, bank.Groups.Length, bank.Page);
            if (next is not { } page)
            {
                bank.Hide();
                return false;
            }

            if (bank.Dirty || bank.Layout != page)
            {
                if (bank.Shelves.Values.Any(shelf => shelf.IsDragging)) return true;
                SyncGroupPage(bank, page);
            }
            var over = false;
            for (var i = 0; i < page.Count; i++)
            {
                var shelf = bank.Shelves[bank.Groups[page.First + i].Id];
                over |= ObserveSlot(shelf, page.SlotAt(i), DockGroupShelf.StripHeight);
            }
            if (page.Pager is { } pager && bank.Pager is not null)
                over |= ObserveSlot(bank.Pager, pager, DockGroupShelf.PagerHeight);
            return over;
        }

        bool ObserveSlot(DockGroupShelf shelf, DockGroupSlot slot, double collapsedHeight)
        {
            if (shelf.IsDragging) return true;
            var pixels = Math.Max(2, (int)Math.Round(collapsedHeight * _deviceScale));
            var visible = PanelOcclusion.VisibleBottomSpan(new PixelRect(slot.X, slot.Bottom - pixels, slot.Width, pixels),
                _movingWindow, _movingBounds, preferRight: shelf.IsLeftSide);
            var interactive = cursorAvailable && _movingWindow == 0;
            var edgeZone = Math.Max(2, (int)Math.Round(14 * _deviceScale));
            var physicalEdgeCovered = _groupEdgeOverWindows && slot.Bottom != screenBottom &&
                PanelOcclusion.IntersectsWindow(new PixelRect(slot.X, screenBottom - pixels, slot.Width, pixels),
                    _movingWindow, _movingBounds);
            var overlay = DockGroupVisibility.OverlaySlot(slot, screenBottom, physicalEdgeCovered);
            var atEdge = interactive && overlay.Contains(x, y, edgeZone);
            var peekHeight = Math.Max(pixels, (int)Math.Round(DockGroupShelf.LipHeight * _deviceScale));
            // A maximized window can cover the title even when it stops short of the idle strip.
            var appAtEdge = _groupEdgeOverWindows && (physicalEdgeCovered || visible.Width < slot.Width ||
                PanelOcclusion.IntersectsWindow(new PixelRect(slot.X, slot.Bottom - peekHeight, slot.Width, peekHeight),
                    _movingWindow, _movingBounds));
            var overWindows = shelf.EdgeReveal.Observe(appAtEdge,
                dockExplicitlyRevealed || atEdge,
                interactive && shelf.HitsPoint(x, y, includePager: true), now);
            if (overWindows)
                return shelf.Observe(overlay, _deviceScale, height, interactive, x, y, now,
                    allowOccludedPointer: true, allowTitle: shelf.EdgeReveal.TitleAllowed(now));

            var exposed = new DockGroupSlot(visible.X, slot.Bottom, visible.Width);
            var idle = DockGroupVisibility.IdleSlot(slot, exposed, (int)Math.Round(32 * _deviceScale), showIdleStrips);
            if (idle is not { } frame)
            {
                shelf.Hide();
                return false;
            }

            // Showing a hint beside the Dock must not opt in to opening over the foreground app.
            var pointerOnExposedSpan = x >= exposed.X && x < exposed.X + exposed.Width;
            return shelf.Observe(frame, _deviceScale, height, interactive && pointerOnExposedSpan, x, y, now);
        }
    }

    private void SyncGroupPage(ShelfBank bank, DockGroupPage page)
    {
        bank.Layout = page;
        bank.Page = page.Page;
        bank.Dirty = false;
        var ids = bank.Groups.Skip(page.First).Take(page.Count).Select(group => group.Id).ToHashSet();
        foreach (var stale in bank.Shelves.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            bank.Shelves.Remove(stale, out var removed);
            removed?.Close();
        }

        void ChangePage(int direction)
        {
            if (bank.Layout is not { Pages: > 1 } plan) return;
            var candidate = plan.Page + direction;
            bank.Page = candidate < 0 ? plan.Pages - 1 : candidate >= plan.Pages ? 0 : candidate;
        }

        for (var index = 0; index < page.Count; index++)
        {
            var group = bank.Groups[page.First + index];
            if (!bank.Shelves.TryGetValue(group.Id, out var shelf))
            {
                shelf = new DockGroupShelf(_themes, _groupApplications, _groupLauncher, bank.Side, ReadDockGroupPalette);
                shelf.SaveDrop = AddToGroup;
                bank.Shelves.Add(group.Id, shelf);
            }
            shelf.SetGroup(group, page.Pages > 1 ? ChangePage : null);
        }

        if (page.Pager is not null)
        {
            bank.Pager ??= new DockGroupShelf(_themes, _groupApplications, _groupLauncher, bank.Side, ReadDockGroupPalette);
            bank.Pager.SetPager(page.Page, page.Pages, ChangePage);
        }
        else if (bank.Pager is { } pager)
        {
            bank.Pager = null;
            pager.Close();
        }
    }

    internal bool IsPointerOverGroup() => OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) &&
        (_leftShelves.Shelves.Values.Any(shelf => shelf.HitsPoint(x, y)) ||
            _rightShelves.Shelves.Values.Any(shelf => shelf.HitsPoint(x, y)));

    private bool AddToGroup(Guid id, IReadOnlyList<string> apps, IReadOnlyList<string> folders)
    {
        var settings = _groupSettings.GetSettings();
        var old = settings.DockAppGroups.FirstOrDefault(group => group.Id == id);
        if (old is null || !settings.DockGroupsEnabled) return false;
        var updated = new DockAppGroup(id, old.Name, old.Side, old.AppIds.Concat(apps), old.Folders.Concat(folders), old.OpenFolderDirectly);
        if (updated.AppIds.Count == old.AppIds.Count && updated.Folders.Count == old.Folders.Count) return false;
        _groupSettings.SetSettings(UserSettingsEditor.With(settings,
            dockAppGroups: settings.DockAppGroups.Select(group => group.Id == id ? updated : group).ToArray()));
        return true;
    }

    private void CloseGroupShelves()
    {
        _leftShelves.Close();
        _rightShelves.Close();
    }

    private sealed class ShelfBank(DockGroupSide side)
    {
        internal DockGroupSide Side { get; } = side;
        internal DockAppGroup[] Groups { get; set; } = [];
        internal Dictionary<Guid, DockGroupShelf> Shelves { get; } = [];
        internal DockGroupShelf? Pager { get; set; }
        internal DockGroupPage? Layout { get; set; }
        internal int Page { get; set; }
        internal bool Dirty { get; set; }

        internal void Hide()
        {
            foreach (var shelf in Shelves.Values) shelf.Hide();
            Pager?.Hide();
        }

        internal void Close()
        {
            foreach (var shelf in Shelves.Values) shelf.Close();
            Shelves.Clear();
            Pager?.Close();
            Pager = null;
            Layout = null;
            Page = 0;
        }
    }
}
