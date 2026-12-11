using GlazeShell.Core.Models;

namespace GlazeShell.Core.Events;

public abstract record GlazeEvent;

public sealed record WindowOpened : GlazeEvent
{
    public WindowOpened(WindowInfo window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public WindowInfo Window { get; }
}

public sealed record WindowClosed : GlazeEvent
{
    public WindowClosed(WindowInfo window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public WindowInfo Window { get; }
}

public sealed record ForegroundWindowChanged : GlazeEvent
{
    public ForegroundWindowChanged(WindowInfo? window)
    {
        Window = window;
    }

    public WindowInfo? Window { get; }
}

public sealed record WindowStateChanged : GlazeEvent
{
    public WindowStateChanged(WindowInfo window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public WindowInfo Window { get; }
}

public sealed record WindowMinimizeStarted(WindowInfo Window, uint EventTime,
    System.Drawing.Rectangle? LastVisibleBounds = null) : GlazeEvent;

public sealed record WindowDestroyed(nint Handle, uint ThreadId, uint EventTime,
    System.Drawing.Rectangle? LastVisibleBounds = null, uint? HiddenAt = null) : GlazeEvent;

public sealed record ForegroundWindowHidden(nint Handle, uint ProcessId, uint ThreadId, uint EventTime,
    System.Drawing.Rectangle LastVisibleBounds) : GlazeEvent;

public sealed record ExplorerFolderChanged : GlazeEvent;

public sealed record ProcessStarted : GlazeEvent
{
    public ProcessStarted(int processId, string processName, string? executablePath = null)
    {
        ModelValidation.NonNegative(processId, nameof(processId));
        ProcessId = processId;
        ProcessName = ModelValidation.Required(processName, nameof(processName));
        ExecutablePath = ModelValidation.Optional(executablePath, nameof(executablePath));
    }

    public int ProcessId { get; }

    public string ProcessName { get; }

    public string? ExecutablePath { get; }
}

public sealed record ProcessExited : GlazeEvent
{
    public ProcessExited(int processId, string? processName = null, string? executablePath = null)
    {
        ModelValidation.NonNegative(processId, nameof(processId));
        ProcessId = processId;
        ProcessName = ModelValidation.Optional(processName, nameof(processName));
        ExecutablePath = ModelValidation.Optional(executablePath, nameof(executablePath));
    }

    public int ProcessId { get; }

    public string? ProcessName { get; }

    /// <summary>
    /// Путь к исполняемому файлу завершившегося процесса, если он был прочитан.
    /// Имя процесса и путь известны из предыдущего снимка, поэтому выход процесса
    /// можно сопоставить с приложением даже после того, как процесс уже недоступен.
    /// </summary>
    public string? ExecutablePath { get; }
}

public sealed record DisplayChanged : GlazeEvent
{
    public DisplayChanged(IEnumerable<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        Monitors = ModelValidation.Copy(monitors, nameof(monitors));
    }

    public IReadOnlyList<MonitorInfo> Monitors { get; }
}

public sealed record DesktopChanged : GlazeEvent
{
    public DesktopChanged(DesktopLayout layout)
    {
        Layout = layout ?? throw new ArgumentNullException(nameof(layout));
    }

    public DesktopLayout Layout { get; }
}

public sealed record SettingsChanged : GlazeEvent
{
    public SettingsChanged(UserSettings settings)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public UserSettings Settings { get; }
}

public sealed record ThemeChanged : GlazeEvent
{
    public ThemeChanged(Theme theme, string? previousThemeId = null)
    {
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        PreviousThemeId = previousThemeId;
    }

    public Theme Theme { get; }

    /// <summary>
    /// Идентификатор предыдущей темы; <c>null</c>, если до смены темы не было выбрано ни одной.
    /// Позволяет подписчику отличить первую установку темы от переключения.
    /// </summary>
    public string? PreviousThemeId { get; }
}

public sealed record ApplicationChanged : GlazeEvent
{
    public ApplicationChanged(IEnumerable<Application> applications)
    {
        ArgumentNullException.ThrowIfNull(applications);
        Applications = ModelValidation.Copy(applications, nameof(applications));
    }

    public IReadOnlyList<Application> Applications { get; }
}
