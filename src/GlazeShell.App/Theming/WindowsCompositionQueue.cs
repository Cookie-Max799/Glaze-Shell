using System.Runtime.InteropServices;
using Windows.System;

namespace GlazeShell.App.Theming;

internal static class WindowsCompositionQueue
{
    [ThreadStatic]
    private static DispatcherQueueController? _controller;

    internal static bool OwnsCurrentThread => _controller is not null;

    internal static void EnsureOnCurrentThread()
    {
        if (DispatcherQueue.GetForCurrentThread() is not null) return;
        var uiQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("The WinUI dispatcher is unavailable.");
        var options = new QueueOptions(Marshal.SizeOf<QueueOptions>(), 2, 0);
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out var abi));
        try { _controller = WinRT.MarshalInterface<DispatcherQueueController>.FromAbi(abi); }
        finally { if (abi != 0) _ = Marshal.Release(abi); }
        if (_controller is not { } controller)
            throw new InvalidOperationException("The Windows composition dispatcher could not be created.");

        uiQueue.ShutdownStarting += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try { await controller.ShutdownQueueAsync(); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { System.Diagnostics.Trace.WriteLine($"Windows composition dispatcher could not shut down: {exception.Message}"); }
            finally
            {
                _controller = null;
                deferral.Complete();
            }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct QueueOptions(int Size, int ThreadType, int ApartmentType);

    [DllImport("CoreMessaging.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
}
