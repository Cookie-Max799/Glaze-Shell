using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Shell;

/// <summary>
/// Низкоуровневый перехват клавиши Windows и сочетаний оболочки, включая Win+Tab.
/// </summary>
/// <remarks>
/// <para>
/// Пока в Glaze Shell включены панели, одиночная Win и Win+S обрабатываются оболочкой.
/// Клавиша перехватывается глобальным хуком <c>WH_KEYBOARD_LL</c>, а событие
/// <see cref="Pressed"/> позволяет приложению показать свои панели вместо системного UI.
/// </para>
/// <para>
/// Win+W перехватывается при замене панели задач. Если пока клавиша Windows удерживается
/// нажата любая другая клавиша, перехват «отпускает» клавишу: в систему отправляется
/// синтетическое нажатие <c>Win</c>, поэтому сочетания <c>Win+R</c>, <c>Win+Space</c>,
/// <c>Win+Shift+S</c> и остальные работают как обычно. Своё синтетическое событие помечено
/// меткой <c>ExtraInfo</c> и пропускается хуком; остальной ввод, включая помеченный
/// <c>LLKHF_INJECTED</c>, обрабатывается. Если драйвер тачпада вызывает представление
/// задач напрямую, клавиатурный хук этот жест не получает.
/// </para>
/// <para>
/// Хук ставится на выделенном фоновом потоке с петлёй сообщений (как у
/// <see cref="GlobalHotkey"/>): без активной петли система молча убирает хук по
/// таймауту. Блокировка включается динамически через <see cref="SetEnabled"/>.
/// </para>
/// </remarks>
public sealed class WindowsKeyInterceptor : IDisposable
{
    private const string WindowClassNamePrefix = "GlazeShellWinKey";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(2);

    private readonly User32.LowLevelKeyboardProc _keyboardProcedure;
    private readonly string _windowClassName = WindowClassNamePrefix + Guid.NewGuid().ToString("N");

    private Thread? _thread;
    private nint _hook;
    private uint _threadId;
    private int _started;
    private int _disposed;

    // Включение блокировки без блокировки: читается из хук-процедуры чужого потока
    // ввода и пишется из любого потока, поэтому без volatile не обойтись.
    private volatile bool _enabled;
    private volatile bool _replaceWidgets;
    private volatile bool _replaceTaskView;
    private readonly TaskViewKeyRouting _taskViewKeys = new();
    private nint _taskViewNavigationWindow;
    private bool _winUsedForTaskView;

    // Состояние физического нажатия Windows. Пишется и читается только из хук-потока.
    private bool _winHeld;
    private bool _winForwarded;
    private uint _handledShortcut;
    private ushort _winVirtualKey;

    /// <param name="errorHandler">Куда сообщать об исключении в обработчике <see cref="Pressed"/>.</param>
    public WindowsKeyInterceptor(Action<Exception>? errorHandler = null)
    {
        _keyboardProcedure = OnKeyboardEvent;
    }

    /// <summary>Одиночное нажатие клавиши Windows; приходит с потока хука.</summary>
    public event EventHandler? Pressed;

    /// <summary>
    /// Жест «три пальца» по тачпаду: Windows превращает его в Win+S (поиск). Событие
    /// приходит с потока хука вместо <see cref="Pressed"/>, чтобы приложение показало
    /// меню Glaze Shell, а не только панели.
    /// </summary>
    public event EventHandler? GesturePressed;

    public event EventHandler? DesktopTogglePressed;
    public event EventHandler? TaskViewPressed;
    public event Action<int>? TaskViewTabPressed;

    public void SetTaskViewNavigationWindow(nint hwnd) => Volatile.Write(ref _taskViewNavigationWindow, hwnd);

    /// <summary>
    /// Включает или выключает перехват. Пока выключено, клавиша проходит в систему
    /// как обычно; хук остаётся установленным, поэтому включение мгновенно.
    /// </summary>
    public void SetEnabled(bool enabled, bool replaceWidgets = true, bool replaceTaskView = false)
    {
        _replaceWidgets = replaceWidgets;
        _enabled = enabled;
        _replaceTaskView = replaceTaskView;

        if (!enabled && !replaceTaskView)
        {
            // Отпускание после выключения не должно считаться завершением перехваченного
            // нажатия: иначе следующее включение ждало бы «лишнего» нажатия Windows.
            _winHeld = false;
            _winForwarded = false;
            _handledShortcut = 0;
        }
    }

    /// <summary>
    /// Запускает фоновый поток и устанавливает хук. Возвращает <see langword="false"/>,
    /// если хук установить не удалось (например, запрещён политикой).
    /// </summary>
    public bool Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return Volatile.Read(ref _hook) != 0;
        }

        var ready = new ManualResetEventSlim(false);

        _thread = new Thread(() => ThreadMain(ready))
        {
            IsBackground = true,
            Name = "GlazeShell.WinKey",
        };
        _thread.Start();

        return ready.Wait(StartTimeout) && Volatile.Read(ref _hook) != 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_threadId != 0)
        {
            User32.PostThreadMessage(_threadId, User32.WmQuit, 0, 0);
        }

        _thread?.Join(TimeSpan.FromSeconds(1));
        _thread = null;
    }

    private void ThreadMain(ManualResetEventSlim ready)
    {
        try
        {
            _threadId = Kernel32.GetCurrentThreadId();

            _hook = User32.SetWindowsHookExW(
                User32.WhKeyboardLl,
                _keyboardProcedure,
                Kernel32.GetModuleHandle(null),
                0 /* глобальный хук: все потоки */);

            ready.Set();

            if (_hook == 0)
            {
                return;
            }

            while (User32.GetMessage(out var message, 0, 0, 0) > 0)
            {
                User32.TranslateMessage(ref message);
                User32.DispatchMessage(ref message);
            }
        }
        finally
        {
            if (_hook != 0)
            {
                _ = User32.UnhookWindowsHookEx(_hook);
                _hook = 0;
            }

            _threadId = 0;
        }
    }

    private nint OnKeyboardEvent(int code, nint wParam, nint lParam)
    {
        if (code < 0 || (!_enabled && !_replaceTaskView) || Volatile.Read(ref _disposed) != 0)
        {
            return User32.CallNextHookEx(_hook, code, wParam, lParam);
        }

        try
        {
            return HandleKeyboardEvent(wParam, lParam);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // Ошибка обработчика не должна ронять хук-процедуру: это заморозило бы
            // ввод всей системы.
            System.Diagnostics.Trace.WriteLine($"GlazeShell.WinKey: the hook failed. {exception}");
            return User32.CallNextHookEx(_hook, code, wParam, lParam);
        }
    }

    private nint HandleKeyboardEvent(nint wParam, nint lParam)
    {
        var input = Marshal.PtrToStructure<User32.KeyboardInput>(lParam);

        // Пропускаем только собственное синтетическое нажатие Win (метка ExtraInfo).
        // Остальной ввод, включая помеченный LLKHF_INJECTED, обрабатываем: жест тачпада
        // может приходить как сочетание клавиш.
        if (input.ExtraInfo == User32.SyntheticMarker)
        {
            return User32.CallNextHookEx(_hook, 0, wParam, lParam);
        }

        var isDown = (nint)wParam is User32.WmKeydown or User32.WmSyskeydown;
        var isUp = (nint)wParam is User32.WmKeyup or User32.WmSyskeyup;

        if (!isDown && !isUp)
        {
            return User32.CallNextHookEx(_hook, 0, wParam, lParam);
        }

        var isWin = input.VkCode is User32.VkLeftWindows or User32.VkRightWindows;

        if (isWin && isDown)
        {
            if (_winHeld)
            {
                // Автоповтор удерживаемой клавиши: меню не открывается повторно.
                return User32.LlhcBlocked;
            }

            _winHeld = true;
            _winUsedForTaskView = false;
            _winForwarded = false;
            _handledShortcut = 0;
            _winVirtualKey = (ushort)input.VkCode;
            return User32.LlhcBlocked;
        }

        if (isWin && isUp)
        {
            if (!_winHeld)
            {
                // Клавиша была нажата до включения перехвата — не мешаем системе.
                return User32.CallNextHookEx(_hook, 0, wParam, lParam);
            }

            var forwarded = _winForwarded;
            var shortcut = _handledShortcut;

            _winHeld = false;
            _winForwarded = false;
            _handledShortcut = 0;

            if (forwarded)
            {
                return User32.CallNextHookEx(_hook, 0, wParam, lParam);
            }

            if (_winUsedForTaskView) return User32.LlhcBlocked;
            if (!_enabled)
            {
                User32.PressVirtualKey(_winVirtualKey);
                return User32.CallNextHookEx(_hook, 0, wParam, lParam);
            }

            try
            {
                if (shortcut == (uint)'D')
                {
                    DesktopTogglePressed?.Invoke(this, EventArgs.Empty);
                }
                else if (shortcut != 0)
                {
                    GesturePressed?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    Pressed?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.WinKey: the press handler failed. {exception}");
            }

            // «Пуск» открывается на отпускание: без блокировки меню открылось бы.
            return User32.LlhcBlocked;
        }

        if (input.VkCode == User32.VkTab)
        {
            const int vkControl = 0x11;
            var ctrlOrAlt = (input.Flags & User32.LlkhfAltDown) != 0 ||
                User32.GetAsyncKeyState(vkControl) < 0 ||
                User32.GetAsyncKeyState(User32.VkMenu) < 0;
            var shift = User32.GetAsyncKeyState(User32.VkShift) < 0;
            var navigationWindow = Volatile.Read(ref _taskViewNavigationWindow);
            var navigationFocused = _replaceTaskView && navigationWindow != 0 &&
                User32.GetForegroundWindow() == navigationWindow;
            var winTabEligible = _replaceTaskView && _winHeld && !_winForwarded && _handledShortcut == 0;
            var action = _taskViewKeys.OnTab(isDown, winTabEligible, _winUsedForTaskView,
                navigationFocused && !_winHeld, ctrlOrAlt, shift);
            if (action == TaskViewKeyAction.Toggle)
            {
                _winUsedForTaskView = true;
                TaskViewPressed?.Invoke(this, EventArgs.Empty);
            }
            else if (action is TaskViewKeyAction.SelectNext or TaskViewKeyAction.SelectPrevious)
            {
                TaskViewTabPressed?.Invoke(action == TaskViewKeyAction.SelectPrevious ? -1 : 1);
            }
            if (action != TaskViewKeyAction.Pass) return User32.LlhcBlocked;
        }

        if (_winHeld && !_winForwarded)
        {
            if (_handledShortcut != 0)
            {
                return input.VkCode == _handledShortcut
                    ? User32.LlhcBlocked
                    : User32.CallNextHookEx(_hook, 0, wParam, lParam);
            }

            if (_enabled && isDown && (input.VkCode is User32.VkS or (uint)'D' ||
                (_replaceWidgets && input.VkCode == User32.VkW)))
            {
                _handledShortcut = input.VkCode;
                return User32.LlhcBlocked;
            }
        }

        if (_winHeld && isDown && !_winForwarded)
        {
            // Пока Win удерживается, нажата другая клавиша — это сочетание. Возвращаем
            // системе отменённое нажатие Win, чтобы сочетание сработало.
            User32.PressVirtualKey(_winVirtualKey);
            _winForwarded = true;
        }

        return User32.CallNextHookEx(_hook, 0, wParam, lParam);
    }
}
