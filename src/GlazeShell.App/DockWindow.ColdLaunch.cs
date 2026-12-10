using System.Diagnostics;
using GlazeShell.Core.Discovery;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml.Controls;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private Task<DockTransitionFrame?>? _minimizedGenieCapture;

    private Task<bool> TryAnimateNewDownloadsAsync(Border tile, WindowInfo window) =>
        TryAnimateDockRestoreAsync(FindGenieTile(window) ?? tile, window);

    private Task<ApplicationLaunchResult> LaunchWithDockMotionAsync(Border tile, Func<Task<ApplicationLaunchResult>> launch)
    {
        try
        {
            if (CanAnimateDockGenie && tile.IsLoaded) PlayPress(tile, launching: true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: launch cue skipped. {exception.GetType().Name}");
        }
        return launch();
    }

    private DockTransitionFrame CreateColdGenieFrame(PixelRect bounds)
    {
        var ratio = Math.Min(1d, 192d / Math.Max(bounds.Width, bounds.Height));
        var width = Math.Max(1, (int)Math.Round(bounds.Width * ratio));
        var height = Math.Max(1, (int)Math.Round(bounds.Height * ratio));
        var pixels = DockColdLaunchArtwork.Create(width, height, _dockTint.R, _dockTint.G, _dockTint.B);
        return new DockTransitionFrame(bounds, new WindowPreviewFrame(width, height, pixels), null);
    }

    private async Task<DockTransitionFrame?> ReadMinimizedGenieFrameAsync(PreviewWindowIdentity window)
    {
        if (_minimizedGenieCapture is { IsCompleted: false }) return null;
        var capture = _minimizedGenieCapture = Task.Run(() =>
        {
            try
            {
                var frame = WindowPreviewFrame.CaptureMinimizedForDockTransition(window);
                return frame?.Frame.HasTransitionContent() == true ? frame : null;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                return null;
            }
        });
        return await Task.WhenAny(capture, Task.Delay(95)) == capture ? await capture : null;
    }
}
