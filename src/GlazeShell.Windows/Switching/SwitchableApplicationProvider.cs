using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

/// <summary>
/// Снимок окон для переключателя Alt+Tab.
/// </summary>
/// <remarks>
/// <para>
/// Перечисление идёт по Z-порядку окон: система отдаёт самое недавно активное окно первым,
/// поэтому при пустом MRU порядок снимка уже осмысленный. Затем MRU переставляет записи.
/// Служебные окна (панель задач, рабочий стол, оверлеи) отбрасываются по классу, стилю
/// <c>WS_EX_TOOLWINDOW</c>/<c>WS_EX_NOACTIVATE</c>, видимости и прозрачности DWM.
/// </para>
/// </remarks>
public sealed class SwitchableApplicationProvider
{
    private const int CloakedByShell = 2;
    private const int MaxWindowText = 512;
    private const int MaxClassName = 256;

    private const string ApplicationFrameClass = "ApplicationFrameWindow";
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Shell_InputSwitchTopLevelWindow",
        "Windows.UI.Core.CoreWindow",
        "ApplicationManager_DesktopShellWindow",
        "ForegroundStaging",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "XamlExplorerHostIslandWindow",
    };

    private readonly Dictionary<int, ProcessInfo> _processes = [];
    private readonly Lock _processLock = new();

    public IReadOnlyList<SwitchableWindow> Snapshot(RecentWindowOrder order)
    {
        var candidates = CollectWindows();
        PruneProcessCache(candidates.Select(candidate => candidate.ApplicationProcessId).ToHashSet());
        var windows = candidates.Select(candidate =>
        {
            var process = ResolveProcess(candidate.ApplicationProcessId);
            return candidate.ToWindow(process.Name, process.ExecutablePath, GetPreviewAspectRatio(candidate.Handle));
        }).ToArray();

        return order.Order(windows);
    }

    /// <summary>
    /// Прогревает кэш имён и путей процессов заранее, чтобы первый Alt+Tab не тратил
    /// время на чтение версий файлов. Вызывается в фоне при старте; ошибки не критичны.
    /// </summary>
    public void Warm()
    {
        try
        {
            var processes = CollectWindows()
                .Select(candidate => candidate.ApplicationProcessId)
                .Where(processId => processId > 0)
                .Distinct()
                .ToArray();

            PruneProcessCache(processes.ToHashSet());

            foreach (var processId in processes)
            {
                _ = ResolveProcess(processId);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.AltTab: warming the process cache failed. {exception}");
        }
    }

    /// <summary>
    /// Идентификатор приложения для окна. Нужен обновлению MRU по событию фокуса: событие
    /// приносит только дескриптор окна.
    /// </summary>
    public static bool TryGetGroupId(nint hwnd, out string groupId)
    {
        groupId = string.Empty;

        if (hwnd == 0 || !User32.IsWindow(hwnd) || IsShellSurface(hwnd))
        {
            return false;
        }

        _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
        groupId = ResolveGroupId(hwnd, unchecked((int)processId), out _);
        return groupId.Length > 0;
    }

    /// <summary>
    /// Окна одного приложения по его окну, в порядке Z-порядка. По этому списку Alt+`
    /// переключает окна текущего приложения.
    /// </summary>
    public static IReadOnlyList<SwitchableWindow> GetGroupWindows(nint window)
    {
        if (!TryGetGroupId(window, out var groupId))
        {
            return [];
        }

        var windows = new List<SwitchableWindow>();

        foreach (var candidate in CollectWindows())
        {
            if (string.Equals(candidate.GroupId, groupId, StringComparison.Ordinal))
            {
                windows.Add(candidate.ToWindow(string.Empty, executable: null, aspectRatio: 1.6));
            }
        }

        return windows;
    }

    internal static IReadOnlyList<(nint Handle, DesktopWindowInfo Window)> EnumerateDesktopWindows()
    {
        var windows = new List<(nint, DesktopWindowInfo)>();
        var executables = new Dictionary<int, string?>();
        _ = User32.EnumWindows((hwnd, parameter) =>
        {
            var title = GetTitle(hwnd);
            if (IsSwitchable(hwnd, title, includeOtherDesktops: true))
            {
                _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
                _ = ResolveGroupId(hwnd, unchecked((int)processId), out var applicationProcessId);
                if (!executables.TryGetValue(applicationProcessId, out var executable))
                {
                    executable = TryGetExecutablePath(applicationProcessId);
                    executables.Add(applicationProcessId, executable);
                }

                windows.Add((hwnd, new DesktopWindowInfo(title.Length == 0 ? "Окно" : title, executable, (long)hwnd)));
            }

            return true;
        }, 0);
        return windows;
    }

    public static IReadOnlyList<(nint Handle, PixelRect Bounds)> GetTransitionBackdrops(nint target, PixelRect destination)
    {
        var foreground = User32.GetForegroundWindow();
        if (target == foreground)
        {
            return [];
        }

        var backdrops = new List<(nint Handle, PixelRect Bounds)>(2);
        foreach (var candidate in CollectWindows())
        {
            var handle = (nint)candidate.Handle;
            if (handle == target || candidate.IsMinimized || !OverlayWindow.TryGetWindowBounds(handle, out var bounds) ||
                (long)bounds.Width * bounds.Height <= (long)destination.Width * destination.Height ||
                bounds.X >= destination.X + destination.Width || bounds.Y >= destination.Y + destination.Height ||
                destination.X >= bounds.X + bounds.Width || destination.Y >= bounds.Y + bounds.Height)
            {
                continue;
            }

            backdrops.Add((handle, bounds));
            if (backdrops.Count == 2)
            {
                break;
            }
        }

        return backdrops;
    }

    private static List<Candidate> CollectWindows()
    {
        var candidates = new List<Candidate>(32);

        _ = User32.EnumWindows((hwnd, parameter) =>
        {
            var title = GetTitle(hwnd);
            if (!IsSwitchable(hwnd, title))
            {
                return true;
            }

            _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
            var pid = unchecked((int)processId);
            var groupId = ResolveGroupId(hwnd, pid, out var applicationProcessId);

            candidates.Add(new Candidate(
                hwnd,
                pid,
                applicationProcessId,
                title,
                User32.IsIconic(hwnd),
                groupId));

            return true;
        }, 0);

        return candidates;
    }

    private static double GetPreviewAspectRatio(nint hwnd)
    {
        Rect bounds;
        if (User32.IsIconic(hwnd))
        {
            var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
            if (!User32.GetWindowPlacement(hwnd, ref placement)) return 1.6;
            bounds = placement.NormalPosition;
        }
        else if (Dwmapi.DwmGetWindowFrame(hwnd, Dwmapi.DwmwaExtendedFrameBounds, out bounds, Marshal.SizeOf<Rect>()) < 0 &&
                 !User32.GetWindowRect(hwnd, out bounds))
        {
            return 1.6;
        }

        return bounds.Right > bounds.Left && bounds.Bottom > bounds.Top
            ? (bounds.Right - bounds.Left) / (double)(bounds.Bottom - bounds.Top) : 1.6;
    }

    private static bool IsSwitchable(nint hwnd, string title, bool includeOtherDesktops = false)
    {
        var cloak = CloakFlags(hwnd);
        if (IsShellSurface(hwnd) || !User32.IsWindowVisible(hwnd) ||
            (cloak != 0 && !(includeOtherDesktops && cloak == CloakedByShell)))
        {
            return false;
        }

        var extendedStyle = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);

        if ((extendedStyle & (nint)(User32.WsExToolWindow | User32.WsExNoActivate)) != 0)
        {
            return false;
        }

        var className = GetClassName(hwnd);

        if (IgnoredClasses.Contains(className))
        {
            return false;
        }

        if (!User32.IsIconic(hwnd))
        {
            if (!User32.GetWindowRect(hwnd, out var bounds) ||
                bounds.Right - bounds.Left <= 0 ||
                bounds.Bottom - bounds.Top <= 0)
            {
                return false;
            }
        }

        var isAppWindow = (extendedStyle & (nint)User32.WsExAppWindow) != 0;
        var style = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlStyle);
        if (title.Length == 0 && !isAppWindow && (style & (nint)User32.WsCaption) != (nint)User32.WsCaption)
        {
            return false;
        }

        var owner = User32.GetWindow(hwnd, User32.GwOwner);
        return owner == 0 || isAppWindow ||
            ((!User32.IsWindowVisible(owner) || IsCloaked(owner)) && title.Length > 0);
    }

    /// <summary>
    /// Идентификатор приложения: процесс для обычных окон и дочерний процесс CoreWindow
    /// для UWP-рамок. Возвращает также процесс, из которого берутся имя и иконка.
    /// </summary>
    private static string ResolveGroupId(nint hwnd, int processId, out int applicationProcessId)
    {
        applicationProcessId = processId;

        if (!string.Equals(GetClassName(hwnd), ApplicationFrameClass, StringComparison.Ordinal))
        {
            return processId > 0
                ? string.Create(CultureInfo.InvariantCulture, $"pid:{processId}")
                : string.Empty;
        }

        var coreWindow = User32.FindWindowEx(hwnd, 0, CoreWindowClass, null);

        if (coreWindow != 0)
        {
            _ = User32.GetWindowThreadProcessId(coreWindow, out var coreProcessId);

            if (coreProcessId != 0)
            {
                applicationProcessId = unchecked((int)coreProcessId);
                return string.Create(CultureInfo.InvariantCulture, $"uwp:{coreProcessId}");
            }
        }

        // Дочернее окно ещё не создано: приложение всё равно должно остаться отдельной
        // иконкой, поэтому рамка становится собственной группой.
        return string.Create(CultureInfo.InvariantCulture, $"uwp:{hwnd:X}");
    }

    private ProcessInfo ResolveProcess(int processId)
    {
        lock (_processLock)
        {
            if (_processes.TryGetValue(processId, out var cached))
            {
                return cached;
            }
        }

        var name = ApplicationNameResolver.GetFriendlyName(processId);
        var path = TryGetExecutablePath(processId);
        var info = new ProcessInfo(string.IsNullOrWhiteSpace(name) ? string.Empty : name, path);

        lock (_processLock)
        {
            _processes[processId] = info;
        }

        return info;
    }

    private void PruneProcessCache(HashSet<int> alive)
    {
        lock (_processLock)
        {
            if (_processes.Count == 0)
            {
                return;
            }

            foreach (var processId in _processes.Keys.Where(id => !alive.Contains(id)).ToArray())
            {
                _processes.Remove(processId);
            }
        }
    }

    private static string? TryGetExecutablePath(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsShellSurface(nint hwnd) => OverlayWindow.IsDesktopLayer(hwnd) ||
        OverlayWindow.IsGlazeToolWindow(hwnd) || SwitcherExcludedWindow.IsExcluded(hwnd);

    private static bool IsCloaked(nint hwnd) => CloakFlags(hwnd) != 0;

    private static int CloakFlags(nint hwnd) =>
        Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out var value, sizeof(int)) >= 0 ? value : 0;

    private static string GetTitle(nint hwnd)
    {
        var buffer = new char[MaxWindowText];
        var length = User32.GetWindowText(hwnd, buffer, buffer.Length);

        return length <= 0
            ? string.Empty
            : new string(buffer, 0, Math.Min(length, buffer.Length)).Trim();
    }

    private static string GetClassName(nint hwnd)
    {
        var buffer = new char[MaxClassName];
        var length = User32.GetClassName(hwnd, buffer, buffer.Length);

        return length <= 0
            ? string.Empty
            : new string(buffer, 0, Math.Min(length, buffer.Length)).Trim();
    }

    // ApplicationFrameWindow can be owned by a different process than the app inside it.
    // The app id is for metadata, the HWND owner's id is for input/activation identity.
    internal readonly record struct Candidate(
        nint Handle,
        int OwnerProcessId,
        int ApplicationProcessId,
        string Title,
        bool IsMinimized,
        string GroupId)
    {
        public SwitchableWindow ToWindow(string fallbackTitle, string? executable, double aspectRatio)
        {
            var title = Title.Length == 0 ? fallbackTitle : Title;
            return new SwitchableWindow(Handle, string.IsNullOrWhiteSpace(title) ? "Окно" : title,
                IsMinimized, executable, aspectRatio, OwnerProcessId);
        }
    }

    private readonly record struct ProcessInfo(string Name, string? ExecutablePath);
}
