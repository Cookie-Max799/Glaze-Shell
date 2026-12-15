using GlazeShell.Core.Models;
using GlazeShell.Core.Settings;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class DockAppGroupSettingsTests
{
    [TestMethod]
    public void RoundTripKeepsOrderNamesSidesAndFolderPaths()
    {
        var group = new DockAppGroup(Guid.NewGuid(), "Загрузки и почта", DockGroupSide.Right,
            ["mail", DockAppGroup.ShortcutId(@"C:\Users\me\Desktop\Editor.lnk")!], [@"D:\Входящие", @"C:\Users\me\Downloads"]);
        var source = UserSettingsEditor.With(new UserSettings(), dockAppGroups: [group],
            dockGroupsEnabled: true, hideGroupedDesktopIcons: true, dockGroupsEdgeOverWindows: true);
        var document = SettingsDocument.FromSettings(source);
        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var mapped, out _));
        Assert.IsNotNull(mapped);
        Assert.IsTrue(mapped.DockGroupsEnabled);
        Assert.IsTrue(mapped.HideGroupedDesktopIcons);
        Assert.IsTrue(mapped.DockGroupsEdgeOverWindows);
        var result = mapped.DockAppGroups.Single();
        Assert.AreEqual(group.Id, result.Id);
        Assert.AreEqual(group.Name, result.Name);
        Assert.AreEqual(group.Side, result.Side);
        CollectionAssert.AreEqual(group.AppIds.ToArray(), result.AppIds.ToArray());
        CollectionAssert.AreEqual(group.Folders.ToArray(), result.Folders.ToArray());
    }

    [TestMethod]
    public void OnlyExplicitSingleFolderGroupOpensFolderDirectly()
    {
        const string path = @"C:\Source";
        var ordinary = new DockAppGroup(Guid.NewGuid(), "Обычная", DockGroupSide.Left, folders: [path]);
        var direct = new DockAppGroup(Guid.NewGuid(), "Из папки", DockGroupSide.Right, folders: [path], openFolderDirectly: true);
        var mixed = new DockAppGroup(Guid.NewGuid(), "Смешанная", DockGroupSide.Right,
            ["editor"], [path], openFolderDirectly: true);
        var settings = UserSettingsEditor.With(new UserSettings(), dockAppGroups: [ordinary, direct, mixed]);
        Assert.IsTrue(SettingsDocumentMapper.TryMap(SettingsDocument.FromSettings(settings), out var mapped, out _));
        Assert.IsNotNull(mapped);
        Assert.IsFalse(mapped.DockAppGroups[0].OpenFolderDirectly);
        Assert.IsTrue(mapped.DockAppGroups[1].OpenFolderDirectly);
        Assert.IsFalse(mapped.DockAppGroups[2].OpenFolderDirectly);
    }

    [TestMethod]
    public void DoesNotDiscardShelvesBeyondTheOldLimit()
    {
        var groups = Enumerable.Range(0, 80).Select(index =>
            new DockAppGroup(Guid.NewGuid(), $"Плашка {index}", index % 3 == 0 ? DockGroupSide.Right : DockGroupSide.Left))
            .ToArray();
        var settings = UserSettingsEditor.With(new UserSettings(), dockAppGroups: groups, dockGroupsEnabled: true);
        var document = SettingsDocument.FromSettings(settings);
        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var mapped, out _));
        Assert.IsNotNull(mapped);
        CollectionAssert.AreEqual(groups.Select(group => group.Id).ToArray(), mapped.DockAppGroups.Select(group => group.Id).ToArray());
        Assert.AreEqual("Плашка 79", mapped.DockAppGroups[^1].Name);
    }

    [TestMethod]
    public void IgnoresMalformedGroupWithoutDroppingOtherSettings()
    {
        var document = SettingsDocument.FromSettings(UserSettingsEditor.With(new UserSettings(), dockEnabled: false));
        document.DockAppGroups = [null, new DockAppGroupDocument { Id = Guid.NewGuid(), Name = "   " }];
        Assert.IsTrue(SettingsDocumentMapper.TryMap(document, out var mapped, out _));
        Assert.IsNotNull(mapped);
        Assert.IsFalse(mapped.DockEnabled);
        Assert.IsFalse(mapped.DockGroupsEdgeOverWindows);
        Assert.IsEmpty(mapped.DockAppGroups);
    }
}
