using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class RunningAppsLayoutTests
{
    [TestMethod]
    public void BackgroundEntriesRequireAnExactKnownRunningExecutable()
    {
        const string chat = @"C:\Apps\Chat.exe";
        const string unused = @"D:\Other\Chat.exe";
        const string system = @"C:\Tools\Security.exe";
        var catalog = new Application[] { new("chat", "Chat", executablePath: chat),
            new("unused", "Another Chat", executablePath: unused),
            new("system", "Security", executablePath: system, isSystemApplication: true) };
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { chat, system };
        var apps = RunningAppsLayout.AddBackground([], catalog, running, @"C:\Windows");
        Assert.HasCount(1, apps);
        Assert.AreEqual("chat", apps[0].App?.Id);
        Assert.HasCount(0, apps[0].Windows);
    }

    [TestMethod]
    public void HidesDriversShellAndDefenderButKeepsNormalAppsGrouped()
    {
        const string chrome = @"C:\Program Files\Google\Chrome\chrome.exe";
        WindowInfo Win(string id, string path, bool foreground = false, int pid = 2) =>
            new(id, id, pid, executablePath: path, isForeground: foreground);
        var apps = RunningAppsLayout.Build(
        [
            Win("browser-1", chrome),
            Win("driver", @"C:\Program Files\NVIDIA Corporation\Display\nvcontainer.exe"),
            Win("antivirus", @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe"),
            Win("shell", @"D:\Apps\GlazeShell.exe"),
            Win("system", @"C:\Windows\System32\Taskmgr.exe"),
            Win("desktop", @"D:\Apps\UserCopy.exe", pid: 1),
            Win("browser-2", chrome.ToUpperInvariant(), foreground: true, pid: 42),
            Win("chat", @"C:\Program Files\Telegram Desktop\Telegram.exe"),
        ], 1, @"C:\Windows");

        Assert.HasCount(2, apps);
        Assert.HasCount(2, apps[0].Windows);
        Assert.AreEqual("browser-2", apps[0].Windows[0].Id);
        Assert.AreEqual("browser-1", apps[0].Windows[1].Id);
        Assert.AreEqual("chat", apps[1].Windows.Single().Id);
    }
}
