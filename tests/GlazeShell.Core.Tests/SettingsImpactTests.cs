using GlazeShell.Core.Models;
using GlazeShell.Core.Settings;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class SettingsImpactTests
{
    [TestMethod]
    public void SlidersAndMatteDoNotReconfigureTheShell()
    {
        var settings = new UserSettings();
        Assert.AreEqual(SettingsImpact.DockMaterial,
            SettingsImpacts.Between(settings, UserSettingsEditor.With(settings, dockTransparency: 18, dockMatte: false)));
        Assert.AreEqual(SettingsImpact.TopBarMaterial,
            SettingsImpacts.Between(settings, UserSettingsEditor.With(settings, topBarTransparency: 18)));
        Assert.AreEqual(SettingsImpact.StartMaterial,
            SettingsImpacts.Between(settings, UserSettingsEditor.With(settings, startMenuMatte: false)));
    }

    [TestMethod]
    public void ToggleAndDesktopGroupsKeepTheirIntegrations()
    {
        var settings = new UserSettings();
        Assert.AreEqual(SettingsImpact.ShellIntegration,
            SettingsImpacts.Between(settings, UserSettingsEditor.With(settings, dockEnabled: false)));
        var groups = UserSettingsEditor.With(settings, dockGroupsEnabled: true, hideGroupedDesktopIcons: true,
            dockAppGroups: [new DockAppGroup(Guid.NewGuid(), "Work", DockGroupSide.Left)]);
        Assert.AreEqual(SettingsImpact.DesktopIcons, SettingsImpacts.Between(settings, groups));
        Assert.IsTrue(SettingsImpacts.HideDesktopIcons(groups));
    }

    [TestMethod]
    public void TransparencySwitchNotifiesAllGlassSurfacesAndWindows()
    {
        var settings = new UserSettings();
        Assert.AreEqual(SettingsImpact.Palette | SettingsImpact.TopBarMaterial | SettingsImpact.DockMaterial |
            SettingsImpact.StartMaterial | SettingsImpact.WindowsAppearance,
            SettingsImpacts.Between(settings, UserSettingsEditor.With(settings, transparencyEnabled: false)));
    }
}
