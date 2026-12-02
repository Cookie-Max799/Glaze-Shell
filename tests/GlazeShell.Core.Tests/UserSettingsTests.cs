using GlazeShell.Core.Models;
using GlazeShell.Core.Recovery;
using GlazeShell.Core.Settings;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class UserSettingsTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ResumingGlazeShowsPanelsWhenBothWereTurnedOff(bool safeMode)
    {
        var source = new UserSettings(
            topBarEnabled: false, dockEnabled: false, dockReplacesTaskbar: false,
            safeModeEnabled: safeMode, altTabSwitcherEnabled: false, glazeDesktopLayerEnabled: true);

        var resumed = UserSettingsEditor.ResumeGlazeUi(source);

        Assert.IsTrue(resumed.TopBarEnabled);
        Assert.IsTrue(resumed.DockEnabled);
        Assert.IsFalse(resumed.SafeModeEnabled);
        Assert.IsFalse(resumed.DockReplacesTaskbar);
        Assert.IsFalse(resumed.AltTabSwitcherEnabled);
        Assert.IsTrue(resumed.GlazeDesktopLayerEnabled);
    }

    [TestMethod]
    public void ResumingGlazePreservesAnExistingSinglePanelConfiguration()
    {
        var source = new UserSettings(topBarEnabled: true, dockEnabled: false, safeModeEnabled: true);

        var resumed = UserSettingsEditor.ResumeGlazeUi(source);

        Assert.IsTrue(resumed.TopBarEnabled);
        Assert.IsFalse(resumed.DockEnabled);
        Assert.IsFalse(resumed.SafeModeEnabled);
    }

    [TestMethod]
    public void DefaultSettingsHaveNoMonitorNames()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsEmpty(settings.MonitorNames);
    }

    [TestMethod]
    public void MonitorNamesAreTrimmedAndMergedCaseInsensitively()
    {
        var settings = new UserSettings(monitorNames: new Dictionary<string, string>
        {
            ["  MON-1  "] = "  Left  ",
            ["mon-1"] = "Right",
            ["MON-2"] = "   ",
            ["   "] = "Ignored"
        });

        Assert.HasCount(1, settings.MonitorNames);
        Assert.AreEqual("Right", settings.MonitorNames["MON-1"]);
    }

    [TestMethod]
    public void EmptyMonitorNamesNormalizeToEmptyMap()
    {
        var fromNull = new UserSettings(monitorNames: null);
        var fromEmpty = new UserSettings(monitorNames: new Dictionary<string, string>());
        var fromBlank = new UserSettings(monitorNames: new Dictionary<string, string> { [" "] = " " });

        Assert.IsEmpty(fromNull.MonitorNames);
        Assert.IsEmpty(fromEmpty.MonitorNames);
        Assert.IsEmpty(fromBlank.MonitorNames);
    }

    [TestMethod]
    public void DefaultThemeModeIsSystemAndAccentIsNull()
    {
        var settings = UserSettings.CreateDefault();

        Assert.AreEqual(ThemeMode.System, settings.ThemeMode);
        Assert.IsNull(settings.AccentId);
    }

    [TestMethod]
    public void AccentIsTrimmedAndKept()
    {
        var settings = new UserSettings(accentId: "  cobalt  ");

        Assert.AreEqual("cobalt", settings.AccentId);
    }

    [TestMethod]
    public void UnknownAccentIsRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new UserSettings(accentId: "neon"));
    }

    [TestMethod]
    public void ThemeModeIsKept()
    {
        var settings = new UserSettings(themeMode: ThemeMode.Light);

        Assert.AreEqual(ThemeMode.Light, settings.ThemeMode);
    }

    [TestMethod]
    public void DefaultTopBarIsEnabled()
    {
        Assert.IsTrue(UserSettings.CreateDefault().TopBarEnabled);
    }

    [TestMethod]
    public void TopBarCanBeDisabled()
    {
        var settings = new UserSettings(topBarEnabled: false);

        Assert.IsFalse(settings.TopBarEnabled);
    }

    [TestMethod]
    public void DefaultDeviceRowLimitFitsTheTopBar()
    {
        Assert.AreEqual(
            UserSettings.DefaultTopBarDeviceRowLimit,
            UserSettings.CreateDefault().TopBarDeviceRowLimit);
    }

    [TestMethod]
    public void DeviceRowLimitIsClampedToASafeRange()
    {
        Assert.AreEqual(
            UserSettings.MinTopBarDeviceRowLimit,
            new UserSettings(topBarDeviceRowLimit: -5).TopBarDeviceRowLimit);
        Assert.AreEqual(
            UserSettings.MaxTopBarDeviceRowLimit,
            new UserSettings(topBarDeviceRowLimit: 99).TopBarDeviceRowLimit);
        Assert.AreEqual(4, new UserSettings(topBarDeviceRowLimit: 4).TopBarDeviceRowLimit);
    }

    [TestMethod]
    public void DefaultDockIsEnabledWithNoPins()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsTrue(settings.DockEnabled);
        Assert.IsEmpty(settings.DockPinnedApps);
    }

    [TestMethod]
    public void DockCanBeDisabled()
    {
        var settings = new UserSettings(dockEnabled: false);

        Assert.IsFalse(settings.DockEnabled);
    }

    [TestMethod]
    public void DefaultDockReplacesTaskbar()
    {
        Assert.IsTrue(UserSettings.CreateDefault().DockReplacesTaskbar);
    }

    [TestMethod]
    public void TaskbarReplacementCanBeDisabled()
    {
        var settings = new UserSettings(dockReplacesTaskbar: false);

        Assert.IsFalse(settings.DockReplacesTaskbar);
    }

    [TestMethod]
    public void DockPinsAreTrimmedDeduplicatedAndOrdered()
    {
        var settings = new UserSettings(dockPinnedApps: ["  app-1  ", "app-1", "APP-2", "  ", "", "app-3"]);

        Assert.HasCount(3, settings.DockPinnedApps);
        Assert.AreEqual("app-1", settings.DockPinnedApps[0]);
        Assert.AreEqual("APP-2", settings.DockPinnedApps[1]);
        Assert.AreEqual("app-3", settings.DockPinnedApps[2]);
    }

    [TestMethod]
    public void DockPinsAreCappedAtTheLimit()
    {
        var pins = Enumerable.Range(0, UserSettings.MaxDockPinnedApps + 10).Select(index => $"app-{index}").ToList();

        var settings = new UserSettings(dockPinnedApps: pins);

        Assert.HasCount(UserSettings.MaxDockPinnedApps, settings.DockPinnedApps);
    }

    [TestMethod]
    public void EmptyDockPinsNormalizeToEmptyList()
    {
        Assert.IsEmpty(new UserSettings(dockPinnedApps: null).DockPinnedApps);
        Assert.IsEmpty(new UserSettings(dockPinnedApps: []).DockPinnedApps);
        Assert.IsEmpty(new UserSettings(dockPinnedApps: ["  "]).DockPinnedApps);
    }

    [TestMethod]
    public void DefaultExplorerHasNoFavoritesAndIconsView()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsEmpty(settings.ExplorerFavorites);
        Assert.AreEqual(ExplorerViewMode.Icons, settings.ExplorerViewMode);
    }

    [TestMethod]
    public void ExplorerFavoritesAreTrimmedDeduplicatedAndOrdered()
    {
        var settings = new UserSettings(explorerFavorites:
            ["  C:\\Work  ", "C:\\Work", "c:\\work", "C:\\Notes\\", ""]);

        Assert.HasCount(2, settings.ExplorerFavorites);
        Assert.AreEqual("C:\\Work", settings.ExplorerFavorites[0]);
        Assert.AreEqual("C:\\Notes", settings.ExplorerFavorites[1]);
    }

    [TestMethod]
    public void ExplorerFavoritesAreCappedAtTheLimit()
    {
        var favorites = Enumerable.Range(0, UserSettings.MaxExplorerFavorites + 10)
            .Select(index => $"C:\\Folders\\{index}")
            .ToList();

        var settings = new UserSettings(explorerFavorites: favorites);

        Assert.HasCount(UserSettings.MaxExplorerFavorites, settings.ExplorerFavorites);
    }

    [TestMethod]
    public void EmptyExplorerFavoritesNormalizeToEmptyList()
    {
        Assert.IsEmpty(new UserSettings(explorerFavorites: null).ExplorerFavorites);
        Assert.IsEmpty(new UserSettings(explorerFavorites: []).ExplorerFavorites);
        Assert.IsEmpty(new UserSettings(explorerFavorites: ["   "]).ExplorerFavorites);
    }

    [TestMethod]
    public void ExplorerViewModeIsKept()
    {
        var settings = new UserSettings(explorerViewMode: ExplorerViewMode.List);

        Assert.AreEqual(ExplorerViewMode.List, settings.ExplorerViewMode);
    }

    [TestMethod]
    public void UnknownExplorerViewModeIsRejected()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new UserSettings(explorerViewMode: (ExplorerViewMode)42));
    }

    [TestMethod]
    public void AccessibilityIsOffByDefault()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsFalse(settings.ReduceMotion);
        Assert.IsFalse(settings.HighContrast);
    }

    [TestMethod]
    public void AccessibilityPreferencesAreKept()
    {
        var settings = new UserSettings(reduceMotion: true, highContrast: true);

        Assert.IsTrue(settings.ReduceMotion);
        Assert.IsTrue(settings.HighContrast);
    }

    [TestMethod]
    public void EditorKeepsOtherSettingsWhenAccessibilityChanges()
    {
        var source = new UserSettings(themeMode: ThemeMode.Dark, dockEnabled: false);

        var updated = UserSettingsEditor.With(source, reduceMotion: true);
        var contrasted = UserSettingsEditor.With(updated, highContrast: true);

        Assert.IsTrue(contrasted.ReduceMotion);
        Assert.IsTrue(contrasted.HighContrast);
        Assert.AreEqual(ThemeMode.Dark, contrasted.ThemeMode);
        Assert.IsFalse(contrasted.DockEnabled);
    }

    [TestMethod]
    public void EditorKeepsAccessibilityWhenOtherSettingsChange()
    {
        var source = new UserSettings(reduceMotion: true, highContrast: true);

        var updated = UserSettingsEditor.With(source, themeMode: ThemeMode.Light);

        Assert.IsTrue(updated.ReduceMotion);
        Assert.IsTrue(updated.HighContrast);
    }

    [TestMethod]
    public void TransparencyIsEnabledByDefaultWithModerateSliders()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsTrue(settings.TransparencyEnabled);
        Assert.AreEqual(UserSettings.DefaultTopBarTransparency, settings.TopBarTransparency);
        Assert.AreEqual(UserSettings.DefaultDockTransparency, settings.DockTransparency);
        Assert.AreEqual(UserSettings.DefaultStartMenuTransparency, settings.StartMenuTransparency);
        Assert.IsGreaterThan(0, UserSettings.DefaultTopBarTransparency);
        Assert.IsGreaterThan(0, UserSettings.DefaultDockTransparency);
        Assert.IsGreaterThan(0, UserSettings.DefaultStartMenuTransparency);
        Assert.IsLessThan(UserSettings.MaxTransparency, UserSettings.DefaultTopBarTransparency);
        Assert.IsLessThan(UserSettings.MaxTransparency, UserSettings.DefaultDockTransparency);
        Assert.IsLessThan(UserSettings.MaxTransparency, UserSettings.DefaultStartMenuTransparency);
    }

    [TestMethod]
    public void TransparencyIsClampedToTheAllowedRange()
    {
        var settings = new UserSettings(topBarTransparency: 500, dockTransparency: -1, startMenuTransparency: 500);

        Assert.AreEqual(UserSettings.MaxTransparency, settings.TopBarTransparency);
        Assert.AreEqual(0, settings.DockTransparency);
        Assert.AreEqual(UserSettings.MaxTransparency, settings.StartMenuTransparency);
        Assert.AreEqual(20, new UserSettings(topBarTransparency: 20).TopBarTransparency);
        Assert.AreEqual(20, new UserSettings(dockTransparency: 20).DockTransparency);
        Assert.AreEqual(20, new UserSettings(startMenuTransparency: 20).StartMenuTransparency);
    }

    [TestMethod]
    public void EditorKeepsTransparencyWhenOtherSettingsChange()
    {
        var source = new UserSettings(
            topBarTransparency: 30,
            dockTransparency: 50,
            transparencyEnabled: false,
            startMenuTransparency: 40);

        var updated = UserSettingsEditor.With(source, themeMode: ThemeMode.Dark);

        Assert.AreEqual(30, updated.TopBarTransparency);
        Assert.AreEqual(50, updated.DockTransparency);
        Assert.AreEqual(40, updated.StartMenuTransparency);
        Assert.IsFalse(updated.TransparencyEnabled);
    }

    [TestMethod]
    public void EditorChangesTransparencyWithoutLosingSettings()
    {
        var source = new UserSettings(themeMode: ThemeMode.Dark, accentId: "rose", highContrast: true);

        var updated = UserSettingsEditor.With(
            source,
            transparencyEnabled: false,
            topBarTransparency: 10,
            dockTransparency: 60,
            startMenuTransparency: 35);

        Assert.IsFalse(updated.TransparencyEnabled);
        Assert.AreEqual(10, updated.TopBarTransparency);
        Assert.AreEqual(60, updated.DockTransparency);
        Assert.AreEqual(35, updated.StartMenuTransparency);
        Assert.AreEqual(ThemeMode.Dark, updated.ThemeMode);
        Assert.AreEqual("rose", updated.AccentId);
        Assert.IsTrue(updated.HighContrast);
    }

    [TestMethod]
    public void RecoveryHotkeyIsEnabledByDefault()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsTrue(settings.RecoveryHotkeyEnabled);
        Assert.AreEqual(RecoveryHotkey.Default.Id, settings.RecoveryHotkeyId);
    }

    [TestMethod]
    public void SafeModeIsOffByDefault()
    {
        Assert.IsFalse(UserSettings.CreateDefault().SafeModeEnabled);
    }

    [TestMethod]
    public void UnknownRecoveryHotkeyFallsBackToTheDefault()
    {
        var settings = new UserSettings(recoveryHotkeyId: "Ctrl+K");

        Assert.AreEqual(RecoveryHotkey.Default.Id, settings.RecoveryHotkeyId);
    }

    [TestMethod]
    public void RecoveryHotkeyIsKept()
    {
        var settings = new UserSettings(recoveryHotkeyId: "Ctrl+Alt+Shift+F11");

        Assert.AreEqual("Ctrl+Alt+Shift+F11", settings.RecoveryHotkeyId);
    }

    [TestMethod]
    public void EditorKeepsOtherSettingsWhenRecoveryChanges()
    {
        var source = new UserSettings(themeMode: ThemeMode.Dark, dockEnabled: false);

        var updated = UserSettingsEditor.With(source, recoveryHotkeyEnabled: false, safeModeEnabled: true);

        Assert.IsFalse(updated.RecoveryHotkeyEnabled);
        Assert.IsTrue(updated.SafeModeEnabled);
        Assert.AreEqual(ThemeMode.Dark, updated.ThemeMode);
        Assert.IsFalse(updated.DockEnabled);
    }

    [TestMethod]
    public void SwitcherDefaultsAreEnabledWithShortDelay()
    {
        var settings = UserSettings.CreateDefault();

        Assert.IsTrue(settings.AltTabSwitcherEnabled);
        Assert.AreEqual(UserSettings.DefaultAltTabPanelDelayMs, settings.AltTabPanelDelayMs);
        Assert.IsFalse(settings.AltTabRestoreMinimized);
    }

    [TestMethod]
    public void SwitcherDelayIsClampedToTheAllowedRange()
    {
        var negative = new UserSettings(altTabPanelDelayMs: -40);
        var tooLong = new UserSettings(altTabPanelDelayMs: 9999);
        var inside = new UserSettings(altTabPanelDelayMs: 180);

        Assert.AreEqual(UserSettings.MinAltTabPanelDelayMs, negative.AltTabPanelDelayMs);
        Assert.AreEqual(UserSettings.MaxAltTabPanelDelayMs, tooLong.AltTabPanelDelayMs);
        Assert.AreEqual(180, inside.AltTabPanelDelayMs);
    }

    [TestMethod]
    public void EditorKeepsOtherSettingsWhenSwitcherChanges()
    {
        var source = new UserSettings(
            altTabSwitcherEnabled: true,
            altTabPanelDelayMs: 130,
            altTabRestoreMinimized: false,
            themeMode: ThemeMode.Dark);

        var updated = UserSettingsEditor.With(
            source,
            altTabSwitcherEnabled: false,
            altTabPanelDelayMs: 200,
            altTabRestoreMinimized: true);

        Assert.IsFalse(updated.AltTabSwitcherEnabled);
        Assert.AreEqual(200, updated.AltTabPanelDelayMs);
        Assert.IsTrue(updated.AltTabRestoreMinimized);
        Assert.AreEqual(ThemeMode.Dark, updated.ThemeMode);
    }
}
