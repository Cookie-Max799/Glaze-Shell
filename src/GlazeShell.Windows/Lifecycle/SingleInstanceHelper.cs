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
        if (hwnd != 0)
        {
            _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
            if (processId != 0)
            {
                _ = User32.AllowSetForegroundWindow(processId);
            }

            BringToForeground(hwnd);
        }

        RequestShowMainWindow();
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

        if (User32.IsIconic(hwnd))
        {
            _ = User32.ShowWindowAsync(hwnd, User32.SwRestore);
        }

        // Окно могло быть скрыто в трей (AppWindow.Hide): показываем его явно, иначе
        // последующая активация работает с невидимым окном, и пользователь видит только
        // звук ошибки.
        _ = User32.ShowWindowAsync(hwnd, User32.SwShow);

        // Поднимаем окно в верх обычного слоя: даже если активация не удалась,
        // главное окно окажется поверх остальных и его можно будет выбрать.
        _ = User32.SetWindowPos(
            hwnd,
            User32.HwndTop,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate | User32.SwpShowWindow);

        var foreground = User32.GetForegroundWindow();
        var currentThread = Kernel32.GetCurrentThreadId();
        var foregroundThread = foreground == 0
            ? 0
            : User32.GetWindowThreadProcessId(foreground, out _);

        var attached = foregroundThread != 0 &&
                       foregroundThread != currentThread &&
                       !User32.IsHungAppWindow(foreground) &&
                       User32.AttachThreadInput(currentThread, foregroundThread, true);

        try
        {
            _ = User32.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                _ = User32.AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        if (User32.GetForegroundWindow() == hwnd)
        {
            return;
        }

        // Foreground lock всё ещё не пустил окно: временно поднимаем его в topmost,
        // затем возвращаем в обычный слой и просим оболочку переключиться на него.
        // SwitchToThisWindow не показывает системный звук отказа, в отличие от повторного
        // SetForegroundWindow.
        _ = User32.SetWindowPos(
            hwnd,
            User32.HwndTopmost,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate | User32.SwpShowWindow);
        _ = User32.SetWindowPos(
            hwnd,
            User32.HwndNotTopmost,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate | User32.SwpShowWindow);

        User32.SwitchToThisWindow(hwnd, true);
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
