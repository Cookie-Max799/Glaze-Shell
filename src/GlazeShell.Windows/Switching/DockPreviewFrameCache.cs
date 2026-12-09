namespace GlazeShell.Windows.Switching;

public sealed class DockPreviewFrameCache
{
    private const int Capacity = 12;
    private const long LifetimeMilliseconds = 10 * 60 * 1000;
    private readonly Dictionary<PreviewWindowIdentity, (WindowPreviewFrame Frame, long StoredAt)> _frames = [];
    private Task<WindowPreviewFrame?>? _capture;
    private PreviewWindowIdentity _capturing;
    private long _captureStartedAt;

    public WindowPreviewFrame? Read(PreviewWindowIdentity identity)
    {
        CollectCompletedCapture();
        if (!_frames.TryGetValue(identity, out var saved)) return null;
        if (Environment.TickCount64 - saved.StoredAt < LifetimeMilliseconds && identity.AllowsSnapshot) return saved.Frame;
        _frames.Remove(identity);
        return null;
    }

    public void Remember(PreviewWindowIdentity identity, WindowPreviewFrame frame) =>
        Remember(identity, frame, Environment.TickCount64);

    private void Remember(PreviewWindowIdentity identity, WindowPreviewFrame frame, long capturedAt)
    {
        if (Environment.TickCount64 - capturedAt >= LifetimeMilliseconds || !identity.AllowsSnapshot ||
            (_frames.TryGetValue(identity, out var saved) && saved.StoredAt >= capturedAt)) return;
        if (_frames.Count >= Capacity && !_frames.ContainsKey(identity))
            _frames.Remove(_frames.MinBy(pair => pair.Value.StoredAt).Key);
        _frames[identity] = (frame, capturedAt);
    }

    public bool TryWarm(PreviewWindowIdentity identity)
    {
        CollectCompletedCapture();
        if (!identity.AllowsSnapshot) return false;
        var minimized = DesktopThumbnail.IsMinimizedSource(identity.Handle);
        if (!minimized && !DesktopThumbnail.CanUseLiveSource(identity.Handle)) return false;
        if (_frames.TryGetValue(identity, out var saved) &&
            Environment.TickCount64 - saved.StoredAt < (minimized ? LifetimeMilliseconds : 4000)) return true;
        if (_capture is not null) return false;

        _capturing = identity;
        _captureStartedAt = Environment.TickCount64;
        _capture = Task.Run(() => Capture(identity, minimized));
        return true;
    }

    private void CollectCompletedCapture()
    {
        if (_capture is not { IsCompletedSuccessfully: true } completed) return;
        _capture = null;
        if (completed.Result is { } frame) Remember(_capturing, frame, _captureStartedAt);
    }

    private static WindowPreviewFrame? Capture(PreviewWindowIdentity identity, bool minimized)
    {
        try
        {
            return minimized ? WindowPreviewFrame.CaptureMinimizedPreview(identity) : WindowPreviewFrame.Capture(identity);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }
}
