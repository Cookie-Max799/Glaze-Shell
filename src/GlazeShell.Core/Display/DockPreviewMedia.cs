namespace GlazeShell.Core.Display;

public static class DockPreviewMedia
{
    // A successful DWM registration for a minimized window can still deliver a black surface.
    public static bool UseLiveThumbnail(bool eligible, bool minimized) => eligible && !minimized;
}
