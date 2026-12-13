using System.Globalization;
using GlazeShell.Core.Models;
using GlazeShell.Core.Recovery;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class SettingsDocumentMapperTests
{
    [TestMethod]
    public void MonochromeDockIconsRoundTrip()
    {
        var document = SettingsDocument.FromSettings(
            GlazeShell.Core.Settings.UserSettingsEditor.With(UserSettings.CreateDefault(), dockMonochromeIcons: true));
        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));
        Assert.IsNotNull(settings);
        Assert.IsTrue(settings.DockMonochromeIcons);
    }

    [TestMethod]
    public void MapsDefaultDocument()
    {
        var document = new SettingsDocument();

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out var diagnostics));

        Assert.IsEmpty(diagnostics);
        Assert.IsNotNull(settings);
        Assert.AreEqual(SettingsDocument.DefaultLanguage, settings.Language);
        Assert.IsTrue(settings.ShowDesktopOnStartup);
        Assert.IsTrue(settings.TopBarEnabled);
        Assert.IsTrue(settings.DockEnabled);
        Assert.AreEqual(UserSettings.DefaultDockSizePercent, settings.DockSizePercent);
        Assert.AreEqual(UserSettings.DefaultDockMaxWidthPercent, settings.DockMaxWidthPercent);
        Assert.IsTrue(settings.DockReplacesTaskbar);
        Assert.IsEmpty(settings.DockPinnedApps);
        Assert.IsEmpty(settings.MonitorNames);
    }

    [TestMethod]
    public void RejectsMissingDocument()
    {
        Assert.IsFalse(SettingsDocumentMapper.TryMap(null, out var settings, out var diagnostics));

        Assert.IsNull(settings);
        StringAssert.Contains(diagnostics.Single(), "missing");
    }

    [TestMethod]
    public void DefaultsLanguageWhenNull()
    {
        var document = new SettingsDocument { Language = null };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));
        Assert.AreEqual(SettingsDocument.DefaultLanguage, settings!.Language);
    }

    [TestMethod]
    public void RejectsInvalidLanguage()
    {
        var document = new SettingsDocument { Language = "  " };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "language");
    }

    [TestMethod]
    public void RejectsInvalidThemeIdentifier()
    {
        var document = new SettingsDocument { ActiveThemeId = "bad\ntheme" };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "theme identifier");
    }

    [TestMethod]
    public void MapsThemeModeAndAccent()
    {
        var document = new SettingsDocument { ThemeMode = "dark", AccentId = "mint" };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.AreEqual(ThemeMode.Dark, settings!.ThemeMode);
        Assert.AreEqual("mint", settings.AccentId);
    }

    [TestMethod]
    public void DefaultsThemeModeWhenNull()
    {
        var document = new SettingsDocument { ThemeMode = null, AccentId = null };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.AreEqual(ThemeMode.System, settings!.ThemeMode);
        Assert.IsNull(settings.AccentId);
    }

    [TestMethod]
    public void RejectsInvalidThemeMode()
    {
        var document = new SettingsDocument { ThemeMode = "sepia" };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "theme mode");
    }

    [TestMethod]
    public void RejectsInvalidAccent()
    {
        var document = new SettingsDocument { AccentId = "neon" };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "accent");
    }

    [TestMethod]
    public void RejectsTooManyMonitorNames()
    {
        var document = new SettingsDocument
        {
            MonitorNames = Enumerable.Range(0, PersistenceLimits.MaxMonitorNames + 1)
                .ToDictionary(static index => $"monitor-{index}", static index => $"Display {index}")
        };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(
            diagnostics.Single(),
            PersistenceLimits.MaxMonitorNames.ToString(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void RejectsInvalidMonitorIdentifier()
    {
        var document = new SettingsDocument
        {
            MonitorNames = new Dictionary<string, string> { ["  "] = "Display" }
        };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "monitor identifier");
    }

    [TestMethod]
    public void RejectsInvalidMonitorName()
    {
        var document = new SettingsDocument
        {
            MonitorNames = new Dictionary<string, string> { ["monitor-1"] = "\n" }
        };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "monitor name");
    }

    [TestMethod]
    public void MapsMonitorNames()
    {
        var document = new SettingsDocument
        {
            MonitorNames = new Dictionary<string, string> { ["monitor-1"] = "Left", ["monitor-2"] = "Right" }
        };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.HasCount(2, settings!.MonitorNames);
        Assert.AreEqual("Left", settings.MonitorNames["monitor-1"]);
    }

    [TestMethod]
    public void MapsDisabledTopBar()
    {
        var document = new SettingsDocument { TopBarEnabled = false };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsFalse(settings!.TopBarEnabled);
    }

    [TestMethod]
    public void MapsDisabledDock()
    {
        var document = new SettingsDocument { DockEnabled = false };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsFalse(settings!.DockEnabled);
    }

    [TestMethod]
    public void MapsDisabledTaskbarReplacement()
    {
        var document = new SettingsDocument { DockReplacesTaskbar = false };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsFalse(settings!.DockReplacesTaskbar);
    }

    [TestMethod]
    public void MapsDockPinsDeduplicatedInOrder()
    {
        var document = new SettingsDocument { DockPinnedApps = ["app-1", "APP-1", "app-2"] };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.HasCount(2, settings!.DockPinnedApps);
        Assert.AreEqual("app-1", settings.DockPinnedApps[0]);
        Assert.AreEqual("app-2", settings.DockPinnedApps[1]);
    }

    [TestMethod]
    public void RejectsInvalidDockPin()
    {
        var document = new SettingsDocument { DockPinnedApps = ["bad\npin"] };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "dock pinned application");
    }

    [TestMethod]
    public void RejectsTooManyDockPins()
    {
        var document = new SettingsDocument
        {
            DockPinnedApps = Enumerable.Range(0, UserSettings.MaxDockPinnedApps + 1)
                .Select(static index => $"app-{index}")
                .ToList()
        };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(
            diagnostics.Single(),
            UserSettings.MaxDockPinnedApps.ToString(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void FromSettingsMapsValues()
    {
        var settings = new UserSettings(
            startWithWindows: true,
            minimizeToTray: true,
            language: "de-DE",
            activeThemeId: "midnight",
            monitorNames: new Dictionary<string, string> { ["monitor-1"] = "Left" },
            themeMode: ThemeMode.Light,
            accentId: "rose",
            topBarEnabled: false,
            dockEnabled: false,
            dockPinnedApps: ["app-1", "app-2"],
            dockReplacesTaskbar: false);

        var document = SettingsDocument.FromSettings(settings);

        Assert.IsTrue(document.StartWithWindows);
        Assert.IsTrue(document.MinimizeToTray);
        Assert.AreEqual("de-DE", document.Language);
        Assert.AreEqual("midnight", document.ActiveThemeId);
        Assert.AreEqual("light", document.ThemeMode);
        Assert.AreEqual("rose", document.AccentId);
        Assert.IsFalse(document.TopBarEnabled);
        Assert.IsFalse(document.DockEnabled);
        Assert.IsFalse(document.DockReplacesTaskbar);
        Assert.HasCount(2, document.DockPinnedApps!);
        Assert.HasCount(1, document.MonitorNames!);
    }

    [TestMethod]
    public void FromSettingsOmitsEmptyDockPins()
    {
        var document = SettingsDocument.FromSettings(new UserSettings());

        Assert.IsNull(document.DockPinnedApps);
    }

    [TestMethod]
    public void FromSettingsRejectsNull()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => SettingsDocument.FromSettings(null!));
    }

    [TestMethod]
    public void MapsExplorerDefaults()
    {
        var document = new SettingsDocument();

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out var diagnostics));

        Assert.IsEmpty(diagnostics);
        Assert.IsNotNull(settings);
        Assert.IsEmpty(settings.ExplorerFavorites);
        Assert.AreEqual(ExplorerViewMode.Icons, settings.ExplorerViewMode);
    }

    [TestMethod]
    public void MapsExplorerViewModeAndFavorites()
    {
        var document = new SettingsDocument
        {
            ExplorerViewMode = "list",
            ExplorerFavorites = [" C:\\Work ", "C:\\Notes\\"]
        };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out var diagnostics));

        Assert.IsEmpty(diagnostics);
        Assert.IsNotNull(settings);
        Assert.AreEqual(ExplorerViewMode.List, settings.ExplorerViewMode);
        Assert.HasCount(2, settings.ExplorerFavorites);
        Assert.AreEqual("C:\\Work", settings.ExplorerFavorites[0]);
        Assert.AreEqual("C:\\Notes", settings.ExplorerFavorites[1]);
    }

    [TestMethod]
    public void MapsRecoveryDefaults()
    {
        var document = new SettingsDocument();

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsTrue(settings!.RecoveryHotkeyEnabled);
        Assert.IsFalse(settings.SafeModeEnabled);
        Assert.AreEqual(RecoveryHotkey.Default.Id, settings.RecoveryHotkeyId);
    }

    [TestMethod]
    public void MapsRecoverySettings()
    {
        var document = new SettingsDocument
        {
            RecoveryHotkeyEnabled = false,
            RecoveryHotkeyId = "Ctrl+Alt+Shift+F11",
            SafeModeEnabled = true,
        };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsFalse(settings!.RecoveryHotkeyEnabled);
        Assert.AreEqual("Ctrl+Alt+Shift+F11", settings.RecoveryHotkeyId);
        Assert.IsTrue(settings.SafeModeEnabled);
    }

    [TestMethod]
    public void UnknownRecoveryHotkeyFallsBackToTheDefault()
    {
        var document = new SettingsDocument { RecoveryHotkeyId = "Ctrl+K" };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.AreEqual(RecoveryHotkey.Default.Id, settings!.RecoveryHotkeyId);
    }

    [TestMethod]
    public void FromSettingsMapsRecoveryValues()
    {
        var settings = new UserSettings(
            recoveryHotkeyEnabled: false,
            recoveryHotkeyId: "Ctrl+Alt+Shift+F10",
            safeModeEnabled: true);

        var document = SettingsDocument.FromSettings(settings);

        Assert.IsFalse(document.RecoveryHotkeyEnabled);
        Assert.AreEqual("Ctrl+Alt+Shift+F10", document.RecoveryHotkeyId);
        Assert.IsTrue(document.SafeModeEnabled);
    }

    [TestMethod]
    public void RejectsInvalidExplorerViewMode()
    {
        var document = new SettingsDocument { ExplorerViewMode = "gallery" };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "Explorer view mode");
    }

    [TestMethod]
    public void RejectsTooManyExplorerFavorites()
    {
        var document = new SettingsDocument
        {
            ExplorerFavorites = Enumerable.Range(0, UserSettings.MaxExplorerFavorites + 1)
                .Select(static index => $"C:\\Folders\\{index}")
                .ToList()
        };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(
            diagnostics.Single(),
            UserSettings.MaxExplorerFavorites.ToString(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void FromSettingsMapsExplorerValues()
    {
        var settings = new UserSettings(
            explorerFavorites: ["C:\\Work"],
            explorerViewMode: ExplorerViewMode.List);

        var document = SettingsDocument.FromSettings(settings);

        Assert.AreEqual("list", document.ExplorerViewMode);
        Assert.HasCount(1, document.ExplorerFavorites!);
        Assert.AreEqual("C:\\Work", document.ExplorerFavorites![0]);
    }

    [TestMethod]
    public void FromSettingsOmitsEmptyExplorerFavorites()
    {
        var document = SettingsDocument.FromSettings(new UserSettings());

        Assert.IsNull(document.ExplorerFavorites);
        Assert.AreEqual("icons", document.ExplorerViewMode);
    }

    [TestMethod]
    public void MapsPanelTransparency()
    {
        var document = new SettingsDocument
        {
            TransparencyEnabled = false,
            TopBarTransparency = 25,
            DockTransparency = 55,
        };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));
        Assert.IsFalse(settings!.TransparencyEnabled);
        Assert.AreEqual(25, settings.TopBarTransparency);
        Assert.AreEqual(55, settings.DockTransparency);
    }

    [TestMethod]
    public void MissingPanelAutoHideDefaultsToEnabled()
    {
        Assert.IsTrue(SettingsDocumentMapper.TryMap(new SettingsDocument(), out var settings, out _));
        Assert.IsTrue(settings!.HidePanelsInGlazeShell);
    }

    [TestMethod]
    public void DisabledPanelAutoHideSurvivesSettingsEditAndDocumentRoundTrip()
    {
        var original = new UserSettings(hidePanelsInGlazeShell: false);
        var edited = GlazeShell.Core.Settings.UserSettingsEditor.With(original, topBarTransparency: 60);
        var document = SettingsDocument.FromSettings(edited);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.IsFalse(restored!.HidePanelsInGlazeShell);
        Assert.AreEqual(60, restored.TopBarTransparency);
    }

    [TestMethod]
    public void MissingTransparencyFallsBackToTheDefaults()
    {
        var document = new SettingsDocument();

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));
        Assert.IsTrue(settings!.TransparencyEnabled);
        Assert.AreEqual(UserSettings.DefaultTopBarTransparency, settings.TopBarTransparency);
        Assert.AreEqual(UserSettings.DefaultDockTransparency, settings.DockTransparency);
        Assert.AreEqual(UserSettings.DefaultStartMenuTransparency, settings.StartMenuTransparency);
    }

    [TestMethod]
    public void LegacyGlassTransparencyMigratesIntoBothSliders()
    {
        var document = new SettingsDocument { GlassTransparency = 30 };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));
        Assert.AreEqual(30, settings!.TopBarTransparency);
        Assert.AreEqual(30, settings.DockTransparency);
        Assert.AreEqual(UserSettings.DefaultStartMenuTransparency, settings.StartMenuTransparency);
    }

    [TestMethod]
    public void RejectsOutOfRangePanelTransparency()
    {
        var document = new SettingsDocument { TopBarTransparency = UserSettings.MaxTransparency + 1 };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "top bar transparency");
    }

    [TestMethod]
    public void RejectsOutOfRangeStartMenuTransparency()
    {
        var document = new SettingsDocument { StartMenuTransparency = UserSettings.MaxTransparency + 1 };

        Assert.IsFalse(SettingsDocumentMapper.TryMap(document, out _, out var diagnostics));
        StringAssert.Contains(diagnostics.Single(), "start menu transparency");
    }

    [TestMethod]
    public void PanelTransparencySurvivesTheRoundTrip()
    {
        var settings = new UserSettings(
            topBarTransparency: 15,
            dockTransparency: 65,
            transparencyEnabled: false,
            startMenuTransparency: 40);

        var document = SettingsDocument.FromSettings(settings);

        Assert.AreEqual(15, document.TopBarTransparency);
        Assert.AreEqual(65, document.DockTransparency);
        Assert.AreEqual(40, document.StartMenuTransparency);
        Assert.IsFalse(document.TransparencyEnabled);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.AreEqual(15, restored!.TopBarTransparency);
        Assert.AreEqual(65, restored.DockTransparency);
        Assert.AreEqual(40, restored.StartMenuTransparency);
        Assert.IsFalse(restored.TransparencyEnabled);
    }

    [TestMethod]
    public void PanelMatteDefaultsToOnForOldSettingsAndRemembersExplicitOff()
    {
        var originalDocument = new SettingsDocument { TopBarTransparency = 90, DockTransparency = 20 };
        Assert.IsTrue(SettingsDocumentMapper.TryMap(originalDocument, out var previous, out _));
        Assert.IsTrue(previous!.TopBarMatte);
        Assert.IsTrue(previous.DockMatte);
        Assert.IsTrue(previous.StartMenuMatte);
        Assert.AreEqual(90, previous.TopBarTransparency);

        var mixed = new UserSettings(topBarMatte: false, dockMatte: true, startMenuMatte: false);
        var document = SettingsDocument.FromSettings(mixed);
        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.IsFalse(restored!.TopBarMatte);
        Assert.IsTrue(restored.DockMatte);
        Assert.IsFalse(restored.StartMenuMatte);
    }

    [TestMethod]
    public void MapsAccessibilityPreferences()
    {
        var document = new SettingsDocument { ReduceMotion = true, HighContrast = true };

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsTrue(settings!.ReduceMotion);
        Assert.IsTrue(settings.HighContrast);
    }

    [TestMethod]
    public void AccessibilityPreferencesAreOffByDefault()
    {
        var document = new SettingsDocument();

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var settings, out _));

        Assert.IsFalse(settings!.ReduceMotion);
        Assert.IsFalse(settings.HighContrast);
    }

    [TestMethod]
    public void FromSettingsWritesAccessibilityPreferences()
    {
        var settings = new UserSettings(reduceMotion: true, highContrast: true);

        var document = SettingsDocument.FromSettings(settings);

        Assert.IsTrue(document.ReduceMotion);
        Assert.IsTrue(document.HighContrast);
    }

    [TestMethod]
    public void AccessibilityPreferencesSurviveTheRoundTrip()
    {
        var settings = new UserSettings(reduceMotion: true, highContrast: true);

        var document = SettingsDocument.FromSettings(settings);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out var diagnostics));

        Assert.IsEmpty(diagnostics);
        Assert.IsTrue(restored!.ReduceMotion);
        Assert.IsTrue(restored.HighContrast);
    }

    [TestMethod]
    public void MissingSystemAppearanceDefaultsToEnabledWithoutWallpaper()
    {
        Assert.IsTrue(SettingsDocumentMapper.TryMap(new SettingsDocument(), out var settings, out _));

        Assert.IsTrue(settings!.SystemAppearanceEnabled);
        Assert.IsFalse(settings.GlazeWallpaperEnabled);
        Assert.IsFalse(settings.GlazeDesktopLayerEnabled);
    }

    [TestMethod]
    public void DesktopLayerSurvivesTheRoundTrip()
    {
        var settings = new UserSettings(glazeDesktopLayerEnabled: true);

        var document = SettingsDocument.FromSettings(settings);
        Assert.IsTrue(document.GlazeDesktopLayerEnabled);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.IsTrue(restored!.GlazeDesktopLayerEnabled);
    }

    [TestMethod]
    public void SystemAppearanceSurvivesTheRoundTrip()
    {
        var settings = new UserSettings(systemAppearanceEnabled: false, glazeWallpaperEnabled: true);

        var document = SettingsDocument.FromSettings(settings);

        Assert.IsFalse(document.SystemAppearanceEnabled);
        Assert.IsTrue(document.GlazeWallpaperEnabled);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.IsFalse(restored!.SystemAppearanceEnabled);
        Assert.IsTrue(restored.GlazeWallpaperEnabled);
    }

    [TestMethod]
    public void MissingGlanceAppIconsDefaultsToEnabled()
    {
        Assert.IsTrue(SettingsDocumentMapper.TryMap(new SettingsDocument(), out var settings, out _));

        Assert.IsTrue(settings!.GlanceAppIcons);
    }

    [TestMethod]
    public void GlanceAppIconsSurvivesTheRoundTrip()
    {
        var settings = new UserSettings(glanceAppIcons: false);

        var document = SettingsDocument.FromSettings(settings);
        Assert.IsFalse(document.GlanceAppIcons);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.IsFalse(restored!.GlanceAppIcons);
    }

    [TestMethod]
    public void MissingDeviceRowLimitDefaultsToTheDefaultRow()
    {
        Assert.IsTrue(SettingsDocumentMapper.TryMap(new SettingsDocument(), out var settings, out _));

        Assert.AreEqual(UserSettings.DefaultTopBarDeviceRowLimit, settings!.TopBarDeviceRowLimit);
    }

    [TestMethod]
    public void DeviceRowLimitSurvivesTheRoundTrip()
    {
        var settings = new UserSettings(topBarDeviceRowLimit: 5);

        var document = SettingsDocument.FromSettings(settings);
        Assert.AreEqual(5, document.TopBarDeviceRowLimit);

        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var restored, out _));
        Assert.AreEqual(5, restored!.TopBarDeviceRowLimit);
    }
}
