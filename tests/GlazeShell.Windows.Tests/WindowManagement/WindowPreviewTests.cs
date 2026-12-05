using System.Runtime.InteropServices;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class WindowPreviewTests
{
    [TestMethod]
    [DataRow(1920, 1080, 560, 315)]
    [DataRow(1080, 1920, 315, 560)]
    [DataRow(300, 180, 300, 180)]
    public void CachedFrameFitsWithoutChangingOrientation(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.AreEqual((expectedWidth, expectedHeight), WindowPreviewFrame.GetFrameSize(width, height));
    }

    [TestMethod]
    public void EmptyCaptureCannotReplaceTheLastFrame()
    {
        Assert.IsFalse(WindowPreviewFrame.HasImage([0, 0, 0, 0, 0, 0, 0, 255]));
        Assert.IsFalse(WindowPreviewFrame.HasImage([12, 12, 12, 255, 12, 12, 12, 255]));
        Assert.IsTrue(WindowPreviewFrame.HasImage([0, 0, 0, 255, 0, 0, 65, 255]));
    }

    [TestMethod]
    public void LiveThumbnailCanHideAndReappearWithUpdatedSourceDimensions()
    {
        using var source = new Win32TestWindow("Thumbnail source");
        using var destination = new Win32TestWindow("Thumbnail destination");
        using var preview = DesktopThumbnail.TryCreate(destination.Handle, source.Handle, 0, 0, 300, 180, opacity: 0);
        Assert.IsNotNull(preview);

        var slot = new PixelRect(0, 0, 300, 180);
        var original = preview.GetFittedBounds(slot);
        Assert.IsTrue(preview.UpdateBounds(0, 0, 300, 180));
        Assert.IsTrue(preview.UpdateBounds(0, 0, 300, 180, opacity: 0));
        Assert.IsTrue(User32.SetWindowPos(source.Handle, 0, 0, 0, 240, 450,
            User32.SwpNoMove | User32.SwpNoZOrder | User32.SwpNoActivate));
        Assert.IsTrue(SpinWait.SpinUntil(() => preview.RefreshSourceSize() &&
            preview.GetFittedBounds(slot) != original, TimeSpan.FromSeconds(2)));
        Assert.IsTrue(preview.UpdateBounds(0, 0, 300, 180));
    }

    [TestMethod]
    public void CapturesOrdinaryWindowButNeverAnExcludedWindow()
    {
        using var source = new Win32TestWindow("Thumbnail fallback content");
        var identity = PreviewWindowIdentity.Read(source.Handle);
        Assert.IsTrue(identity.Exists);
        var frame = WindowPreviewFrame.Capture(identity);
        Assert.IsNotNull(frame, "An ordinary composited Win32 window should yield a fallback frame.");
        Assert.HasCount(frame.Width * frame.Height * 4, frame.Bgra);
        Assert.IsTrue(SetWindowDisplayAffinity(source.Handle, 1));
        Assert.IsTrue(identity.IsCaptureExcluded);
        Assert.IsNull(WindowPreviewFrame.Capture(identity));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
