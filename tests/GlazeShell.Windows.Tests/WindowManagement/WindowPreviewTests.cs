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
    [DataRow((byte)0)]
    [DataRow((byte)255)]
    public void EmptyClientAreaWithAVisibleTitleBarIsNotUsedForGenie(byte background)
    {
        const int size = 90;
        var pixels = new byte[size * size * 4];
        Array.Fill(pixels, background);
        Array.Fill(pixels, (byte)90, 0, size * 5 * 4);
        var frame = new WindowPreviewFrame(size, size, pixels);
        Assert.IsTrue(WindowPreviewFrame.HasImage(pixels));
        Assert.IsFalse(frame.HasTransitionContent());

        Array.Fill(pixels, (byte)32, size * 24 * 4, size * 16 * 4);
        Assert.IsTrue(frame.HasTransitionContent());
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
        // SetWindowPos returning does not mean the compositor has presented the resized window.
        DockTransitionFrame? captured = null;
        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            captured = WindowPreviewFrame.CaptureForDockTransition(identity);
            return captured?.Bounds.Width > 560;
        }, TimeSpan.FromSeconds(2)));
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

    [TestMethod]
    public void FirstWindowCaptureUsesRestoreBoundsAndRespectsCaptureProtection()
    {
        using var sample = new Win32TestWindow("Glaze first launch capture");
        var identity = PreviewWindowIdentity.Read(sample.Handle);
        Assert.IsNull(WindowPreviewFrame.CaptureMinimizedForDockTransition(identity));
        Assert.IsTrue(User32.ShowWindowAsync(sample.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => DesktopThumbnail.IsMinimizedSource(sample.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsTrue(OverlayWindow.TryGetRestoreBounds(sample.Handle, out var bounds));
        var frame = WindowPreviewFrame.CaptureMinimizedForDockTransition(identity);
        Assert.IsNotNull(frame, "This ordinary Win32 test window should provide its own frame.");
        Assert.AreEqual(bounds, frame.Bounds);
        Assert.IsTrue(User32.IsIconic(sample.Handle), "Taking a frame never shows or changes the real window.");
        Assert.IsTrue(SetWindowDisplayAffinity(sample.Handle, 1));
        Assert.IsNull(WindowPreviewFrame.CaptureMinimizedForDockTransition(identity));
    }

    [TestMethod]
    public void StagedCaptureLeavesTheRealWindowHiddenAndNeverCapturesUnrelatedOrProtectedSource()
    {
        using var sample = new Win32TestWindow("Glaze staged first-window capture");
        var identity = PreviewWindowIdentity.Read(sample.Handle);
        Assert.IsNull(WindowPreviewFrame.CaptureHiddenForDockTransition(identity));
        Assert.IsTrue(SetWindowDisplayAffinity(sample.Handle, 1));
        Assert.IsTrue(User32.ShowWindowAsync(sample.Handle, User32.SwHide));
        Assert.IsTrue(SpinWait.SpinUntil(() => !User32.IsWindowVisible(sample.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsNull(WindowPreviewFrame.CaptureHiddenForDockTransition(identity));
        Assert.IsNull(WindowPreviewFrame.CaptureHiddenForDockTransition(identity with { ThreadId = identity.ThreadId + 1 }));
        Assert.IsTrue(SetWindowDisplayAffinity(sample.Handle, 0));
        if (WindowPreviewFrame.CaptureHiddenForDockTransition(identity) is { } frame)
        {
            Assert.IsTrue(OverlayWindow.TryGetWindowBounds(sample.Handle, out var bounds));
            Assert.AreEqual(bounds, frame.Bounds);
        }
        Assert.IsFalse(User32.IsWindowVisible(sample.Handle));
        Assert.IsFalse(User32.IsIconic(sample.Handle));
    }
    [TestMethod]
    public void ColdCacheWarmsBothMinimizedWindowsWithoutRestoringEither()
    {
        using var first = new Win32TestWindow("First minimized Dock preview");
        using var second = new Win32TestWindow("Second minimized Dock preview");
        var firstId = PreviewWindowIdentity.Read(first.Handle);
        var secondId = PreviewWindowIdentity.Read(second.Handle);
        Assert.IsTrue(User32.ShowWindowAsync(first.Handle, User32.SwMinimize));
        Assert.IsTrue(User32.ShowWindowAsync(second.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => DesktopThumbnail.IsMinimizedSource(first.Handle) &&
            DesktopThumbnail.IsMinimizedSource(second.Handle), TimeSpan.FromSeconds(2)));

        var cache = new DockPreviewFrameCache();
        Assert.IsNull(cache.Read(firstId));
        Assert.IsNull(cache.Read(secondId));
        Assert.IsTrue(cache.TryWarm(firstId));
        Assert.IsTrue(SpinWait.SpinUntil(() => cache.Read(firstId) is not null, TimeSpan.FromSeconds(3)));
        Assert.IsNull(cache.Read(secondId));
        Assert.IsTrue(cache.TryWarm(secondId));
        Assert.IsTrue(SpinWait.SpinUntil(() => cache.Read(secondId) is not null, TimeSpan.FromSeconds(3)));
        Assert.AreNotSame(cache.Read(firstId), cache.Read(secondId));
        Assert.IsTrue(DesktopThumbnail.IsMinimizedSource(first.Handle));
        Assert.IsTrue(DesktopThumbnail.IsMinimizedSource(second.Handle));

        Assert.IsTrue(SetWindowDisplayAffinity(second.Handle, 1));
        Assert.IsNull(cache.Read(secondId));
        Assert.IsFalse(cache.TryWarm(secondId));
        Assert.IsNotNull(cache.Read(firstId));
    }

    [TestMethod]
    public void DownsampledPreviewBlendsThinLinesRatherThanPickingSinglePixels()
    {
        const int edge = 12;
        var dc = Gdi32.CreateCompatibleDC(0);
        Assert.AreNotEqual(nint.Zero, dc);
        var bitmap = nint.Zero;
        var previous = nint.Zero;
        try
        {
            var info = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize, Width = edge, Height = -edge, Planes = 1, BitCount = 32,
            };
            bitmap = CreateDIBSection(dc, in info, Gdi32.DibRgbColors, out var bits, 0, 0);
            Assert.AreNotEqual(nint.Zero, bitmap);
            var pixels = new byte[edge * edge * 4];
            for (var y = 0; y < edge; y++)
            for (var x = 0; x < edge; x++)
            {
                var value = (byte)(((x + y) % 2 == 0 ? 110 : 0) + (x < edge / 2 ? 10 : 130));
                var i = (y * edge + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            previous = Gdi32.SelectObject(dc, bitmap);
            Assert.AreNotEqual(nint.Zero, previous);
            var frame = WindowPreviewFrame.ReadScaledFrame(dc, new PixelRect(0, 0, edge, edge), 2);
            Assert.IsNotNull(frame);
            Assert.AreEqual((2, 2), (frame.Width, frame.Height));
            Assert.IsTrue(frame.Bgra[0] is > 30 and < 95, "Left checks should be blended.");
            Assert.IsTrue(frame.Bgra[4] is > 150 and < 220, "Right checks should be blended.");
            Assert.AreEqual((byte)255, frame.Bgra[3]);
        }
        finally
        {
            if (previous != 0 && previous != -1) _ = Gdi32.SelectObject(dc, previous);
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            _ = Gdi32.DeleteDC(dc);
        }
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, in Gdi32.BitmapInfoHeader info,
        uint usage, out nint bits, nint section, uint offset);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
