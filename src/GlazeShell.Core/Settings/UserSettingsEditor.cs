using GlazeShell.Core.Models;

namespace GlazeShell.Core.Settings;

/// <summary>
/// Явная пересборка <see cref="UserSettings"/> для каталога настроек. Записи-настройки не
/// поддерживают <c>with</c> (у них явный конструктор с get-only свойствами), поэтому каждое
/// изменение приходится выражать новым вызовом конструктора, где все поля берутся из
/// исходного набора, кроме одного. Так точечное изменение не теряет остальные настройки и не
/// ломается при добавлении новых полей: их достаточно провести в одном месте.
/// </summary>
public static class UserSettingsEditor
{
    public static UserSettings ResumeGlazeUi(UserSettings source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.TopBarEnabled || source.DockEnabled)
        {
            return source.SafeModeEnabled ? With(source, safeModeEnabled: false) : source;
        }

        return With(source, safeModeEnabled: false, topBarEnabled: true, dockEnabled: true);
    }

    public static UserSettings With(
        UserSettings source,
        bool? startWithWindows = null,
        bool? minimizeToTray = null,
        bool? showDesktopOnStartup = null,
        bool? restoreLastLayout = null,
        string? language = null,
        string? activeThemeId = null,
        ThemeMode? themeMode = null,
        string? accentId = null,
        bool clearAccent = false,
        string? baseColorId = null,
        bool clearBaseColor = false,
        bool? reduceMotion = null,
        bool? highContrast = null,
        bool? topBarEnabled = null,
        bool? dockEnabled = null,
        bool? dockReplacesTaskbar = null,
        ExplorerViewMode? explorerViewMode = null,
        bool? recoveryHotkeyEnabled = null,
        string? recoveryHotkeyId = null,
        bool? safeModeEnabled = null,
        bool? transparencyEnabled = null,
        int? topBarTransparency = null,
        int? dockTransparency = null,
        bool? hidePanelsInGlazeShell = null,
        int? startMenuTransparency = null,
        bool? topBarHidesWithQuickSettings = null,
        bool? topBarVolumePercent = null,
        int? topBarDeviceRowLimit = null,
        bool? glanceAppIcons = null,
        bool? systemAppearanceEnabled = null,
        bool? glazeWallpaperEnabled = null,
        bool? glazeDesktopLayerEnabled = null,
        bool? altTabSwitcherEnabled = null,
        int? altTabPanelDelayMs = null,
        bool? altTabRestoreMinimized = null,
        IReadOnlyDictionary<string, string>? monitorNames = null,
        IReadOnlyList<string>? dockPinnedApps = null,
        IReadOnlyList<string>? explorerFavorites = null,
        int? dockSizePercent = null,
        bool? dockMonochromeIcons = null,
        bool? dockGroupsEnabled = null,
        bool? hideGroupedDesktopIcons = null,
        IReadOnlyList<DockAppGroup>? dockAppGroups = null,
        int? dockMaxWidthPercent = null,
        StartMenuPosition? startMenuPosition = null,
        bool clearStartMenuPosition = false, bool? overviewDesktopDrag = null, bool? edgeDesktopDrag = null,
        bool? overviewHints = null, StartMenuEdge? startMenuEdge = null,
        bool? topBarMatte = null, bool? dockMatte = null, bool? startMenuMatte = null, bool? dockGroupsEdgeOverWindows = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new UserSettings(
            startWithWindows: startWithWindows ?? source.StartWithWindows,
            minimizeToTray: minimizeToTray ?? source.MinimizeToTray,
            showDesktopOnStartup: showDesktopOnStartup ?? source.ShowDesktopOnStartup,
            restoreLastLayout: restoreLastLayout ?? source.RestoreLastLayout,
            language: language ?? source.Language,
            activeThemeId: activeThemeId ?? source.ActiveThemeId,
            monitorNames: monitorNames ?? source.MonitorNames,
            themeMode: themeMode ?? source.ThemeMode,
            accentId: clearAccent ? null : accentId ?? source.AccentId,
            baseColorId: clearBaseColor ? null : baseColorId ?? source.BaseColorId,
            topBarEnabled: topBarEnabled ?? source.TopBarEnabled,
            dockEnabled: dockEnabled ?? source.DockEnabled,
            dockPinnedApps: dockPinnedApps ?? source.DockPinnedApps,
            dockReplacesTaskbar: dockReplacesTaskbar ?? source.DockReplacesTaskbar,
            explorerFavorites: explorerFavorites ?? source.ExplorerFavorites,
            explorerViewMode: explorerViewMode ?? source.ExplorerViewMode,
            reduceMotion: reduceMotion ?? source.ReduceMotion,
            highContrast: highContrast ?? source.HighContrast,
            recoveryHotkeyEnabled: recoveryHotkeyEnabled ?? source.RecoveryHotkeyEnabled,
            recoveryHotkeyId: recoveryHotkeyId ?? source.RecoveryHotkeyId,
            safeModeEnabled: safeModeEnabled ?? source.SafeModeEnabled,
            transparencyEnabled: transparencyEnabled ?? source.TransparencyEnabled,
            topBarTransparency: topBarTransparency ?? source.TopBarTransparency,
            dockTransparency: dockTransparency ?? source.DockTransparency,
            hidePanelsInGlazeShell: hidePanelsInGlazeShell ?? source.HidePanelsInGlazeShell,
            startMenuTransparency: startMenuTransparency ?? source.StartMenuTransparency,
            topBarHidesWithQuickSettings: topBarHidesWithQuickSettings ?? source.TopBarHidesWithQuickSettings,
            topBarVolumePercent: topBarVolumePercent ?? source.TopBarVolumePercent,
            topBarDeviceRowLimit: topBarDeviceRowLimit ?? source.TopBarDeviceRowLimit,
            glanceAppIcons: glanceAppIcons ?? source.GlanceAppIcons,
            systemAppearanceEnabled: systemAppearanceEnabled ?? source.SystemAppearanceEnabled,
            glazeWallpaperEnabled: glazeWallpaperEnabled ?? source.GlazeWallpaperEnabled,
            glazeDesktopLayerEnabled: glazeDesktopLayerEnabled ?? source.GlazeDesktopLayerEnabled,
            altTabSwitcherEnabled: altTabSwitcherEnabled ?? source.AltTabSwitcherEnabled,
            altTabPanelDelayMs: altTabPanelDelayMs ?? source.AltTabPanelDelayMs,
            altTabRestoreMinimized: altTabRestoreMinimized ?? source.AltTabRestoreMinimized,
            dockSizePercent: dockSizePercent ?? source.DockSizePercent,
            dockMonochromeIcons: dockMonochromeIcons ?? source.DockMonochromeIcons,
            dockGroupsEnabled: dockGroupsEnabled ?? source.DockGroupsEnabled,
            dockGroupsEdgeOverWindows: dockGroupsEdgeOverWindows ?? source.DockGroupsEdgeOverWindows,
            hideGroupedDesktopIcons: hideGroupedDesktopIcons ?? source.HideGroupedDesktopIcons,
            dockAppGroups: dockAppGroups ?? source.DockAppGroups,
            dockMaxWidthPercent: dockMaxWidthPercent ?? source.DockMaxWidthPercent,
            startMenuPosition: clearStartMenuPosition ? null : startMenuPosition ?? source.StartMenuPosition,
            startMenuEdge: startMenuEdge ?? source.StartMenuEdge,
            overviewDesktopDrag: overviewDesktopDrag ?? source.OverviewDesktopDrag,
            edgeDesktopDrag: edgeDesktopDrag ?? source.EdgeDesktopDrag,
            overviewHints: overviewHints ?? source.OverviewHints,
            topBarMatte: topBarMatte ?? source.TopBarMatte,
            dockMatte: dockMatte ?? source.DockMatte,
            startMenuMatte: startMenuMatte ?? source.StartMenuMatte);
    }
}
