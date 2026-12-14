using System.Diagnostics;
using System.Runtime.InteropServices;
using GlazeShell.Core.Applications;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Shell;

public static class FileExplorer
{
    public const string DownloadsTarget = "shell:Downloads";
    private static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly Guid DownloadsFolder = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid ShellWindowsClass = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

    public static string ExecutablePath { get; } = Path.Combine(WindowsDirectory, "explorer.exe");

    public static bool IsApplication(string? path, string? appUserModelId = null) =>
        string.Equals(path, ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
        SystemIconCatalog.Resolve(appUserModelId) == "explorer";

    public static bool HostsWindow(WindowInfo window) =>
        window.ExecutablePath is { } path
            ? IsApplication(path)
            : string.Equals(window.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);

    public static bool IsFolderWindow(WindowInfo window) =>
        HostsWindow(window) &&
        NativeWindowEnumerator.TryParseId(window.Id, out var hwnd) &&
        User32.GetWindowThreadProcessId(hwnd, out var pid) != 0 &&
        pid == window.ProcessId &&
        IsFolderWindowClass(User32.GetWindowClassName(hwnd));

    internal static bool IsFolderWindowClass(string windowClass) =>
        windowClass is "CabinetWClass" or "ExploreWClass";

    internal static ProcessStartInfo CreateOpenRequest(string target = "shell:MyComputerFolder") => new()
    {
        FileName = target,
        UseShellExecute = true,
    };

    public static void Open()
    {
        using var request = Process.Start(CreateOpenRequest());
    }

    public static void OpenDownloads(bool requestMinimized = false)
    {
        var startInfo = CreateOpenRequest(DownloadsTarget);
        if (requestMinimized) startInfo.WindowStyle = ProcessWindowStyle.Minimized;
        using var request = Process.Start(startInfo);
    }

    public static Task<IReadOnlyList<WindowInfo>?> FindDownloadsWindowsAsync() => Task.Run(() =>
    {
        try { return ComApartment.Run(FindDownloadsWindows); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Explorer: Downloads lookup failed. {exception.GetType().Name}");
            return null;
        }
    });

    public static string? TryGetDownloadsDirectory()
    {
        var result = Shell32.SHGetKnownFolderPath(in DownloadsFolder, Shell32.KfFlagDefault, 0, out var pointer);
        try { return result >= 0 ? Marshal.PtrToStringUni(pointer) : null; }
        finally { ComApartment.CoTaskMemFree(pointer); }
    }

    private static IReadOnlyList<WindowInfo>? FindDownloadsWindows()
    {
        var downloads = TryGetDownloadsDirectory();

        var shellWindowsType = Type.GetTypeFromCLSID(ShellWindowsClass);
        if (shellWindowsType is null || Activator.CreateInstance(shellWindowsType) is not { } shellWindows)
            return null;

        try
        {
            dynamic windows = shellWindows;
            var count = (int)windows.Count;
            var found = new Dictionary<nint, WindowInfo>();
            for (var index = 0; index < count; index++)
            {
                object? entry = null;
                try
                {
                    entry = windows.Item(index);
                    if (entry is null) continue;
                    dynamic browser = entry;
                    if (!IsDownloadsLocation((string?)browser.LocationURL, downloads)) continue;
                    var hwnd = (nint)(long)browser.HWND;
                    if (found.ContainsKey(hwnd) || !IsFolderWindowClass(User32.GetWindowClassName(hwnd)) ||
                        !User32.IsWindowVisible(hwnd) ||
                        (Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out var cloaked, sizeof(int)) >= 0 && cloaked != 0) ||
                        NativeWindowEnumerator.Read(hwnd, includeProcess: true) is not { } candidate ||
                        !IsFolderWindow(candidate)) continue;

                    found.Add(hwnd, candidate);
                }
                catch (Exception exception) when (exception is COMException or InvalidCastException or
                                                   Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    Trace.WriteLine($"GlazeShell.Explorer: Shell window skipped. {exception.GetType().Name}");
                }
                finally
                {
                    if (entry is not null && Marshal.IsComObject(entry)) _ = Marshal.ReleaseComObject(entry);
                }
            }
            return found.Values.ToArray();
        }
        finally { _ = Marshal.ReleaseComObject(shellWindows); }
    }

    internal static bool IsDownloadsLocation(string? location, string? downloads) =>
        string.Equals(location, DownloadsTarget, StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrEmpty(downloads) && Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile &&
         string.Equals(Path.TrimEndingDirectorySeparator(uri.LocalPath), Path.TrimEndingDirectorySeparator(downloads),
             StringComparison.OrdinalIgnoreCase));
}
