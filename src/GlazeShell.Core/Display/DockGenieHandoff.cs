namespace GlazeShell.Core.Display;

public static class DockGenieHandoff
{
    public const int NativeMinimizeOverlapMs = 64;
    public const int MaximumNativeMinimizeStartAgeMs = 112;
    public const int RestoreSettleMs = 335;
    public const int PlacementSettleMs = 240;

    public static bool TryMinimizeFrame(double elapsedMs, bool nativeAnimation,
        out double progress, out double opacity)
    {
        progress = Math.Clamp(elapsedMs / WindowGenieMotion.DurationMs, 0, 1);
        // The system transition has already started. Blend into it instead of
        // waiting for it to end and then starting a second visible movement.
        opacity = nativeAnimation ? .18 + .82 * Math.Clamp(elapsedMs / NativeMinimizeOverlapMs, 0, 1) : 1;
        return progress < 1 && opacity > 0;
    }

    public static bool ShouldReleaseRestoreFrame(double sinceRequestMs, double? sinceReadyMs, bool nativeAnimation)
    {
        // Keep one opaque last frame. Crossfading here reveals two title bars while
        // Windows is still restoring the real window under the last Genie frame.
        const double maximumMs = 420;
        const double compositorFrameMs = 64;
        return sinceRequestMs >= maximumMs ||
            (sinceReadyMs >= compositorFrameMs &&
             sinceRequestMs >= (nativeAnimation ? RestoreSettleMs : compositorFrameMs));
    }

    public static bool ShouldRetryLandingFocus(double sinceRequestMs, bool targetReady, bool originUnchanged,
        bool sameInput, bool alreadyTried)
    {
        // The native restore has a chance to take foreground first. Once any
        // new input or unrelated foreground appears, let the user take over.
        return !alreadyTried && targetReady && originUnchanged && sameInput && sinceRequestMs is >= 24 and <= 240;
    }
    public static bool IsSamePlacement(int ax, int ay, int aw, int ah, int bx, int by, int bw, int bh)
    {
        // A compositor's visible frame can omit the invisible resize margins.
        const int invisibleBorderTolerance = 20;
        return Math.Abs((long)ax - bx) <= invisibleBorderTolerance &&
            Math.Abs((long)ay - by) <= invisibleBorderTolerance &&
            Math.Abs((long)ax + aw - bx - bw) <= invisibleBorderTolerance &&
            Math.Abs((long)ay + ah - by - bh) <= invisibleBorderTolerance;
    }
}
