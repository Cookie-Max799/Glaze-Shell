using System;
using System.Linq;
using GlazeShell.Core.Models;
using GlazeShell.Core.Recovery;
using GlazeShell.Core.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class SettingsCatalogTests
{
    [TestMethod]
    [DataRow(StartMenuEdge.Left, 0.0, 0.75)]
    [DataRow(StartMenuEdge.Right, 1.0, 0.75)]
    [DataRow(StartMenuEdge.Top, 0.25, 0.0)]
    [DataRow(StartMenuEdge.Bottom, 0.25, 1.0)]
    public void StartMenuEdgeMovesSavedPlacement(StartMenuEdge edge, double horizontal, double vertical)
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "startMenuEdge");
        var placement = new StartMenuPosition("Display2", 0.25, 0.75, 420, 580);
        var source = UserSettingsEditor.With(UserSettings.CreateDefault(), startMenuPosition: placement);

        var updated = definition.Write(source, edge.ToString());

        Assert.AreEqual(edge, updated.StartMenuEdge);
        Assert.AreEqual(placement with { Horizontal = horizontal, Vertical = vertical }, updated.StartMenuPosition);
    }

    [TestMethod]
    [DataRow(-1905, 200, StartMenuEdge.Left)]
    [DataRow(-430, 200, StartMenuEdge.Right)]
    [DataRow(-1100, 55, StartMenuEdge.Top)]
    [DataRow(-1100, 480, StartMenuEdge.Bottom)]
    [DataRow(-1920, 40, StartMenuEdge.Top)]
    public void StartMenuUsesClosestEdgeOnSecondaryMonitor(int x, int y, StartMenuEdge expected)
    {
        var area = new MonitorBounds(-1920, 40, 1920, 1040);
        var window = new MonitorBounds(x, y, 420, 580);

        Assert.AreEqual(expected, StartMenuPosition.NearestEdge(window, area, StartMenuEdge.Top));
    }

    [TestMethod]
    public void PagesAreUniqueAndHaveTitles()
    {
        var ids = SettingsCatalog.Pages.Select(page => page.Id).ToArray();

        Assert.HasCount(ids.Length, ids.Distinct(StringComparer.Ordinal).ToArray(), "Page ids must be unique.");
        Assert.IsTrue(
            SettingsCatalog.Pages.All(page => !string.IsNullOrWhiteSpace(page.Title)),
            "Every page needs a title for the sidebar.");
    }

    [TestMethod]
    public void EverySettingBelongsToAKnownPage()
    {
        var pageIds = SettingsCatalog.Pages.Select(page => page.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var definition in SettingsCatalog.All)
        {
            Assert.Contains(
                definition.PageId,
                pageIds,
                $"Setting '{definition.Id}' points at an unknown page '{definition.PageId}'.");
        }
    }

    [TestMethod]
    public void SettingIdsAreUnique()
    {
        var ids = SettingsCatalog.All.Select(definition => definition.Id).ToArray();

        Assert.HasCount(ids.Length, ids.Distinct(StringComparer.Ordinal).ToArray(), "Setting ids must be unique.");
    }

    [TestMethod]
    public void ChoiceSettingsProvideChoices()
    {
        foreach (var definition in SettingsCatalog.All.Where(item => item.Kind == SettingKind.Choice))
        {
            Assert.IsNotEmpty(definition.Choices, $"Choice setting '{definition.Id}' has no choices.");
        }
    }

    [TestMethod]
    public void RangeSettingsExposeASafeRange()
    {
        foreach (var definition in SettingsCatalog.All.Where(item => item.Kind == SettingKind.Range))
        {
            Assert.IsGreaterThan(definition.Minimum, definition.Maximum, $"Range setting '{definition.Id}' has an empty range.");
            Assert.IsGreaterThan(0, definition.Step, $"Range setting '{definition.Id}' has no step.");
        }
    }

    [TestMethod]
    public void TransparencySettingsLiveOnTheTransparencyPage()
    {
        var page = SettingsCatalog.ForPage(SettingsCatalog.TransparencyPageId).ToArray();

        var toggle = page.Single(item => item.Id == "transparencyEnabled");
        Assert.AreEqual(SettingKind.Toggle, toggle.Kind);
        Assert.IsTrue((bool)toggle.Read(UserSettings.CreateDefault())!);

        var topBar = page.Single(item => item.Id == "topBarTransparency");
        Assert.AreEqual(SettingKind.Range, topBar.Kind);
        Assert.AreEqual(0.0, topBar.Minimum);
        Assert.AreEqual(UserSettings.MaxTransparency, topBar.Maximum);
        Assert.AreEqual("%", topBar.Unit);
        Assert.AreEqual("transparencyEnabled", topBar.IsEnabledBy);
        Assert.AreEqual(
            (double)UserSettings.DefaultTopBarTransparency,
            (double)topBar.Read(UserSettings.CreateDefault())!);

        var dock = page.Single(item => item.Id == "dockTransparency");
        Assert.AreEqual(SettingKind.Range, dock.Kind);
        Assert.AreEqual(0.0, dock.Minimum);
        Assert.AreEqual(UserSettings.MaxTransparency, dock.Maximum);
        Assert.AreEqual("%", dock.Unit);
        Assert.AreEqual("transparencyEnabled", dock.IsEnabledBy);
        Assert.AreEqual(
            (double)UserSettings.DefaultDockTransparency,
            (double)dock.Read(UserSettings.CreateDefault())!);

        var startMenu = page.Single(item => item.Id == "startMenuTransparency");
        Assert.AreEqual(SettingKind.Range, startMenu.Kind);
        Assert.AreEqual(0.0, startMenu.Minimum);
        Assert.AreEqual(UserSettings.MaxTransparency, startMenu.Maximum);
        Assert.AreEqual("%", startMenu.Unit);
        Assert.AreEqual("transparencyEnabled", startMenu.IsEnabledBy);
        Assert.AreEqual(
            (double)UserSettings.DefaultStartMenuTransparency,
            (double)startMenu.Read(UserSettings.CreateDefault())!);
    }

    [TestMethod]
    public void TransparencySettingsWriteIntoSettings()
    {
        var topBar = SettingsCatalog.All.Single(item => item.Id == "topBarTransparency");
        var dock = SettingsCatalog.All.Single(item => item.Id == "dockTransparency");
        var startMenu = SettingsCatalog.All.Single(item => item.Id == "startMenuTransparency");
        var toggle = SettingsCatalog.All.Single(item => item.Id == "transparencyEnabled");

        var written = topBar.Write(UserSettings.CreateDefault(), 12.0);
        written = dock.Write(written, 34.0);
        written = startMenu.Write(written, 45.0);
        written = toggle.Write(written, false);

        Assert.AreEqual(12, written.TopBarTransparency);
        Assert.AreEqual(34, written.DockTransparency);
        Assert.AreEqual(45, written.StartMenuTransparency);
        Assert.IsFalse(written.TransparencyEnabled);
        Assert.AreEqual(12.0, (double)topBar.Read(written)!);
        Assert.AreEqual(34.0, (double)dock.Read(written)!);
        Assert.AreEqual(45.0, (double)startMenu.Read(written)!);
    }

    [TestMethod]
    public void MatteTogglesFollowTheirSlidersAndRemainIndependent()
    {
        var ids = new[] { "topBar", "dock", "startMenu" };
        var settings = new UserSettings(topBarTransparency: 90, dockTransparency: 65, startMenuTransparency: 25);
        var page = SettingsCatalog.ForPage(SettingsCatalog.TransparencyPageId).ToArray();
        foreach (var id in ids)
        {
            var slider = Array.FindIndex(page, setting => setting.Id == id + "Transparency");
            var toggle = page[slider + 1];
            Assert.AreEqual(id + "Matte", toggle.Id);
            Assert.AreEqual("Матовость", toggle.Title);
            Assert.AreEqual(SettingKind.Toggle, toggle.Kind);
            Assert.AreEqual("transparencyEnabled", toggle.IsEnabledBy);
            Assert.IsTrue((bool)toggle.Read(settings)!);

            var edited = toggle.Write(settings, false);
            foreach (var other in ids)
                Assert.AreEqual(other != id, (bool)page.Single(s => s.Id == other + "Matte").Read(edited)!);
            Assert.AreEqual(90, edited.TopBarTransparency);
            Assert.AreEqual(65, edited.DockTransparency);
            Assert.AreEqual(25, edited.StartMenuTransparency);
        }
    }

    [TestMethod]
    public void MattePreservesTheSliderRangeButDensifiesTheGlass()
    {
        for (var level = 0; level <= UserSettings.MaxTransparency; level++)
        {
            var clear = GlazeShell.Core.Theming.GlazePalette.PanelGlassAlphaFor(level, false);
            var matte = GlazeShell.Core.Theming.GlazePalette.PanelGlassAlphaFor(level, true);
            Assert.AreEqual(GlazeShell.Core.Theming.GlazePalette.GlassAlphaFor(level), clear);
            if (level == 0) Assert.AreEqual(byte.MaxValue, matte);
            else Assert.IsGreaterThan(clear, matte);
            if (level > 0) Assert.IsLessThan(
                GlazeShell.Core.Theming.GlazePalette.PanelGlassAlphaFor(level - 1, true), matte);
        }
    }

    [TestMethod]
    public void TransparencySettingsAreFoundBySearch()
    {
        Assert.IsTrue(
            SettingsCatalog.Search("прозрачность").Any(definition => definition.Id == "topBarTransparency"));
        Assert.IsTrue(
            SettingsCatalog.Search("стекло").Any(definition => definition.Id == "dockTransparency"));
        Assert.IsTrue(
            SettingsCatalog.Search("transparency").Any(definition => definition.Id == "transparencyEnabled"));
        Assert.IsTrue(
            SettingsCatalog.Search("меню").Any(definition => definition.Id == "startMenuTransparency"));
    }

    [TestMethod]
    public void DeviceRowLimitLivesOnTheTopBarPage()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "topBarDeviceRowLimit");

        Assert.AreEqual(SettingsCatalog.TopBarPageId, definition.PageId);
        Assert.AreEqual(SettingKind.Range, definition.Kind);
        Assert.AreEqual((double)UserSettings.MinTopBarDeviceRowLimit, definition.Minimum);
        Assert.AreEqual((double)UserSettings.MaxTopBarDeviceRowLimit, definition.Maximum);
        Assert.AreEqual(1.0, definition.Step);
        Assert.AreEqual(
            (double)UserSettings.DefaultTopBarDeviceRowLimit,
            (double)definition.Read(UserSettings.CreateDefault())!);

        var written = definition.Write(UserSettings.CreateDefault(), 5.0);

        Assert.AreEqual(5, written.TopBarDeviceRowLimit);
        Assert.AreEqual(5.0, (double)definition.Read(written)!);
    }

    [TestMethod]
    public void DeviceRowLimitIsFoundBySearch()
    {
        Assert.IsTrue(
            SettingsCatalog.Search("устройства").Any(definition => definition.Id == "topBarDeviceRowLimit"));
        Assert.IsTrue(
            SettingsCatalog.Search("батарея").Any(definition => definition.Id == "topBarDeviceRowLimit"));
    }

    [TestMethod]
    public void EmptyQueryReturnsEverySetting()
    {
        Assert.HasCount(SettingsCatalog.All.Count, SettingsCatalog.Search("   "));
    }

    [TestMethod]
    public void SearchMatchesTitleAndKeywordsCaseInsensitively()
    {
        var byTitle = SettingsCatalog.Search("DOCK");
        var byKeyword = SettingsCatalog.Search("taskbar");

        Assert.Contains(
            SettingsCatalog.All.First(definition => definition.Id == "dockEnabled"),
            byTitle,
            "Search must match the page title case-insensitively.");
        Assert.IsTrue(
            byKeyword.Any(definition => definition.Id == "dockEnabled"),
            "Search must match English keywords such as 'taskbar'.");
    }

    [TestMethod]
    public void SearchForUnknownTextReturnsNothing()
    {
        Assert.IsEmpty(SettingsCatalog.Search("нет-такой-настройки-xyz"));
    }

    [TestMethod]
    public void ForPageReturnsOnlyThatPageSettings()
    {
        var dockSettings = SettingsCatalog.ForPage(SettingsCatalog.DockPageId);

        Assert.IsNotEmpty(dockSettings, "The dock page must expose settings in the base slice.");
        Assert.IsTrue(
            dockSettings.All(definition => definition.PageId == SettingsCatalog.DockPageId),
            "ForPage must not leak settings from other pages.");
        Assert.IsEmpty(SettingsCatalog.ForPage("no-such-page"));
    }

    [TestMethod]
    public void ResetRestoresDefaultsForThePageOnly()
    {
        var changed = UserSettingsEditor.With(
            UserSettings.CreateDefault(),
            dockEnabled: false,
            topBarEnabled: false,
            themeMode: ThemeMode.Dark);

        var reset = SettingsCatalog.Reset(changed, SettingsCatalog.DockPageId);

        Assert.IsTrue(reset.DockEnabled, "Reset must restore the dock default.");
        Assert.IsFalse(reset.TopBarEnabled, "Reset must not touch settings of other pages.");
        Assert.AreEqual(ThemeMode.Dark, reset.ThemeMode, "Reset must not touch settings of other pages.");
    }

    [TestMethod]
    public void WriteRoundTripsEverySettingToItsDefault()
    {
        // Каждая настройка должна уметь прочитать значение по умолчанию и записать его
        // обратно без исключений и потери остальных полей.
        var defaults = UserSettings.CreateDefault();

        foreach (var definition in SettingsCatalog.All)
        {
            var value = definition.Read(defaults);

            Assert.IsNotNull(value, $"Setting '{definition.Id}' must read a non-null default value.");

            var written = definition.Write(defaults, value);

            Assert.IsNotNull(written, $"Setting '{definition.Id}' must write a settings copy.");
        }
    }

    [TestMethod]
    public void AccessibilityPageExistsInTheSidebar()
    {
        var page = SettingsCatalog.Pages.Single(item => item.Id == SettingsCatalog.AccessibilityPageId);

        Assert.AreEqual("Доступность", page.Title);
        Assert.AreEqual("Система", page.Section);
    }

    [TestMethod]
    public void AccessibilityPageExposesBothToggles()
    {
        var settings = SettingsCatalog.ForPage(SettingsCatalog.AccessibilityPageId);

        var reduceMotion = settings.Single(definition => definition.Id == "reduceMotion");
        var highContrast = settings.Single(definition => definition.Id == "highContrast");

        Assert.AreEqual(SettingKind.Toggle, reduceMotion.Kind);
        Assert.AreEqual(SettingKind.Toggle, highContrast.Kind);
    }

    [TestMethod]
    public void AccessibilityTogglesWriteIntoSettings()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "reduceMotion");

        var written = definition.Write(UserSettings.CreateDefault(), true);

        Assert.IsTrue(written.ReduceMotion);
        Assert.IsTrue((bool)definition.Read(written)!);
    }

    [TestMethod]
    public void HighContrastToggleWritesIntoSettings()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "highContrast");

        var written = definition.Write(UserSettings.CreateDefault(), true);

        Assert.IsTrue(written.HighContrast);
        Assert.IsTrue((bool)definition.Read(written)!);
    }

    [TestMethod]
    public void ResetRestoresAccessibilityDefaults()
    {
        var changed = UserSettingsEditor.With(
            UserSettings.CreateDefault(),
            reduceMotion: true,
            highContrast: true);

        var reset = SettingsCatalog.Reset(changed, SettingsCatalog.AccessibilityPageId);

        Assert.IsFalse(reset.ReduceMotion);
        Assert.IsFalse(reset.HighContrast);
    }

    [TestMethod]
    public void AccessibilitySettingsAreFoundBySearch()
    {
        var byTitle = SettingsCatalog.Search("контраст");
        var byKeyword = SettingsCatalog.Search("motion");

        Assert.IsTrue(byTitle.Any(definition => definition.Id == "highContrast"));
        Assert.IsTrue(byKeyword.Any(definition => definition.Id == "reduceMotion"));
    }

    [TestMethod]
    public void RecoveryPageExistsInTheSidebar()
    {
        var page = SettingsCatalog.Pages.Single(item => item.Id == SettingsCatalog.RecoveryPageId);

        Assert.AreEqual("Восстановление", page.Title);
        Assert.AreEqual("Система", page.Section);
    }

    [TestMethod]
    public void RecoveryPageExposesHotkeyAndSafeMode()
    {
        var settings = SettingsCatalog.ForPage(SettingsCatalog.RecoveryPageId);

        var hotkey = settings.Single(definition => definition.Id == "recoveryHotkeyEnabled");
        var combination = settings.Single(definition => definition.Id == "recoveryHotkeyId");
        var safeMode = settings.Single(definition => definition.Id == "safeModeEnabled");

        Assert.AreEqual(SettingKind.Toggle, hotkey.Kind);
        Assert.AreEqual(SettingKind.Choice, combination.Kind);
        Assert.AreEqual(SettingKind.Toggle, safeMode.Kind);
    }

    [TestMethod]
    public void RecoveryHotkeyChoicesAreRareCombinations()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "recoveryHotkeyId");

        Assert.IsNotEmpty(definition.Choices);

        foreach (var choice in definition.Choices)
        {
            Assert.IsTrue(
                RecoveryHotkey.TryParse(choice.Value, out _),
                $"The choice '{choice.Value}' must be a supported recovery hotkey.");
        }
    }

    [TestMethod]
    public void RecoverySettingsWriteIntoSettings()
    {
        var hotkey = SettingsCatalog.All.Single(item => item.Id == "recoveryHotkeyEnabled");
        var safeMode = SettingsCatalog.All.Single(item => item.Id == "safeModeEnabled");

        var written = safeMode.Write(hotkey.Write(UserSettings.CreateDefault(), false), true);

        Assert.IsFalse(written.RecoveryHotkeyEnabled);
        Assert.IsTrue(written.SafeModeEnabled);
    }

    [TestMethod]
    public void ResetRestoresRecoveryDefaults()
    {
        var changed = UserSettingsEditor.With(
            UserSettings.CreateDefault(),
            recoveryHotkeyEnabled: false,
            safeModeEnabled: true);

        var reset = SettingsCatalog.Reset(changed, SettingsCatalog.RecoveryPageId);

        Assert.IsTrue(reset.RecoveryHotkeyEnabled);
        Assert.IsFalse(reset.SafeModeEnabled);
    }

    [TestMethod]
    public void RecoverySettingsAreFoundBySearch()
    {
        var byTitle = SettingsCatalog.Search("восстановление");
        var byKeyword = SettingsCatalog.Search("safe mode");

        Assert.IsTrue(byTitle.Any(definition => definition.Id == "recoveryHotkeyEnabled"));
        Assert.IsTrue(byKeyword.Any(definition => definition.Id == "safeModeEnabled"));
    }

    [TestMethod]
    public void MonochromeDockIconsAreOptInAndSurviveOtherEdits()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "dockMonochromeIcons");
        Assert.IsFalse(UserSettings.CreateDefault().DockMonochromeIcons);
        var enabled = definition.Write(UserSettings.CreateDefault(), true);
        Assert.IsTrue(UserSettingsEditor.With(enabled, dockEnabled: false).DockMonochromeIcons);
        Assert.IsFalse(definition.Write(enabled, false).DockMonochromeIcons);
    }

    [TestMethod]
    public void BaseColorSettingWritesIntoSettings()
    {
        var definition = SettingsCatalog.All.Single(item => item.Id == "baseColorId");

        Assert.AreEqual(SettingsCatalog.AppearancePageId, definition.PageId);
        Assert.IsGreaterThan(1, definition.Choices.Count, "The base color needs the accent swatches.");

        var written = definition.Write(UserSettings.CreateDefault(), "mint");
        Assert.AreEqual("mint", written.BaseColorId);

        var cleared = definition.Write(written, string.Empty);
        Assert.IsNull(cleared.BaseColorId);
    }

    [TestMethod]
    public void BaseColorAndAccentAreIndependent()
    {
        var settings = UserSettingsEditor.With(
            UserSettings.CreateDefault(),
            accentId: "cobalt",
            baseColorId: "mint");

        Assert.AreEqual("cobalt", settings.AccentId);
        Assert.AreEqual("mint", settings.BaseColorId);
    }

    [TestMethod]
    public void WindowsPageExistsInTheSidebar()
    {
        var page = SettingsCatalog.Pages.Single(item => item.Id == SettingsCatalog.WindowsPageId);

        Assert.AreEqual("Оформление Windows", page.Title);
        Assert.AreEqual("Система", page.Section);
    }

    [TestMethod]
    public void WindowsPageExposesSystemAppearanceAndWallpaper()
    {
        var settings = SettingsCatalog.ForPage(SettingsCatalog.WindowsPageId);

        var appearance = settings.Single(definition => definition.Id == "systemAppearanceEnabled");
        var wallpaper = settings.Single(definition => definition.Id == "glazeWallpaperEnabled");
        var desktopLayer = settings.Single(definition => definition.Id == "glazeDesktopLayerEnabled");

        Assert.AreEqual(SettingKind.Toggle, appearance.Kind);
        Assert.AreEqual(SettingKind.Toggle, wallpaper.Kind);
        Assert.AreEqual(SettingKind.Toggle, desktopLayer.Kind);

        var defaults = UserSettings.CreateDefault();
        Assert.IsTrue((bool)appearance.Read(defaults)!);
        Assert.IsFalse((bool)wallpaper.Read(defaults)!);
        Assert.IsFalse((bool)desktopLayer.Read(defaults)!);
    }

    [TestMethod]
    public void DesktopLayerToggleWritesIntoSettingsAndResets()
    {
        var desktopLayer = SettingsCatalog.All.Single(item => item.Id == "glazeDesktopLayerEnabled");

        var written = desktopLayer.Write(UserSettings.CreateDefault(), true);
        Assert.IsTrue(written.GlazeDesktopLayerEnabled);

        var reset = SettingsCatalog.Reset(written, SettingsCatalog.WindowsPageId);
        Assert.IsFalse(reset.GlazeDesktopLayerEnabled);
    }

    [TestMethod]
    public void WindowsTogglesWriteIntoSettings()
    {
        var appearance = SettingsCatalog.All.Single(item => item.Id == "systemAppearanceEnabled");
        var wallpaper = SettingsCatalog.All.Single(item => item.Id == "glazeWallpaperEnabled");

        var written = wallpaper.Write(appearance.Write(UserSettings.CreateDefault(), false), true);

        Assert.IsFalse(written.SystemAppearanceEnabled);
        Assert.IsTrue(written.GlazeWallpaperEnabled);
    }

    [TestMethod]
    public void ResetRestoresWindowsDefaults()
    {
        var changed = UserSettingsEditor.With(
            UserSettings.CreateDefault(),
            systemAppearanceEnabled: false,
            glazeWallpaperEnabled: true);

        var reset = SettingsCatalog.Reset(changed, SettingsCatalog.WindowsPageId);

        Assert.IsTrue(reset.SystemAppearanceEnabled);
        Assert.IsFalse(reset.GlazeWallpaperEnabled);
    }

    [TestMethod]
    public void WindowsSettingsAreFoundBySearch()
    {
        Assert.IsTrue(
            SettingsCatalog.Search("рабочий стол").Any(definition => definition.Id == "glazeWallpaperEnabled"));
        Assert.IsTrue(
            SettingsCatalog.Search("accent").Any(definition => definition.Id == "systemAppearanceEnabled"));
    }
}
