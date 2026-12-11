using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

/// <summary>Прямоугольник в физических пикселях окна для региональной маски.</summary>
/// <param name="X">Левый край относительно окна.</param>
/// <param name="Y">Верхний край относительно окна.</param>
/// <param name="Width">Ширина.</param>
/// <param name="Height">Высота.</param>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// Скруглённый прямоугольник региональной маски с собственным радиусом: у капсул-плиток
/// радиус равен половине высоты, у popover он больше (DESIGN §4).
/// </summary>
/// <param name="Bounds">Границы в физических пикселях окна.</param>
/// <param name="CornerRadius">Радиус скругления углов.</param>
public readonly record struct PixelRegion(PixelRect Bounds, int CornerRadius);

/// <summary>
/// Настройка окна-оверлея (верхняя панель): поверх всех окон, без записи в панели задач,
/// со скруглёнными углами и возможностью показать окно без перехвата фокуса.
/// </summary>
public static class OverlayWindow
{
    private const string DesktopLayerProperty = "GlazeShell.DesktopLayer";
    private const string ToolWindowProperty = "GlazeShell.ToolWindow";

    internal static bool IsDesktopLayer(nint hwnd) => User32.GetPropW(hwnd, DesktopLayerProperty) != 0;

    internal static bool IsGlazeToolWindow(nint hwnd) => User32.GetPropW(hwnd, ToolWindowProperty) != 0;

    public static uint DoubleClickTime => User32.GetDoubleClickTime();

    public static (int Width, int Height)? ReadClientSize(nint hwnd) =>
        hwnd != 0 && User32.GetClientRect(hwnd, out var rect)
            ? (rect.Right - rect.Left, rect.Bottom - rect.Top) : null;

    public static bool ClearWindowRegion(nint hwnd) =>
        hwnd != 0 && User32.SetWindowRgn(hwnd, 0, true) != 0;

    public static bool ResizeWithoutPreservingPixels(nint hwnd, PixelRect bounds)
    {
        const uint noCopyBits = 0x0100;
        return hwnd != 0 && bounds.Width > 0 && bounds.Height > 0 &&
            User32.SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                User32.SwpNoActivate | User32.SwpNoZOrder | User32.SwpNoOwnerZOrder | noCopyBits);
    }

    public static bool SetTransparentClient(nint hwnd, bool enabled)
    {
        if (hwnd == 0 || !User32.IsWindow(hwnd)) return false;
        var region = enabled ? Gdi32.CreateRectRgn(-2, -2, -1, -1) : 0;
        if (enabled && region == 0) return false;
        try
        {
            var options = new Dwmapi.BlurBehind { Flags = enabled ? 3u : 1u, Enabled = enabled ? 1 : 0, Region = region };
            return Dwmapi.DwmEnableBlurBehindWindow(hwnd, ref options) >= 0;
        }
        finally
        {
            if (region != 0) _ = Gdi32.DeleteObject(region);
        }
    }

    public static void EnableHostBackdrop(nint hwnd)
    {
        if (hwnd == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        var enabled = 1;
        Marshal.ThrowExceptionForHR(
            Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DwmwaUseHostBackdropBrush, ref enabled, sizeof(int)));
    }

    /// <summary>
    /// Помечает окно как topmost tool-window: оно не появляется в панели задач и в Alt+Tab,
    /// всегда остаётся поверх остальных и не перекрашивается при переключении. Убираются флаги,
    /// которые могут включать DWM shadow.
    /// </summary>
    public static void MakeTopMostToolWindow(nint hwnd, bool useRedirectionBitmap = false)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = User32.SetPropW(hwnd, ToolWindowProperty, 1);
        var style = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        
        // WS_EX_APPWINDOW принудительно добавляет окно в системные переключатели,
        // поэтому не оставляем его вместе с WS_EX_TOOLWINDOW.
        style &= (nint)~(User32.WsExAppWindow | User32.WsExWindowEdge | User32.WsExDlgModalFrame);
        
        // Устанавливаем нужные флаги
        style |= (nint)(User32.WsExToolWindow | User32.WsExTopmost);
        var redirectionStyle = useRedirectionBitmap
            ? style & (nint)~User32.WsExNoRedirectionBitmap
            : style | (nint)User32.WsExNoRedirectionBitmap;
        _ = User32.SetWindowLongPtr(hwnd, User32.GwlExStyle, redirectionStyle);
        EnsureToolWindowIsHiddenFromSwitchers(hwnd);

        // Тень DWM рисуется только у окон с рамкой: без WS_CAPTION/WS_THICKFRAME
        // окно перестаёт её получать, а регион остаётся единственной видимой формой.
        var frame = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlStyle);
        frame &= (nint)~(User32.WsCaption | User32.WsThickFrame);
        User32.SetWindowLongPtr(hwnd, User32.GwlStyle, frame);

        // Тень DWM считается по прямоугольнику окна, а не по региональной маске. Пока
        // открыт popover, окно вырастает по высоте, и его тень ложится тёмной полосой
        // на всю ширину экрана — видно как линия. Скругление Win11 и тень — одно целое:
        // отключаем системное скругление, и тень по прямоугольнику исчезает. Форму окна
        // задаёт регион, поэтому собственные скругления панелей не страдают.
        var cornerPreference = Dwmapi.DwmcpDoNotRound;
        _ = Dwmapi.DwmSetWindowAttribute(
            hwnd,
            Dwmapi.DwmwaWindowCornerPreference,
            ref cornerPreference,
            sizeof(int));

        var margins = new Dwmapi.Margins { Left = 0, Right = 0, Top = 0, Bottom = 0 };
        _ = Dwmapi.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // Windows 11 обводит активное окно рамкой акцента по всему прямоугольнику. Пока
        // панель не активирована, рамки нет; при открытии popover окно становится активным
        // и рамка проступает линией во всю ширину по нижнему краю выросшего окна. Форму
        // задаёт регион, поэтому системную рамку убираем полностью.
        var borderColor = Dwmapi.DwmColorNone;
        _ = Dwmapi.DwmSetWindowAttribute(
            hwnd,
            Dwmapi.DwmwaBorderColor,
            ref borderColor,
            sizeof(int));

        // Без SWP_FRAMECHANGED система не пересчитывает рамку, и DWM продолжает рисовать
        // тень вокруг прежнего прямоугольника: она видна как тёмная полоса под окном.
        User32.SetWindowPos(
            hwnd,
            0,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoZOrder | User32.SwpNoActivate | User32.SwpFrameChanged);

        User32.SetWindowPos(
            hwnd,
            User32.HwndTopmost,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate);
    }

    /// <summary>Возвращает скрытие из переключателей, если WinUI пересоздал стили окна.</summary>
    public static void EnsureToolWindowIsHiddenFromSwitchers(nint hwnd)
    {
        if (hwnd == 0 || !IsGlazeToolWindow(hwnd)) return;

        var style = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        var hiddenStyle = (style & ~User32.WsExAppWindow) | User32.WsExToolWindow;
        if (style == hiddenStyle) return;

        _ = User32.SetWindowLongPtr(hwnd, User32.GwlExStyle, (nint)hiddenStyle);
        _ = User32.SetWindowPos(hwnd, 0, 0, 0, 0, 0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoZOrder | User32.SwpNoActivate | User32.SwpFrameChanged);
    }

    /// <summary>
    /// Включает или выключает стиль <c>WS_EX_NOACTIVATE</c>. Пока он включён, клик по окну
    /// не активирует его и не забирает фокус у активного приложения.
    /// </summary>
    public static void SetNonActivating(nint hwnd, bool nonActivating)
    {
        if (hwnd == 0)
        {
            return;
        }

        var style = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);

        style = nonActivating
            ? style | (nint)User32.WsExNoActivate
            : style & (nint)~User32.WsExNoActivate;

        User32.SetWindowLongPtr(hwnd, User32.GwlExStyle, style);
        EnsureToolWindowIsHiddenFromSwitchers(hwnd);
    }

    /// <summary>
    /// Помечает окно как tool window (не появляется в Alt+Tab) и опускает его на уровень
    /// рабочего стола (<c>HWND_BOTTOM</c>): окно остаётся под всеми обычными окнами, но
    /// над обоями. Слой Glaze на весь экран — единственное безопасное место для такого
    /// окна: полноценная замена shell требует регистрации в реестре и рискует оставить
    /// пользователя без рабочего стола при падении.
    /// </summary>
    public static void MakeDesktopLevelToolWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = User32.SetPropW(hwnd, DesktopLayerProperty, 1);
        var style = (nint)DesktopLayerExtendedStyle(User32.GetWindowLongPtr(hwnd, User32.GwlExStyle));
        User32.SetWindowLongPtr(hwnd, User32.GwlExStyle, style);

        var frame = (nint)DesktopLayerFrameStyle(User32.GetWindowLongPtr(hwnd, User32.GwlStyle));
        User32.SetWindowLongPtr(hwnd, User32.GwlStyle, frame);
        UseSquareCorners(hwnd);
        var borderColor = Dwmapi.DwmColorNone;
        _ = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DwmwaBorderColor, ref borderColor, sizeof(int));

        User32.SetWindowPos(
            hwnd,
            0,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate |
            User32.SwpNoZOrder | User32.SwpFrameChanged);
    }

    internal static long DesktopLayerExtendedStyle(long style) =>
        (style & ~(User32.WsExAppWindow | User32.WsExWindowEdge | User32.WsExDlgModalFrame
            | User32.WsExTopmost | User32.WsExClientEdge | User32.WsExStaticEdge))
            | User32.WsExToolWindow | User32.WsExNoActivate;

    internal static long DesktopLayerFrameStyle(long style) => style & ~(User32.WsCaption | User32.WsThickFrame);

    public static void EnsureDesktopLayerStyles(nint hwnd)
    {
        if (hwnd == 0) return;
        var style = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        var frame = User32.GetWindowLongPtr(hwnd, User32.GwlStyle);
        if (style != DesktopLayerExtendedStyle(style) || frame != DesktopLayerFrameStyle(frame))
            MakeDesktopLevelToolWindow(hwnd);
    }

    internal static void UnmarkDesktopLayer(nint hwnd) => _ = User32.RemovePropW(hwnd, DesktopLayerProperty);

    public static bool IsPresentedWindow(nint hwnd) =>
        hwnd != 0 && User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd) &&
        (Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0);

    public static bool IsHiddenWithoutMinimizing(nint hwnd) =>
        hwnd != 0 && User32.IsWindow(hwnd) && !User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd) &&
        (Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0);

    public static bool TryGetWindowBounds(nint hwnd, out PixelRect bounds)
    {
        if (hwnd != 0 && !User32.IsIconic(hwnd) && User32.GetWindowRect(hwnd, out var rect) &&
            rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            bounds = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return true;
        }

        bounds = default;
        return false;
    }

    public static bool TryGetRestoreBounds(nint hwnd, out PixelRect bounds)
    {
        bounds = default;
        if (hwnd == 0 || !User32.IsIconic(hwnd))
        {
            return false;
        }

        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        var monitor = User32.MonitorFromWindow(hwnd, User32.MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
        if (!User32.GetWindowPlacement(hwnd, ref placement) || !User32.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        var normal = placement.NormalPosition;
        var work = info.WorkArea;
        var screen = info.Monitor;
        var isToolWindow = (User32.GetWindowLongPtr(hwnd, User32.GwlExStyle) & User32.WsExToolWindow) != 0;
        // Non-tool windows report their normal rectangle in workspace coordinates.
        bounds = (placement.Flags & User32.WpfRestoreToMaximized) != 0
            ? new PixelRect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top)
            : new PixelRect(normal.Left + (isToolWindow ? 0 : work.Left - screen.Left),
                normal.Top + (isToolWindow ? 0 : work.Top - screen.Top),
                normal.Right - normal.Left, normal.Bottom - normal.Top);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    /// <summary>
    /// Выводит окно на передний план и отдаёт ему фокус ввода, даже если оно показано
    /// без активации. Фоновому процессу система запрещает менять активное окно, поэтому
    /// потоки временно присоединяются друг к другу (<c>AttachThreadInput</c>): без этого
    /// <c>SetForegroundWindow</c> лишь мигает кнопкой на панели задач, а строка поиска
    /// не получает клавиатуру и символы не набираются.
    /// </summary>
    /// <returns><see langword="true"/>, если окно действительно стало активным.</returns>
    public static bool ActivateForInput(nint hwnd, bool attachTarget = false, bool raise = false, bool focusTarget = true)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var foreground = User32.GetForegroundWindow();
        var currentThread = Kernel32.GetCurrentThreadId();
        var foregroundThread = foreground == 0
            ? 0
            : User32.GetWindowThreadProcessId(foreground, out _);

        var attached = foregroundThread != 0 &&
                       foregroundThread != currentThread &&
                       !User32.IsHungAppWindow(foreground) &&
                       User32.AttachThreadInput(currentThread, foregroundThread, true);

        var targetThread = attachTarget ? User32.GetWindowThreadProcessId(hwnd, out _) : 0;
        var attachedTarget = targetThread != 0 && targetThread != currentThread &&
            (!attached || targetThread != foregroundThread) &&
            !User32.IsHungAppWindow(hwnd) && User32.AttachThreadInput(currentThread, targetThread, true);
        try
        {
            if (raise)
            {
                _ = User32.SetWindowPos(hwnd, User32.HwndTop, 0, 0, 0, 0,
                    User32.SwpNoMove | User32.SwpNoSize | User32.SwpShowWindow);
            }
            _ = User32.SetForegroundWindow(hwnd);
            if (focusTarget)
            {
                _ = User32.SetFocus(hwnd);
            }
            return User32.GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attachedTarget)
            {
                _ = User32.AttachThreadInput(currentThread, targetThread, false);
            }

            if (attached)
            {
                _ = User32.AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    /// <summary>Включает системное скругление углов окна (Windows 11). На Windows 10 атрибут
    /// игнорируется, и окно остаётся прямоугольным.
    /// </summary>
    public static void UseRoundedCorners(nint hwnd)
    {
        SetCornerPreference(hwnd, Dwmapi.DwmcpRound);
    }

    /// <summary>
    /// Убирает системное скругление углов. Нужно панелям, которые примыкают к краю экрана:
    /// скруглённые углы на краю выглядели бы оторванными от края.
    /// </summary>
    public static void UseSquareCorners(nint hwnd)
    {
        SetCornerPreference(hwnd, Dwmapi.DwmcpDoNotRound);
    }

    private static void SetCornerPreference(nint hwnd, int preference)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }

    /// <summary>Поднимает окно в верхнюю часть topmost-слоя, не забирая фокус ввода.</summary>
    public static void RaiseTopMost(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = User32.SetWindowPos(
            hwnd,
            User32.HwndTopmost,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate);
    }

    /// <summary>
    /// Показывает окно, не переводя на него фокус ввода (SW_SHOWNOACTIVATE).
    /// </summary>
    public static void ShowWithoutActivation(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        User32.ShowWindow(hwnd, User32.SwShowNoActivate);
    }

    public static void HideWithoutActivation(nint hwnd) =>
        _ = User32.SetWindowPos(hwnd, 0, 0, 0, 0, 0,
            User32.SwpHideWindow | User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoZOrder | User32.SwpNoActivate);

    /// <summary>
    /// Масштаб монитора окна (1.0 при 96 DPI). Окно верхней панели задаётся в физических
    /// пикселях, поэтому его размеры умножаются на масштаб, чтобы совпасть с XAML.
    /// </summary>
    public static double GetScaleFactor(nint hwnd)
    {
        if (hwnd == 0)
        {
            return 1.0;
        }

        var dpi = User32.GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    /// <summary>Размер клиентской области окна в физических пикселях.</summary>
    public static bool TryGetClientSize(nint hwnd, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (hwnd == 0 || !User32.GetClientRect(hwnd, out var rect))
        {
            return false;
        }

        width = rect.Right - rect.Left;
        height = rect.Bottom - rect.Top;
        return width > 0 && height > 0;
    }

    /// <summary>
    /// Позиция курсора относительно клиентской области окна в физических пикселях.
    /// Нужна окнам, показанным без активации: WinUI не всегда доставляет им события ввода,
    /// поэтому позицию приходится читать глобально.
    /// </summary>
    public static bool TryGetCursorPosition(nint hwnd, out int x, out int y)
    {
        x = 0;
        y = 0;

        if (hwnd == 0
            || !User32.GetCursorPos(out var cursor)
            || !User32.GetWindowRect(hwnd, out var bounds))
        {
            return false;
        }

        x = cursor.X - bounds.Left;
        y = cursor.Y - bounds.Top;
        return true;
    }

    /// <summary>
    /// Активное окно и его процесс. Смена активного окна читается по дескриптору, смена
    /// приложения — по процессу: полное чтение окна с именем и путём выполняется только
    /// при смене, поэтому опрос раз в кадр не стоит ничего.
    /// </summary>
    public static bool TryGetForegroundWindow(out nint hwnd, out uint processId)
    {
        hwnd = User32.GetForegroundWindow();
        processId = 0;

        if (hwnd == 0)
        {
            return false;
        }

        _ = User32.GetWindowThreadProcessId(hwnd, out processId);
        return true;
    }

    /// <summary>
    /// Позиция курсора в физических пикселях экрана. Нужна панелям, которые полностью
    /// уезжают за край: окно-relative координаты у скрытого окна отрицательные, а «горячая
    /// зона» у верхней кромки экрана должна оставаться рабочей.
    /// </summary>
    public static bool TryGetCursorScreenPosition(out int x, out int y)
    {
        x = 0;
        y = 0;

        if (!User32.GetCursorPos(out var cursor))
        {
            return false;
        }

        x = cursor.X;
        y = cursor.Y;
        return true;
    }

    /// <summary>
    /// Checks the actual window under the mouse, independently of mouse capture.
    /// A child HWND of the same window is still part of the local desktop.
    /// </summary>
    public static bool IsPointerOverAnotherWindow(nint hwnd)
    {
        if (hwnd == 0 || !User32.GetCursorPos(out var cursor)) return false;
        var target = User32.WindowFromPoint(cursor);
        if (target == 0 || target == hwnd) return false;
        var root = User32.GetAncestor(target, 2 /* GA_ROOT */);
        return root != 0 && root != hwnd && !IsDesktopLayer(root) &&
            User32.GetWindowClassName(root) is not ("" or "Progman" or "WorkerW");
    }

    /// <summary>
    /// Нажата ли клавиша Windows. Состояние читается опросом, а не клавиатурным хуком:
    /// хук перехватывал бы клавишу у системы и мешал меню «Пуск».
    /// </summary>
    public static bool IsWindowsKeyDown() =>
        (User32.GetAsyncKeyState(User32.VkLeftWindows) & 0x8000) != 0 ||
        (User32.GetAsyncKeyState(User32.VkRightWindows) & 0x8000) != 0;

    /// <summary>
    /// Нажат ли Alt. Переключатель приложений проверяет это опросом как страховку: если
    /// отпускание Alt почему-то не пришло хуком, режим всё равно завершится, а не залипнет.
    /// </summary>
    public static bool IsAltKeyDown() => (User32.GetAsyncKeyState(User32.VkMenu) & 0x8000) != 0;

    /// <summary>
    /// Нажата ли левая кнопка мыши. Окно, показанное без активации, не получает нажатий
    /// в сами элементы, поэтому клик по строке поиска распознаётся по состоянию кнопки.
    /// </summary>
    public static bool IsLeftButtonDown() => (User32.GetAsyncKeyState(User32.VkLeftButton) & 0x8000) != 0;

    public static bool IsRightButtonDown() => (User32.GetAsyncKeyState(User32.VkRightButton) & 0x8000) != 0;

    public static nint WindowAtScreenPoint(int x, int y)
    {
        var hwnd = User32.WindowFromPoint(new Point { X = x, Y = y });
        return hwnd == 0 ? 0 : User32.GetAncestor(hwnd, 2 /* GA_ROOT */);
    }

    public static bool IsWindowOrOwnedBy(nint window, nint owner)
    {
        for (var depth = 0; owner != 0 && window != 0 && depth < 16; depth++)
        {
            if (window == owner) return true;
            window = User32.GetWindow(window, User32.GwOwner);
        }
        return false;
    }

    public static void KeepAbove(nint panel, nint reference)
    {
        if (panel == 0 || reference == 0 || panel == reference)
        {
            return;
        }

        var window = panel;
        for (var depth = 0; depth < 256 && window != 0; depth++)
        {
            window = User32.GetWindow(window, User32.GwPreviousWindow);
            if (window == reference)
            {
                RaiseTopMost(panel);
                return;
            }
        }
    }

    /// <summary>Окно сейчас активно, то есть получает клавиатурный ввод.</summary>
    public static bool IsActiveWindow(nint hwnd) =>
        hwnd != 0 && User32.GetForegroundWindow() == hwnd;

    /// <summary>
    /// Окно — инструментальная панель (<c>WS_EX_TOOLWINDOW</c>). По этому признаку
    /// верхняя панель и dock отличаются от обычных окон приложения: их активация не
    /// должна считаться возвратом на рабочий стол.
    /// </summary>
    public static bool IsToolWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var style = (nint)User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        return (style & (nint)User32.WsExToolWindow) != 0;
    }

    /// <summary>Возвращает фокус окну, которое было активным до открытия popover.</summary>
    public static void RestoreForegroundWindow(nint hwnd)
    {
        // Окно могло закрыться, пока popover был открыт: тогда фокус возвращать некуда.
        if (hwnd != 0 && User32.IsWindow(hwnd))
        {
            _ = User32.SetForegroundWindow(hwnd);
        }
    }

    /// <summary>
    /// Придаёт окну форму набора скруглённых прямоугольников (регион окна) в физических
    /// пикселях. Так «стеклянный» backdrop рисуется только внутри pill, а промежутки между
    /// ними пропускают рабочий стол. Возвращает <c>false</c>, если маску задать не удалось:
    /// тогда окно остаётся прямоугольным, как раньше.
    /// </summary>
    public static bool ApplyRoundedRegions(nint hwnd, IReadOnlyList<PixelRect> regions, int cornerRadius)
    {
        if (regions is null || regions.Count == 0)
        {
            return false;
        }

        var regionsWithRadius = new List<PixelRegion>(regions.Count);

        foreach (var rect in regions)
        {
            regionsWithRadius.Add(new PixelRegion(rect, cornerRadius));
        }

        return ApplyRoundedRegions(hwnd, regionsWithRadius);
    }

    /// <summary>
    /// Придаёт окну форму прямоугольника со скруглёнными <b>только верхними</b> углами:
    /// нижний край остаётся прямым, поэтому панель не парит над краем экрана, а
    /// «растворяется» в нём. Нужная форма получается объединением капсулы с нижней
    /// полосой прямоугольника высотой в радиус. Возвращает <c>false</c>, если маску
    /// задать не удалось: тогда окно остаётся прямоугольным.
    /// </summary>
    public static bool ApplyTopRoundedRegion(nint hwnd, PixelRect rect, int cornerRadius)
    {
        if (hwnd == 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }

        var radius = Math.Clamp(cornerRadius, 0, Math.Min(rect.Width, rect.Height) / 2);
        var diameter = radius * 2;

        var shape = Gdi32.CreateRoundRectRgn(
            rect.X,
            rect.Y,
            rect.X + rect.Width + 1,
            rect.Y + rect.Height + 1,
            diameter,
            diameter);

        if (shape == 0)
        {
            return false;
        }

        if (radius > 0)
        {
            // Полоса начинается там, где у капсулы заканчиваются дуги нижних углов:
            // объединение закрывает только углы, верхнее скругление не меняется.
            var band = Gdi32.CreateRectRgn(
                rect.X,
                rect.Y + rect.Height - radius,
                rect.X + rect.Width + 1,
                rect.Y + rect.Height + 1);

            if (band != 0)
            {
                _ = Gdi32.CombineRgn(shape, shape, band, Gdi32.RgnOr);
                _ = Gdi32.DeleteObject(band);
            }
        }

        // При успехе владельцем области становится система: повторно удалять её нельзя.
        if (User32.SetWindowRgn(hwnd, shape, true) == 0)
        {
            _ = Gdi32.DeleteObject(shape);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Придаёт окну форму прямоугольника со скруглёнными <b>только нижними</b> углами:
    /// верхний край остаётся прямым, поэтому верхняя панель чуть выезжает из-за экрана
    /// и «растворяется» в нём. Возвращает <c>false</c>, если маску задать не удалось.
    /// </summary>
    public static bool ApplyBottomRoundedRegion(nint hwnd, PixelRect rect, int cornerRadius)
    {
        if (hwnd == 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }

        var radius = Math.Clamp(cornerRadius, 0, Math.Min(rect.Width, rect.Height) / 2);
        var diameter = radius * 2;

        var shape = Gdi32.CreateRoundRectRgn(
            rect.X,
            rect.Y,
            rect.X + rect.Width + 1,
            rect.Y + rect.Height + 1,
            diameter,
            diameter);

        if (shape == 0)
        {
            return false;
        }

        if (radius > 0)
        {
            // Закрываем только нижние углы: полоса сверху до начала дуг нижних углов.
            var band = Gdi32.CreateRectRgn(
                rect.X,
                rect.Y,
                rect.X + rect.Width + 1,
                rect.Y + radius);

            if (band != 0)
            {
                _ = Gdi32.CombineRgn(shape, shape, band, Gdi32.RgnOr);
                _ = Gdi32.DeleteObject(band);
            }
        }

        if (User32.SetWindowRgn(hwnd, shape, true) == 0)
        {
            _ = Gdi32.DeleteObject(shape);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Формирует регион из полной полосы с нижним скруглением и дополнительных всплывающих
    /// панелей (результаты Glance, «Центр управления», календарь).
    /// </summary>
    public static bool ApplyBottomRoundedRegions(nint hwnd, PixelRect barRect, int barCornerRadius, IReadOnlyList<PixelRegion>? panels)
    {
        if (hwnd == 0 || barRect.Width <= 0 || barRect.Height <= 0)
        {
            return false;
        }

        nint combined = 0;
        var barRadius = Math.Clamp(barCornerRadius, 0, Math.Min(barRect.Width, barRect.Height) / 2);
        var diameter = barRadius * 2;

        var barShape = Gdi32.CreateRoundRectRgn(
            barRect.X,
            barRect.Y,
            barRect.X + barRect.Width + 1,
            barRect.Y + barRect.Height + 1,
            diameter,
            diameter);

        if (barShape == 0)
        {
            return false;
        }

        if (barRadius > 0)
        {
            var band = Gdi32.CreateRectRgn(
                barRect.X,
                barRect.Y,
                barRect.X + barRect.Width + 1,
                barRect.Y + barRadius);

            if (band != 0)
            {
                _ = Gdi32.CombineRgn(barShape, barShape, band, Gdi32.RgnOr);
                _ = Gdi32.DeleteObject(band);
            }
        }

        combined = barShape;

        if (panels is not null)
        {
            foreach (var region in panels)
            {
                var rect = region.Bounds;

                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                var d = Math.Max(0, region.CornerRadius) * 2;

                var part = Gdi32.CreateRoundRectRgn(
                    rect.X,
                    rect.Y,
                    rect.X + rect.Width + 1,
                    rect.Y + rect.Height + 1,
                    d,
                    d);

                if (part == 0)
                {
                    continue;
                }

                _ = Gdi32.CombineRgn(combined, combined, part, Gdi32.RgnOr);
                _ = Gdi32.DeleteObject(part);
            }
        }

        if (User32.SetWindowRgn(hwnd, combined, true) == 0)
        {
            _ = Gdi32.DeleteObject(combined);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Придаёт окну форму набора скруглённых прямоугольников, каждый со своим радиусом.
    /// Возвращает <c>false</c>, если маску задать не удалось: тогда окно остаётся прямоугольным.
    /// </summary>
    public static bool ApplyRevealCutout(nint hwnd, int width, int height, PixelRect cutout)
    {
        var shape = Gdi32.CreateRectRgn(0, 0, width, height);
        if (shape == 0) return false;
        var hole = Gdi32.CreateRectRgn(cutout.X, cutout.Y, cutout.X + cutout.Width, cutout.Y + cutout.Height);
        try
        {
            if (hole == 0 || Gdi32.CombineRgn(shape, shape, hole, Gdi32.RgnDiff) == 0 ||
                User32.SetWindowRgn(hwnd, shape, true) == 0)
                return false;

            shape = 0;
            return true;
        }
        finally
        {
            if (hole != 0) _ = Gdi32.DeleteObject(hole);
            if (shape != 0) _ = Gdi32.DeleteObject(shape);
        }
    }

    public static bool ResetRevealCutout(nint hwnd, int width, int height) =>
        ApplyRoundedRegions(hwnd, [new PixelRegion(new PixelRect(0, 0, width, height), 0)], exactRectangles: true);

    public static bool ApplyRoundedRegions(nint hwnd, IReadOnlyList<PixelRegion> regions) =>
        ApplyRoundedRegions(hwnd, regions, exactRectangles: false);

    public static bool ApplyRoundedRegion(nint hwnd, PixelRegion region, bool redraw)
        => ApplyRoundedRegion(hwnd, region, redraw, clip: null);

    public static bool ApplyRoundedRegion(nint hwnd, PixelRegion region, bool redraw, PixelRect? clip)
    {
        var rect = region.Bounds;
        if (hwnd == 0 || rect.Width <= 0 || rect.Height <= 0) return false;

        var diameter = Math.Clamp(region.CornerRadius, 0, Math.Min(rect.Width, rect.Height) / 2) * 2;
        var shape = Gdi32.CreateRoundRectRgn(rect.X, rect.Y, rect.X + rect.Width + 1,
            rect.Y + rect.Height + 1, diameter, diameter);
        if (shape == 0) return false;

        if (clip is { } visible)
        {
            var clippingRegion = Gdi32.CreateRectRgn(visible.X, visible.Y,
                visible.X + visible.Width, visible.Y + visible.Height);
            if (clippingRegion == 0)
            {
                _ = Gdi32.DeleteObject(shape);
                return false;
            }

            var result = Gdi32.CombineRgn(shape, shape, clippingRegion, Gdi32.RgnAnd);
            _ = Gdi32.DeleteObject(clippingRegion);
            if (result == 0)
            {
                _ = Gdi32.DeleteObject(shape);
                return false;
            }
        }

        if (User32.SetWindowRgn(hwnd, shape, redraw) != 0) return true;

        _ = Gdi32.DeleteObject(shape);
        return false;
    }

    public static bool ApplyRoundedRegions(nint hwnd, IReadOnlyList<PixelRegion> regions, bool exactRectangles)
    {
        if (hwnd == 0 || regions is null || regions.Count == 0)
        {
            return false;
        }

        nint combined = 0;

        foreach (var region in regions)
        {
            var rect = region.Bounds;

            if (rect.Width <= 0 || rect.Height <= 0)
            {
                continue;
            }

            var diameter = Math.Max(0, region.CornerRadius) * 2;

            var part = exactRectangles && diameter == 0
                ? Gdi32.CreateRectRgn(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height)
                : Gdi32.CreateRoundRectRgn(rect.X, rect.Y, rect.X + rect.Width + 1,
                    rect.Y + rect.Height + 1, diameter, diameter);

            if (part == 0)
            {
                continue;
            }

            if (combined == 0)
            {
                combined = part;
                continue;
            }

            _ = Gdi32.CombineRgn(combined, combined, part, Gdi32.RgnOr);
            _ = Gdi32.DeleteObject(part);
        }

        if (combined == 0)
        {
            return false;
        }

        // При успехе владельцем области становится система: повторно удалять её нельзя.
        if (User32.SetWindowRgn(hwnd, combined, true) == 0)
        {
            _ = Gdi32.DeleteObject(combined);
            return false;
        }

        return true;
    }
}
