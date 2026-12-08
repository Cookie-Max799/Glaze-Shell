using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Lifecycle;

/// <summary>
/// Владение named mutex первого экземпляра приложения. Lease обязан быть освобождён
/// на том же потоке, на котором был получен, и только после того, как остальные
/// службы уже остановлены: освобождение мутекса делает возможным запуск нового
/// экземпляра, поэтому мутекс освобождается последним при завершении.
/// </summary>
public sealed class SingleInstanceLease : IDisposable
{
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private Mutex? _mutex;

    internal SingleInstanceLease(Mutex mutex) => _mutex = mutex;

    public void Dispose()
    {
        var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex is null)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId == _ownerThreadId)
        {
            mutex.ReleaseMutex();
        }

        mutex.Dispose();
    }
}

/// <summary>
/// Единая точка single-instance: первый экземпляр держит named mutex весь срок жизни,
/// повторный запуск активирует существующее окно и не создаёт второго экземпляра.
/// </summary>
public static class SingleInstanceHelper
{
    private const string DefaultMutexName = "GlazeShell.SingleInstance.v1";

    private const string MainWindowProperty = "GlazeShell.MainWindow";

    public static void MarkMainWindow(nint hwnd) => _ = User32.SetPropW(hwnd, MainWindowProperty, 1);

    public static void UnmarkMainWindow(nint hwnd) => _ = User32.RemovePropW(hwnd, MainWindowProperty);

    public static SingleInstanceLease? Acquire(string mutexName = DefaultMutexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        var mutex = new Mutex(initiallyOwned: false, mutexName, out _);

        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // Предыдущий владелец завершился без освобождения: мутекс переходит к нам,
            // и запуск считается первым — приложение стартует, а не молча выходит.
            acquired = true;
        }

        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }

        return new SingleInstanceLease(mutex);
    }

    public static void ActivateExistingInstance()
    {
        var hwnd = FindMainWindow();
        if (hwnd == 0)
        {
            RequestShowMainWindow();
            return;
        }

        _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
        {
            return;
        }

        _ = User32.AllowSetForegroundWindow(processId);
        if (!TrayIcon.TryRequestOpen(processId))
        {
            BringToForeground(hwnd);
        }
    }

    internal static nint FindMainWindow()
    {
        var ownPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(ownPath))
        {
            return 0;
        }

        nint found = 0;
        User32.EnumWindows((hwnd, parameter) =>
        {
            if (User32.GetPropW(hwnd, MainWindowProperty) == 0)
            {
                return true;
            }

            _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
            if (processId != 0 && IsOwnProcess(processId, ownPath))
            {
                found = hwnd;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Восстанавливает окно из свёрнутого состояния и пытается вывести его на передний
    /// план. Фокус — best-effort: при foreground lock система может отклонить перевод,
    /// и это не ошибка. Повторный запуск и значок трея используют один и тот же путь.
    /// </summary>
    public static void BringToForeground(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        var showCommand = User32.IsIconic(hwnd) ? User32.SwRestore : User32.SwShow;
        _ = User32.ShowWindowAsync(hwnd, showCommand);
        _ = User32.SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Просит работающий экземпляр показать главное окно. Сообщение широковещательное,
    /// поэтому его получает скрытое окно значка трея: обычные окна приложения в этот
    /// момент могут быть невидимы.
    /// </summary>
    private static void RequestShowMainWindow()
    {
        var message = User32.RegisterWindowMessage(TrayIcon.ActivationMessageName);

        if (message != 0)
        {
            _ = User32.PostMessage(User32.HwndBroadcast, message, 0, 0);
        }
    }

    private static bool IsOwnProcess(uint processId, string ownPath)
    {
        if (processId == (uint)Environment.ProcessId)
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return string.Equals(process.MainModule?.FileName, ownPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
