using GlazeShell.Windows.Applications;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class DockIconResolverTests
{
    [TestMethod]
    public async Task RecoverDirectImageEvenWithoutExecutableOrPackage()
    {
        byte[] image = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 31, 21, 196, 137, 0, 0, 0, 16, 73, 68, 65, 84, 120, 1, 1, 5, 0, 250, 255, 0, 195, 0, 0, 255, 4, 16, 1, 195, 163, 203, 118, 113, 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        var path = Path.Combine(Path.GetTempPath(), $"GlazeDock-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(path, image);
            var icon = await DockIconResolver.TryResolveAsync(new(null, null, path, 0, null, null), null, 64);
            Assert.IsNotNull(icon);
            Assert.AreEqual(1, icon.Width);
            Assert.AreEqual(1, icon.Height);
            Assert.AreEqual(255, (int)icon.Bgra[3]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task MissingIconAndExecutableLeaveFallbackAvailable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"GlazeDock-{Guid.NewGuid():N}.png");
        Assert.IsNull(await DockIconResolver.TryResolveAsync(new(null, null, path, 0, null, null), null, 64));
    }

    [TestMethod]
    public void DoesNotFollowNetworkOrDeviceIconPaths()
    {
        Assert.IsNull(DockIconResolver.LocalPath(@"\\host\share\icon.png"));
        Assert.IsNull(DockIconResolver.LocalPath(@"\\?\C:\Windows\icon.png"));
        Assert.IsNull(DockIconResolver.LocalPath("https://example.invalid/icon.png"));
        Assert.IsNull(DockIconResolver.LocalPath(@"C:icon.ico", @"C:\Demo"));
        Assert.AreEqual(@"C:\Demo\assets\icon.ico", DockIconResolver.LocalPath(@"assets\icon.ico", @"C:\Demo"));
    }
}
