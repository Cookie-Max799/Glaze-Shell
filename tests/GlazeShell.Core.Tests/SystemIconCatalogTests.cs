using GlazeShell.Core.Applications;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class SystemIconCatalogTests
{
    [TestMethod]
    [DataRow(" Explorer ", "explorer")]
    [DataRow(@"D:\WinOS\Explorer.EXE", "explorer")]
    [DataRow(@"D:\WinOS\System32\Taskmgr.exe", "task-manager")]
    [DataRow(@"D:\WinOS\SysWOW64\Calc.exe", "calculator")]
    [DataRow(@"D:\WinOS\ImmersiveControlPanel\SystemSettings.exe", "settings")]
    [DataRow(@"D:\WinOS\System32\WindowsPowerShell\v1.0\powershell.exe", "powershell")]
    [DataRow(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "calculator")]
    [DataRow("Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe!App", "terminal")]
    [DataRow("shell:RecycleBinFolder", "recycle-bin")]
    [DataRow("shell:Downloads", "downloads")]
    [DataRow("ms-settings:", "settings")]
    [DataRow("start", "start")]
    [DataRow("shell:Personal", "documents")]
    [DataRow("ms-screenclip:", "snipping-tool")]
    [DataRow(null, null)]
    [DataRow("   ", null)]
    [DataRow("Example.WindowsTerminal_8wekyb3d8bbwe!App", null)]
    [DataRow(@"C:\Example\explorer.exe", null)]
    [DataRow(@"D:\WinOS\System32\..\Other\calc.exe", null)]
    [DataRow(@"D:\WinOS-copy\System32\cmd.exe", null)]
    [DataRow(@"D:\WinOS\My Data\Downloads", null)]
    public void ResolveMatchesOnlyKnownIdentities(string? identity, string? expected)
    {
        Assert.AreEqual(expected, SystemIconCatalog.Resolve(identity, @"D:\WinOS"));
    }
}