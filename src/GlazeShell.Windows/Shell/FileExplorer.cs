using System.Diagnostics;
using GlazeShell.Core.Applications;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Shell;

public static class FileExplorer
{
    private static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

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

    internal static ProcessStartInfo CreateOpenRequest() => new()
    {
        FileName = "shell:MyComputerFolder",
        UseShellExecute = true,
    };

    public static void Open()
    {
        using var request = Process.Start(CreateOpenRequest());
    }
}
