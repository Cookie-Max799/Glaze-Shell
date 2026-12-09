using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class ShellLinkResolverTests
{
    private string _root = string.Empty;


    [TestInitialize]
    public void Initialize()
    {
        _root = TestShortcutFactory.CreateTemporaryRoot();
    }

    [TestCleanup]
    public void Cleanup()
    {
        TestShortcutFactory.DeleteRoot(_root);
    }

    [TestMethod]
    public void OversizeShortcutReturnsTheSizeRejection()
    {
        var path = Path.Combine(_root, "bounded.lnk");
        using (var file = File.Create(path)) file.SetLength(ShellLinkData.MaximumFileBytes + 1);
        Assert.IsFalse(ShellLinkResolver.TryResolve(path, out var target, out var error));
        Assert.IsNull(target);
        StringAssert.Contains(error!, "size limit");
    }

    [TestMethod]
    public void ResolvesTargetFromLinkInfo()
    {
        var target = TestShortcutFactory.SelfExecutablePath;
        var shortcut = Path.Combine(_root, "LinkInfo.lnk");

        var builder = ShellLinkBuilder.WithLinkInfo();
        builder.Name = "Link Info";
        builder.Arguments = "--flag";
        builder.WorkingDirectory = Path.GetDirectoryName(target);
        builder.IconLocation = target;
        builder.WriteTo(shortcut, target);

        Assert.IsTrue(ShellLinkResolver.TryResolve(shortcut, out var resolved, out var error), error);
        Assert.IsNotNull(resolved);
        Assert.AreEqual(target, resolved!.Path, ignoreCase: true);
        Assert.AreEqual("Link Info", resolved.Name);
        Assert.AreEqual("--flag", resolved.Arguments);
        Assert.AreEqual(ShellLinkResolutionStrategy.ManagedLinkInfo, resolved.Strategy);
    }

    [TestMethod]
    public void DesktopArtworkRecoversExistingExecutableFromUtf8LegacyLinkInfo()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "三模RGB带屏")).FullName;
        var target = Path.Combine(folder, "App.exe");
        File.Copy(TestShortcutFactory.SelfExecutablePath, target);
        var shortcut = Path.Combine(_root, "legacy-utf8.lnk");
        var builder = ShellLinkBuilder.WithLinkInfo();
        builder.WriteUtf8LinkInfo = true;
        builder.WriteTo(shortcut, target);

        Assert.IsTrue(ShellLinkResolver.TryResolve(shortcut, out var link, out var error), error);
        Assert.IsNotNull(link);
        Assert.AreEqual(target, ShellLinkResolver.FindDesktopIconTarget(link), ignoreCase: true);
        Assert.IsNull(ShellLinkResolver.FindDesktopIconTarget(link with { Path = @"\\example.invalid\share\app.exe" }));
    }

    [TestMethod]
    public void ResolvesTargetWhenShortcutHasTargetIdList()
    {
        var target = TestShortcutFactory.SelfExecutablePath;
        var shortcut = Path.Combine(_root, "IdList.lnk");

        var builder = ShellLinkBuilder.WithLinkInfoAndTargetIdList();
        builder.Name = "Id List";
        builder.Arguments = "--flag";
        builder.WriteTo(shortcut, target);

        Assert.IsTrue(ShellLinkResolver.TryResolve(shortcut, out var resolved, out var error), error);
        Assert.IsNotNull(resolved);
        Assert.AreEqual(target, resolved!.Path, ignoreCase: true);
        Assert.AreEqual("Id List", resolved.Name);
        Assert.AreEqual("--flag", resolved.Arguments);
        Assert.AreEqual(ShellLinkResolutionStrategy.ManagedLinkInfo, resolved.Strategy);
    }

    [TestMethod]
    public void ResolvesTargetFromRelativePath()
    {
        var target = TestShortcutFactory.SelfExecutablePath;
        var shortcut = Path.Combine(_root, "Relative.lnk");

        var builder = ShellLinkBuilder.WithRelativePath();
        builder.Name = "Relative";
        builder.WriteTo(shortcut, target);

        Assert.IsTrue(ShellLinkResolver.TryResolve(shortcut, out var resolved, out var error), error);
        Assert.IsNotNull(resolved);
        Assert.AreEqual(target, resolved!.Path, ignoreCase: true);
        Assert.AreEqual(ShellLinkResolutionStrategy.ManagedRelativePath, resolved.Strategy);
    }

    [TestMethod]
    public void KeepsShortcutDescriptionSeparateFromArgumentsDirectoryAndIcon()
    {
        var target = TestShortcutFactory.SelfExecutablePath;
        var builder = ShellLinkBuilder.WithLinkInfo();
        builder.Name = "Рабочий калькулятор";
        builder.WorkingDirectory = @"C:\Program Files";
        builder.Arguments = "--example";
        builder.IconLocation = @"C:\Windows\System32\shell32.dll";
        var data = ShellLinkData.TryParse(builder.BuildBytes(target));

        Assert.IsNotNull(data);
        Assert.AreEqual(builder.Name, data.Name);
        Assert.AreEqual(builder.WorkingDirectory, data.WorkingDirectory);
        Assert.AreEqual(builder.Arguments, data.Arguments);
        Assert.AreEqual(builder.IconLocation, data.IconLocation);
    }

    [TestMethod]
    public void ExpandsEnvironmentVariablesInTarget()
    {
        var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var builder = ShellLinkBuilder.WithLinkInfo();
        builder.Name = "Env";
        builder.WriteTo(Path.Combine(_root, "Env.lnk"), "%SystemRoot%\\explorer.exe");

        var data = ShellLinkData.TryRead(Path.Combine(_root, "Env.lnk"), out _);

        Assert.IsNotNull(data);
        Assert.AreEqual(target, data!.ResolveTargetPath(Path.Combine(_root, "Env.lnk")), ignoreCase: true);
    }

    [TestMethod]
    public void RejectsNonShellLinkFiles()
    {
        var path = Path.Combine(_root, "not-a-link.lnk");
        File.WriteAllText(path, "definitely not a binary shell link");

        Assert.IsNull(ShellLinkData.TryRead(path, out _));
    }

    [TestMethod]
    public void RejectsTruncatedShellLinks()
    {
        var builder = ShellLinkBuilder.WithLinkInfo();
        var full = builder.BuildBytes(TestShortcutFactory.SelfExecutablePath, "Truncated");
        var truncated = full[..(ShellLinkData.HeaderSize / 2)];

        Assert.IsNull(ShellLinkData.TryParse(truncated));
    }

    [TestMethod]
    public void ReportsFailureForFileWithoutTarget()
    {
        var builder = ShellLinkBuilder.WithoutTarget();
        builder.Name = "No Target";
        var shortcut = Path.Combine(_root, "NoTarget.lnk");
        builder.WriteTo(shortcut, "placeholder.exe");

        Assert.IsFalse(ShellLinkResolver.TryResolve(shortcut, out var resolved, out var error));
        Assert.IsNull(resolved);
        Assert.IsNotNull(error);
    }

    [TestMethod]
    public void ResolvesRealWindowsShortcutWithAnsiLinkInfo()
    {
        // Fixture создан самими Windows: LinkInfoHeaderSize = 0x1C, а LocalBasePath
        // записан однобайтовой (ANSI) строкой, несмотря на установленный флаг IsUnicode.
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "real-linkinfo-ansi.lnk");

        Assert.IsTrue(File.Exists(fixture), $"Fixture was not copied to the output: {fixture}");

        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "notepad.exe");

        Assert.IsTrue(ShellLinkResolver.TryResolve(fixture, out var resolved, out var error), error);
        Assert.IsNotNull(resolved);
        Assert.AreEqual(expected, resolved!.Path, ignoreCase: true);
        Assert.AreEqual(ShellLinkResolutionStrategy.ManagedLinkInfo, resolved.Strategy);
    }
}
