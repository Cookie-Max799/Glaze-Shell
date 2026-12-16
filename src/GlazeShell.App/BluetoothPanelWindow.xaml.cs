using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace GlazeShell.App;

/// <summary>
/// Всплывающая панель Bluetooth: состояние адаптера, сопряжённые устройства и переход
/// в системные настройки. Открывается по нажатию на индикатор верхней панели. Живёт до
/// закрытия: повторный показ создаёт новый экземпляр, потому что повторный <c>Show</c>
/// скрытого окна WinUI ненадёжен.
/// </summary>
public sealed partial class BluetoothPanelWindow : Window
{
    private const int WidthDips = 340;
    private const int HeightDips = 360;

    /// <summary>
    /// Позиция прогрева: окно показывается далеко за пределами рабочего стола, чтобы
    /// состав и Acrylic подключились, а пользователь ничего не увидел.
    /// </summary>
    private const int OffscreenX = -30000;
    private const int OffscreenY = -30000;

    /// <summary>
    /// Сколько ждать подключения Acrylic при прогреве. Первый кадр окна без backdrop —
    /// чёрная подложка, и без паузы она попадала в кадр: прозрачность «появлялась»
    /// с задержкой и не совпадала с верхней полосой.
    /// </summary>
    private const int PreloadMilliseconds = 320;

    private readonly ThemeApplicator _themes;
    private readonly AdaptivePopupHeight _adaptiveHeight;
    private long _openVersion;
    private bool _busy;
    private bool _loading;
    private BluetoothState _status;
    private bool _closed;
    private bool _presented;
    private GlazeShell.Core.Theming.GlassBackdrop? _backdropSample;
    private int _preparedWidth = 1;
    private int _preparedHeight = 1;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private long _shownAtTick;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dismissTimer;
    private PanelBackdrop? _backdrop;
    private (int Transparency, global::Windows.UI.Color Tint) _backdropKey;
    private readonly AnchoredPanelState _anchor = new();
    private Task? _preparation;
    private nint _returnFocus;

    /// <summary>Панель сейчас на экране: по этому признаку плашки встают ниже неё.</summary>
    public bool IsPresented => _presented;

    internal bool IsOpenOrOpening => _anchor.WantsOpen;

    public BluetoothPanelWindow(ThemeApplicator themes)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        InitializeComponent();
        _adaptiveHeight = new AdaptivePopupHeight(this, AdaptiveContent, Root.Padding, () => _themes.ReduceMotion);
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _backdrop = _themes.CreatePanelBackdrop(PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true) as PanelBackdrop;
        SystemBackdrop = _backdrop;
        _backdropKey = _themes.GetTopBarMaterialKey();

        // Схема подписей читается по фону под панелью, а он известен только после показа
        // и раскладки: до этого ActualWidth ещё нулевой.
        Root.Loaded += (_, _) => ApplyBackdropPalette();

        // Панель забирает фокус при показе, поэтому любой клик вне её — по рабочему столу,
        // верхней панели или приложению — уводит фокус. Таймер замечает это и закрывает
        // панель: надёжнее, чем событие Deactivated, которое не всегда доставляется.
        _dismissTimer = DispatcherQueue.CreateTimer();
        _dismissTimer.Interval = TimeSpan.FromMilliseconds(120);
        _dismissTimer.Tick += (_, _) => DismissIfDeactivated();

        Closed += (_, _) =>
        {
            _closed = true;
            _dismissTimer?.Stop();
        };
    }

    /// <summary>Пересоздаёт Acrylic-фон при смене прозрачности или темы.</summary>
    public void RefreshBackdrop()
    {
        if (_closed)
        {
            return;
        }

        ApplyBackdropPalette();
        var key = _themes.GetTopBarMaterialKey();
        if (_backdropKey == key) return;
        _backdropKey = key;

        _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true);
        ApplyBackdropPalette();
    }

    private void QueueBackdropPalette() => _ = DispatcherQueue.TryEnqueue(ApplyBackdropPalette);

    private void ApplyBackdropPalette()
    {
        if (!_closed) _themes.ApplyFromSettings(Root, Root, PanelSurface.Popup, _backdropSample,
            popupGlassAvailable: _backdrop?.HasGlass == true);
    }

    /// <summary>
    /// Создаёт окно заранее: показывает его вне экрана, чтобы XAML-дерево и Acrylic
    /// подключились до первого открытия. Без прогрева первый кадр панели рисовался без
    /// backdrop — плотной чёрной подложкой, и прозрачность расходилась с верхней полосой.
    /// </summary>
    public Task PrepareAsync(double scale) =>
        _closed ? Task.CompletedTask : _preparation ??= PrepareCoreAsync(scale);

    private async Task PrepareCoreAsync(double scale)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(hwnd, useRedirectionBitmap: true);
        OverlayWindow.UseRoundedCorners(hwnd);
        OverlayWindow.SetNonActivating(hwnd, true);

        _preparedWidth = Math.Max(1, (int)Math.Round(WidthDips * scale));
        _preparedHeight = Math.Max(1, (int)Math.Round(HeightDips * scale));

        AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, _preparedWidth, _preparedHeight));
        AppWindow.Show();
        OverlayWindow.ShowWithoutActivation(hwnd);

        // Пауза нужна, чтобы контроллер Acrylic успел подключиться к цели: подключение
        // асинхронное, и без ожидания первый кадр на экране будет уже без стекла.
        await Task.Delay(PreloadMilliseconds);
    }

    /// <summary>Закрывает панель: окно уезжает за экран и остаётся готовым к следующему показу.</summary>
    public void ClosePanel(bool immediate = false, bool restorePreviousFocus = true)
    {
        if (_closed) return;
        _adaptiveHeight.Stop();
        var version = _anchor.BeginClose();
        if (version is null && (!immediate || !_presented)) return;

        _dismissTimer?.Stop();
        if (!_presented)
        {
            return;
        }

        Root.IsHitTestVisible = false;
        TopBarPopupMotion.Hide(Root, immediate || _themes.ReduceMotion, () =>
        {
            if (_closed || _anchor.WantsOpen ||
                (version is { } stamp && !_anchor.IsCurrent(stamp))) return;

            _presented = false;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var restoreFocus = restorePreviousFocus && !immediate && OverlayWindow.IsActiveWindow(hwnd) ? _returnFocus : 0;
            _returnFocus = 0;
            AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, _preparedWidth, _preparedHeight));
            if (restoreFocus != 0) OverlayWindow.RestoreForegroundWindow(restoreFocus);
        });
    }

    /// <summary>Сдвигает панель вместе с верхней полосой при её выезде или автоскрытии.</summary>
    internal int PopupAnchorX { get; private set; }

    public void ShiftBy(int deltaPx, int deltaX = 0)
    {
        if (_closed || (deltaPx == 0 && deltaX == 0) || !_presented)
        {
            return;
        }

        var bounds = AppWindow.Position;
        AppWindow.Move(new PointInt32(bounds.X + deltaX, bounds.Y + deltaPx));
        _adaptiveHeight.RequestMeasure();
    }

    private void DismissIfDeactivated()
    {
        if (_closed || !_presented)
        {
            _dismissTimer?.Stop();
            return;
        }

        // Панели нужно время получить фокус после Show: пока идёт грейс-период, не трогаем.
        if (_busy || Environment.TickCount64 - _shownAtTick <= 800)
        {
            return;
        }

        // Фокус у самой панели или в своём процессе — панель остаётся открытой.
        if (OverlayWindow.IsLeftButtonDown() || OverlayWindow.IsRightButtonDown()) return;

        if (!OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId))
        {
            return;
        }

        var panelHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == panelHwnd || processId == _ownProcessId)
        {
            return;
        }

        // Фокус на рабочем столе или в чужом приложении — панель закрывается.
        ClosePanel();
    }

    /// <summary>Показывает панель под индикатором Bluetooth.</summary>
    public async Task ShowNearIconAsync(int iconX, int popupTop, int screenLeft, int screenWidth, double scale)
    {
        if (_closed || _anchor.BeginOpen() is not { } version)
        {
            return;
        }

        await PrepareAsync(scale);
        if (_closed || !_anchor.IsCurrent(version))
        {
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!_presented && OverlayWindow.TryGetForegroundWindow(out var foreground, out _) && foreground != hwnd)
            _returnFocus = foreground;

        var width = (int)Math.Round(WidthDips * scale);
        var margin = (int)Math.Round(8 * scale);
        var x = Math.Clamp(iconX - (width / 2), screenLeft + margin, screenLeft + screenWidth - width - margin);
        var height = _adaptiveHeight.InitialHeight(width, x, popupTop, scale);
        if (!_presented && _themes.TransparencyEnabled && !_themes.HighContrast)
            _backdropSample = GlazeShell.Windows.SystemStatus.ScreenLuminance.Sample(x, popupTop, width, height);
        PopupAnchorX = x;
        AppWindow.MoveAndResize(new RectInt32(x, popupTop, width, height));
        _preparedWidth = Math.Max(1, width);
        _preparedHeight = Math.Max(1, height);
        Root.IsHitTestVisible = true;
        _presented = true;
        _adaptiveHeight.Start();
        TopBarPopupMotion.Show(Root, _themes.ReduceMotion);
        _shownAtTick = Environment.TickCount64;
        Activate();
        OverlayWindow.ActivateForInput(hwnd);
        _dismissTimer?.Start();
        ApplyBackdropPalette();

        _openVersion = version;
        SetMessage(null);
        await RefreshAsync(version);
    }

    private async Task RefreshAsync(long version, bool discover = false)
    {
        if (_closed || !_anchor.IsCurrent(version)) return;
        _loading = true;
        RefreshControls();
        StatusText.Text = discover ? "Поиск устройств…" : "Проверка состояния…";
        SubtitleText.Text = string.Empty;

        var state = await BluetoothStatusProvider.GetStateAsync();
        if (_closed || !_anchor.IsCurrent(version)) return;
        _status = state;

        var devices = state.IsEnabled ? await BluetoothStatusProvider.GetPanelDevicesAsync(discover) : [];
        if (_closed || !_anchor.IsCurrent(version)) return;

        var connected = devices.Count(d => d.IsConnected);
        StatusText.Text = !state.HasAdapter ? "Bluetooth недоступен" : !state.IsEnabled ? "Bluetooth выключен" :
            connected > 0 ? $"Bluetooth включён · подключено {connected}" : "Bluetooth включён";
        SubtitleText.Text = !state.HasAdapter ? "Адаптер не найден или служба выключена" : !state.IsEnabled
            ? "Включите Bluetooth, чтобы увидеть устройства"
            : discover ? "Выберите устройство для сопряжения" : "Сопряжённые устройства";
        EmptyText.Text = !state.IsEnabled ? "Список недоступен" :
            discover ? "Устройства не найдены" : "Нет сопряжённых устройств";
        EmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DevicesList.ItemsSource = devices.Select(device => new DeviceRow(device, device.Name,
            device.IsConnected ? "Подключено · управление в Windows" :
            device.IsPaired ? "Сопряжено · подключение в Windows" :
            device.CanPair ? "Нажмите для сопряжения" : "Включите режим сопряжения на устройстве")).ToList();
        _loading = false;
        RefreshControls();
        ApplyBackdropPalette();
    }

    private sealed record DeviceRow(BluetoothPanelDevice Device, string Name, string Status)
    {
        public string AccessibleName => $"{Name}, {Status}";
    }

    private async void OnDiscover(object sender, RoutedEventArgs e)
    {
        if (_busy || _loading || !_status.IsEnabled) return;
        SetMessage(null);
        await RefreshAsync(_openVersion, discover: true);
    }

    private async void OnToggleRadio(object sender, RoutedEventArgs e)
    {
        if (_busy || _loading || !_status.HasAdapter) return;
        await RunActionAsync(() => BluetoothStatusProvider.SetEnabledAsync(!_status.IsEnabled),
            "Изменение состояния…", null);
    }

    private async void OnDeviceSelected(object sender, RoutedEventArgs e)
    {
        if (_busy || _loading || sender is not Button { Tag: DeviceRow row }) return;
        if (row.Device.IsPaired || row.Device.IsConnected)
        {
            OnOpenSettings(sender, e);
            return;
        }
        if (!row.Device.CanPair)
        {
            SetMessage("Включите режим сопряжения на выбранном устройстве и повторите поиск.");
            return;
        }

        await RunActionAsync(() => BluetoothStatusProvider.PairAsync(row.Device.Id),
            "Сопряжение… Если Windows запросит подтверждение, сравните код на обоих устройствах.",
            "Устройство сопряжено.");
    }

    private async Task RunActionAsync(Func<Task<string?>> action, string pending, string? success)
    {
        var version = _openVersion;
        _busy = true;
        SetMessage(pending);
        RefreshControls();
        string? error;
        try { error = await action(); }
        finally
        {
            _busy = false;
            if (!_closed) RefreshControls();
        }
        if (_closed || !_anchor.WantsOpen) return;
        if (_anchor.IsCurrent(version)) SetMessage(error ?? success);
        await RefreshAsync(_openVersion);
    }

    private void SetMessage(string? text)
    {
        ActionText.Text = text ?? string.Empty;
        ActionText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshControls()
    {
        var idle = !_busy && !_loading;
        RadioButton.Content = _status.IsEnabled ? "Выключить" : "Включить";
        RadioButton.IsEnabled = idle && _status.HasAdapter;
        DiscoverButton.IsEnabled = idle && _status.IsEnabled;
        DevicesList.IsHitTestVisible = idle;
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        ShellTargets.Open("ms-settings:bluetooth");
        ClosePanel();
    }
}
