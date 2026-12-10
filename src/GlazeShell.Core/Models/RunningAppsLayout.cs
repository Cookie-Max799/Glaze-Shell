namespace GlazeShell.Core.Models;

public sealed record RunningAppGroup(string Key, IReadOnlyList<WindowInfo> Windows, Application? App = null);

public static class RunningAppsLayout
{
    private static readonly HashSet<string> SystemExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "glazeshell.exe", "glazeshell.watchdog.exe", "explorer.exe", "taskmgr.exe", "applicationframehost.exe",
        "securityhealthsystray.exe", "securityhealthhost.exe", "msmpeng.exe", "msascuil.exe", "mpcmdrun.exe",
        "securityhealthservice.exe", "smartscreen.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe",
        "searchhost.exe", "systemsettings.exe", "textinputhost.exe", "nvcontainer.exe", "nvidia overlay.exe",
        "nvtray.exe", "nvcplui.exe", "radeonsoftware.exe", "amdow.exe", "amdrssrcext.exe", "atiesrxx.exe",
        "atieclxx.exe", "igfxtray.exe", "igcc.exe", "intelgraphicssoftware.exe",
    };

    public static IReadOnlyList<RunningAppGroup> Build(IEnumerable<WindowInfo> windows, int ownPid, string windowsDirectory) =>
        windows.Where(window => Include(window, ownPid, windowsDirectory))
            .OrderByDescending(window => window.IsForeground)
            .GroupBy(window => window.ExecutablePath!.Replace('/', '\\'), StringComparer.OrdinalIgnoreCase)
            .Take(48)
            .Select(group => new RunningAppGroup(group.Key, group.Take(24).ToArray()))
            .ToArray();

    public static IReadOnlyDictionary<string, Application> IndexCatalog(IEnumerable<Application> catalog, string windowsDirectory)
    {
        var apps = new Dictionary<string, Application>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in catalog)
        {
            if (!app.IsSystemApplication && app.ExecutablePath is { } path &&
                IncludeApplicationPath(path, windowsDirectory))
                apps.TryAdd(path.Replace('/', '\\'), app);
        }
        return apps;
    }

    public static IReadOnlyList<RunningAppGroup> AddBackground(
        IReadOnlyList<RunningAppGroup> open, IEnumerable<Application> catalog, IReadOnlySet<string> activePaths, string windowsDirectory) =>
        AddBackground(open, IndexCatalog(catalog, windowsDirectory), activePaths);

    public static IReadOnlyList<RunningAppGroup> AddBackground(
        IReadOnlyList<RunningAppGroup> open, IReadOnlyDictionary<string, Application> apps, IReadOnlySet<string> activePaths)
    {
        var visible = open.Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return open.Select(group => group with { App = apps.GetValueOrDefault(group.Key) })
            .Concat(apps.Where(pair => !visible.Contains(pair.Key) && activePaths.Contains(pair.Key))
                .OrderBy(pair => pair.Value.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(pair => new RunningAppGroup(pair.Key, [], pair.Value)))
            .Take(48).ToArray();
    }

    private static bool Include(WindowInfo window, int ownPid, string windowsDirectory)
    {
        if (!QuickAccessEntry.IncludeRunningWindow(window, ownPid, windowsDirectory)) return false;
        return IncludeApplicationPath(window.ExecutablePath!, windowsDirectory);
    }

    public static bool IncludeApplicationPath(string candidate, string windowsDirectory)
    {
        var path = candidate.Replace('/', '\\');
        var system = windowsDirectory.Replace('/', '\\').TrimEnd('\\');
        if (system.Length > 0 && path.StartsWith(system + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var executable = path[(path.LastIndexOf('\\') + 1)..];
        return !path.StartsWith(@"\\", StringComparison.Ordinal) &&
            !SystemExecutables.Contains(executable) &&
            !path.Contains(@"\Microsoft\Windows Defender\", StringComparison.OrdinalIgnoreCase) &&
            !path.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) &&
            !path.Contains(@"\DriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase);
    }
}
