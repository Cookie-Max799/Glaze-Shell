using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GlazeShell.Core.Discovery;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Applications;

public sealed class WindowsApplicationLauncher : IApplicationLauncher
{
    private const uint NoErrorDialog = 0x00004004;
    private const int ErrorElevationRequired = 740;
    private const int CloseTimeoutMilliseconds = 15000;
    private const int ForceStopTimeoutMilliseconds = 3000;
    private const int RestartDelayMilliseconds = 350;

    private static readonly TimeSpan ClosePollInterval = TimeSpan.FromMilliseconds(120);

    private readonly IApplicationManager _applications;
    private readonly IProcessInspector _processes;
    private readonly Action<string>? _reportLaunchFailure;

    public WindowsApplicationLauncher(
        IApplicationManager applications,
        IProcessInspector processes,
        Action<string>? reportLaunchFailure = null)
    {
        ArgumentNullException.ThrowIfNull(applications);
        ArgumentNullException.ThrowIfNull(processes);

        _applications = applications;
        _processes = processes;
        _reportLaunchFailure = reportLaunchFailure;
    }

    public Task<ApplicationLaunchResult> LaunchAsync(string applicationId, CancellationToken cancellationToken = default) =>
        LaunchAsync(applicationId, requestedMinimized: false, cancellationToken);

    public Task<ApplicationLaunchResult> LaunchForWindowMotionAsync(string applicationId, CancellationToken cancellationToken = default) =>
        LaunchAsync(applicationId, requestedMinimized: true, cancellationToken);

    private async Task<ApplicationLaunchResult> LaunchAsync(string applicationId, bool requestedMinimized,
        CancellationToken cancellationToken)
    {
        var application = await ResolveAsync(applicationId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var result = application switch
        {
            null => ApplicationLaunchResult.Failure($"Unknown application '{applicationId}'."),
            { ApplicationUserModelId: { Length: > 0 } appUserModelId } => LaunchMsix(application, appUserModelId),
            { ExecutablePath.Length: > 0 } => LaunchWin32(application, requestedMinimized),
            _ => ApplicationLaunchResult.Failure($"Application '{application.Name}' has no launch identity."),
        };

        if (result.Error is { } error) _reportLaunchFailure?.Invoke(error);
        return result;
    }

    public async Task<bool> IsRunningAsync(string applicationId, CancellationToken cancellationToken = default)
    {
        var application = await ResolveAsync(applicationId, cancellationToken).ConfigureAwait(false);

        if (application is null)
        {
            return false;
        }

        // Состояние процесса определяется по исполняемому файлу, а для MSIX — по каталогу
        // установки пакета, где живёт исполняемый файл приложения. Каталог определяется
        // разбором пути процесса (WindowsApps\<PackageFullName>), а не по значению из
        // реестра: для bundle-пакетов реестр указывает на neutral-вариант. Проверка по AUMID
        // не используется: она потребовала бы COM-вызова для каждого процесса (а
        // IApplicationActivationManager здесь создаётся на отдельном STA-потоке), что
        // несопоставимо дороже проверки по пути.
        return FindProcesses(application).Count > 0;
    }


    public async Task<bool> CloseAsync(string applicationId, CancellationToken cancellationToken = default)
    {
        var application = await ResolveAsync(applicationId, cancellationToken).ConfigureAwait(false);

        if (application is null)
        {
            return false;
        }

        var processes = FindProcesses(application);

        if (processes.Count == 0)
        {
            return false;
        }

        foreach (var processId in processes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryClose(processId);
        }

        PostCloseToWindows(processes);

        return await WaitForExitAsync(applicationId, CloseTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TerminateAsync(string applicationId, CancellationToken cancellationToken = default)
    {
        var application = await ResolveAsync(applicationId, cancellationToken).ConfigureAwait(false);

        if (application is null)
        {
            return false;
        }

        var targets = CollectTerminationTargets(application);

        if (targets.Count == 0)
        {
            return false;
        }

        foreach (var processId in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KillProcessTree(processId);
        }

        return await WaitForExitAsync(applicationId, ForceStopTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ApplicationLaunchResult> RestartAsync(string applicationId, CancellationToken cancellationToken = default)
    {
        // Сначала вежливое закрытие: приложение успевает сохранить данные. Если оно
        // не завершилось (многопроцессные приложения вроде Acrobat держат фоновые
        // процессы), остатки снимаются принудительно — иначе перезапуск поднял бы
        // второй экземпляр рядом с незакрытым первым.
        var closed = await CloseAsync(applicationId, cancellationToken).ConfigureAwait(false);

        if (!closed)
        {
            await TerminateAsync(applicationId, cancellationToken).ConfigureAwait(false);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ApplicationLaunchResult.Failure("Restart was cancelled.");
        }

        if (await IsRunningAsync(applicationId, cancellationToken).ConfigureAwait(false))
        {
            return ApplicationLaunchResult.Failure("The application could not be stopped for restart.");
        }

        await Task.Delay(RestartDelayMilliseconds, cancellationToken).ConfigureAwait(false);
        return await LaunchAsync(applicationId, cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyList<int> FindProcesses(Application application)
    {
        if (!string.IsNullOrWhiteSpace(application.ExecutablePath))
        {
            var exact = _processes.FindProcessesByPath(application.ExecutablePath);

            if (exact.Count > 0)
            {
                return exact;
            }

            // Приложение могло быть запущено через лаунчер (Squirrel и т.п.): настоящий
            // процесс живёт в подкаталоге каталога установки под своим именем образа, а
            // путь лаунчера из ярлыка уже не существует. Ограничение по имени образа не
            // даёт зацепить чужие процессы из общего каталога (например, git-bash у git-cmd),
            // а проверка безопасного каталога исключает системные процессы.
            if (ApplicationProcessMatcher.GetInstallDirectory(application) is { } directory
                && IsSafeInstallDirectory(directory))
            {
                var imageNames = ApplicationProcessMatcher.GetImageNames(application);

                if (imageNames.Count > 0)
                {
                    return _processes.FindProcessesByImageInDirectory(directory, imageNames);
                }
            }

            return exact;
        }

        if (!string.IsNullOrWhiteSpace(application.PackageFamilyName))
        {
            return _processes.FindProcessesByPackage(application.PackageFamilyName);
        }

        return Array.Empty<int>();
    }

    /// <summary>
    /// Собирает процессы, подлежащие принудительному завершению. Кроме процессов
    /// приложения по точному пути добиваются фоновые процессы из каталога установки
    /// (например, <c>AcroCEF.exe</c> у Acrobat): они запускаются отдельно от дерева
    /// основного процесса и иначе переживут снятие задачи.
    /// </summary>
    private HashSet<int> CollectTerminationTargets(Application application)
    {
        var targets = new HashSet<int>(FindProcesses(application));

        // Расширение по каталогу подключается только для безопасных каталогов:
        // для приложений из C:\Windows (например, notepad.exe) оно снесло бы
        // процессы всей системы.
        if (!string.IsNullOrWhiteSpace(application.ExecutablePath)
            && Path.GetDirectoryName(application.ExecutablePath) is { Length: > 0 } directory
            && IsSafeInstallDirectory(directory))
        {
            foreach (var processId in _processes.FindProcessesByDirectory(directory))
            {
                targets.Add(processId);
            }
        }

        return targets;
    }

    /// <summary>
    /// Каталог считается безопасным для расширенного завершения, если это не корень диска,
    /// не системный каталог Windows или его подкаталоги и не общий корень установки
    /// (сам корень объединяет все установленные программы, а программы живут
    /// в собственных подкаталогах).
    /// </summary>
    private static bool IsSafeInstallDirectory(string directory)
    {
        var normalized = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Корень диска (C:\) содержит все программы сразу.
        if (normalized.Length <= 3)
        {
            return false;
        }

        // C:\Windows и все его подкаталоги: расширение по каталогу здесь снесло бы
        // системные процессы (корень также должен отклоняться сам по себе).
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows) && (IsSameDirectory(normalized, windows) || IsUnderDirectory(normalized, windows)))
        {
            return false;
        }

        foreach (var root in SharedInstallRoots)
        {
            if (root.Length > 0 && IsSameDirectory(normalized, root))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string[] SharedInstallRoots =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
    ];

    private static bool IsSameDirectory(string path, string directory)
    {
        var prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return path.Length > 0 && path.Equals(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        var prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return path.Length > prefix.Length
            && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (path[prefix.Length] == Path.DirectorySeparatorChar || path[prefix.Length] == Path.AltDirectorySeparatorChar);
    }

    private static void KillProcessTree(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Процесс уже завершился или недоступен: повторная попытка ничего не изменит.
        }
    }

    private async Task<bool> WaitForExitAsync(string applicationId, int timeoutMilliseconds, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!await IsRunningAsync(applicationId, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(ClosePollInterval, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    private async Task<Application?> ResolveAsync(string applicationId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        return await _applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false);
    }

    private static bool TryClose(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.CloseMainWindow();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    private static void PostCloseToWindows(IReadOnlyList<int> processIds)
    {
        var targetProcesses = new HashSet<int>(processIds);

        // CloseMainWindow() находит только «главное» окно процесса. Некоторые приложения
        // (например, Acrobat) держат UI в отдельном top-level окне, поэтому дополнительно
        // отправим WM_CLOSE каждому видимому окну процесса — это гарантирует, что запрос
        // на закрытие дойдёт до приложения, даже если главное окно не нашлось.
        User32.EnumWindows((hwnd, parameter) =>
        {
            _ = User32.GetWindowThreadProcessId(hwnd, out uint processId);

            if (targetProcesses.Contains((int)processId))
            {
                _ = User32.PostMessage(hwnd, User32.WmClose, 0, 0);
            }

            return true;
        }, 0);
    }

    private static ApplicationLaunchResult LaunchMsix(Application application, string applicationUserModelId)
    {
        try
        {
            var processId = ComApartment.Run(() =>
            {
                var manager = ShellIdentifiers.CreateInstance<IApplicationActivationManager>(
                    in ShellIdentifiers.ClassApplicationActivationManager,
                    in ShellIdentifiers.InterfaceIApplicationActivationManager,
                    Ole32.ClsctxInProcServer | Ole32.ClsctxLocalServer);

                var arguments = string.IsNullOrWhiteSpace(application.Arguments) ? null : application.Arguments;
                var result = manager.ActivateApplication(applicationUserModelId, arguments, NoErrorDialog, out var pid);

                if (result < 0)
                {
                    Marshal.ThrowExceptionForHR(result);
                }

                return pid;
            });

            return ApplicationLaunchResult.Success(processId == 0 ? null : unchecked((int)processId));
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or NotSupportedException or ArgumentException)
        {
            return ApplicationLaunchResult.Failure(string.Create(
                CultureInfo.InvariantCulture,
                $"ActivateApplication failed for '{application.Name}': {exception.Message}"));
        }
    }

    private static ApplicationLaunchResult LaunchWin32(Application application, bool requestedMinimized)
    {
        var executablePath = application.ExecutablePath!;

        try
        {
            if (!File.Exists(executablePath))
            {
                return ApplicationLaunchResult.Failure(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Target '{executablePath}' does not exist."));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ApplicationLaunchResult.Failure(string.Create(
                CultureInfo.InvariantCulture,
                $"Target '{executablePath}' is not accessible: {exception.Message}"));
        }

        try
        {
            requestedMinimized &= string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase);
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                CreateNoWindow = false,
                WindowStyle = requestedMinimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
                WorkingDirectory = ResolveWorkingDirectory(application, executablePath),
            };

            if (!string.IsNullOrWhiteSpace(application.Arguments))
            {
                startInfo.Arguments = application.Arguments;
            }

            Process? started;
            try
            {
                started = Process.Start(startInfo);
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == ErrorElevationRequired)
            {
                startInfo.UseShellExecute = true;
                startInfo.WindowStyle = ProcessWindowStyle.Normal;
                requestedMinimized = false;
                started = Process.Start(startInfo);
            }

            using var process = started;
            if (process is null)
            {
                return ApplicationLaunchResult.Failure($"'{application.Name}' did not start a process.");
            }

            var processId = process.Id;
            _ = User32.AllowSetForegroundWindow((uint)processId);
            return ApplicationLaunchResult.Success(processId, requestedMinimized);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException or NotSupportedException)
        {
            return ApplicationLaunchResult.Failure(string.Create(
                CultureInfo.InvariantCulture,
                $"Launching '{application.Name}' failed: {exception.Message}"));
        }
    }

    private static string ResolveWorkingDirectory(Application application, string executablePath)
    {
        if (!string.IsNullOrWhiteSpace(application.WorkingDirectory) && Directory.Exists(application.WorkingDirectory))
        {
            return application.WorkingDirectory;
        }

        var directory = Path.GetDirectoryName(executablePath);
        return !string.IsNullOrEmpty(directory) && Directory.Exists(directory) ? directory : Environment.CurrentDirectory;
    }
}

