using GlazeShell.Core.Models;

namespace GlazeShell.Core.Settings;

[Flags]
public enum SettingsImpact
{
    None = 0,
    Palette = 1,
    TopBarMaterial = 2,
    DockMaterial = 4,
    StartMaterial = 8,
    ShellIntegration = 16,
    DesktopIcons = 32,
    WindowsAppearance = 64,
    Recovery = 128,
    Motion = 256,
}

public static class SettingsImpacts
{
    public static SettingsImpact Between(UserSettings before, UserSettings after)
    {
        var result = SettingsImpact.None;
        var paletteChanged = before.ThemeMode != after.ThemeMode || before.BaseColorId != after.BaseColorId ||
            before.AccentId != after.AccentId;
        var materialChanged = paletteChanged || before.TransparencyEnabled != after.TransparencyEnabled ||
            before.HighContrast != after.HighContrast;
        if (materialChanged) result |= SettingsImpact.Palette;
        if (materialChanged || before.TopBarTransparency != after.TopBarTransparency || before.TopBarMatte != after.TopBarMatte)
            result |= SettingsImpact.TopBarMaterial;
        if (materialChanged || before.DockTransparency != after.DockTransparency || before.DockMatte != after.DockMatte)
            result |= SettingsImpact.DockMaterial;
        if (materialChanged || before.StartMenuTransparency != after.StartMenuTransparency || before.StartMenuMatte != after.StartMenuMatte)
            result |= SettingsImpact.StartMaterial;
        if ((before.TopBarEnabled, before.DockEnabled, before.DockReplacesTaskbar, before.GlazeDesktopLayerEnabled,
                before.AltTabSwitcherEnabled, before.EdgeDesktopDrag, before.SafeModeEnabled) !=
            (after.TopBarEnabled, after.DockEnabled, after.DockReplacesTaskbar, after.GlazeDesktopLayerEnabled,
                after.AltTabSwitcherEnabled, after.EdgeDesktopDrag, after.SafeModeEnabled))
            result |= SettingsImpact.ShellIntegration;
        if (HideDesktopIcons(before) != HideDesktopIcons(after)) result |= SettingsImpact.DesktopIcons;
        if ((before.SystemAppearanceEnabled, before.GlazeWallpaperEnabled, before.TransparencyEnabled) !=
            (after.SystemAppearanceEnabled, after.GlazeWallpaperEnabled, after.TransparencyEnabled) ||
            paletteChanged || (after.GlazeWallpaperEnabled && before.TopBarTransparency != after.TopBarTransparency))
            result |= SettingsImpact.WindowsAppearance;
        if (before.RecoveryHotkeyEnabled != after.RecoveryHotkeyEnabled || before.RecoveryHotkeyId != after.RecoveryHotkeyId)
            result |= SettingsImpact.Recovery;
        if (before.ReduceMotion != after.ReduceMotion) result |= SettingsImpact.Motion;
        return result;
    }

    public static bool HideDesktopIcons(UserSettings settings) =>
        settings.DockEnabled && settings.DockGroupsEnabled && settings.DockAppGroups.Count != 0 && settings.HideGroupedDesktopIcons;
}
