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

    [TestMethod]
    public void MinimizedWindowCanStillSupplyDwmThumbnail()
    {
        using var source = new Win32TestWindow("Minimized thumbnail source");
        using var destination = new Win32TestWindow("Minimized thumbnail destination");
        Assert.IsTrue(User32.ShowWindowAsync(source.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => DesktopThumbnail.IsMinimizedSource(source.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsFalse(DesktopThumbnail.CanUseLiveSource(source.Handle));

        using var preview = DesktopThumbnail.TryCreate(destination.Handle, source.Handle, 0, 0, 300, 180);
        Assert.IsNotNull(preview);
        Assert.IsTrue(preview.RefreshSourceSize());
    }

    [TestMethod]
    public void CachedPreviewsDoNotCrossWindowIdentityOrPersistAfterProtectionChanges()
    {
        using var first = new Win32TestWindow("First cache source");
        using var second = new Win32TestWindow("Second cache source");
        var identity = PreviewWindowIdentity.Read(first.Handle);
        var other = PreviewWindowIdentity.Read(second.Handle);
        var cache = new DockPreviewFrameCache();
        var frame = WindowPreviewFrame.Capture(identity);
        Assert.IsNotNull(frame);
        cache.Remember(identity, frame);
        Assert.AreSame(frame, cache.Read(identity));
        Assert.IsNull(cache.Read(other));
        Assert.IsNull(cache.Read(identity with { ThreadId = identity.ThreadId + 1 }));

        Assert.IsTrue(User32.ShowWindowAsync(first.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => DesktopThumbnail.IsMinimizedSource(first.Handle), TimeSpan.FromSeconds(2)));
        Assert.AreSame(frame, cache.Read(identity));

        Assert.IsTrue(SetWindowDisplayAffinity(first.Handle, 1));
        Assert.IsNull(cache.Read(identity));
        Assert.IsTrue(SetWindowDisplayAffinity(first.Handle, 0));
        Assert.IsNull(cache.Read(identity));
    }

    [TestMethod]
    public void DockTransitionKeepsSharpVisibleFrameAndSmallSeparatePreview()
    {
        using var source = new Win32TestWindow("Dock animation content");
        Assert.IsTrue(User32.SetWindowPos(source.Handle, 0, 0, 0, 1000, 630,
            User32.SwpNoMove | User32.SwpNoZOrder | User32.SwpNoActivate));
        var identity = PreviewWindowIdentity.Read(source.Handle);
        var captured = WindowPreviewFrame.CaptureForDockTransition(identity);
        Assert.IsNotNull(captured);
        Assert.IsNotNull(captured.Preview);
        Assert.IsGreaterThan(560, captured.Bounds.Width);
        Assert.AreEqual(captured.Bounds.Width, captured.Frame.Width);
        Assert.AreEqual(captured.Bounds.Height, captured.Frame.Height);
        Assert.AreEqual(560, Math.Max(captured.Preview.Width, captured.Preview.Height));
        Assert.AreEqual((byte)255, captured.Frame.Bgra[3]);

        Assert.IsTrue(SetWindowDisplayAffinity(source.Handle, 1));
        Assert.IsNull(WindowPreviewFrame.CaptureForDockTransition(identity));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
