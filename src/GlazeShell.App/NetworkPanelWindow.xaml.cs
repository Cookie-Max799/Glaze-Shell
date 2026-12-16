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
/// Всплывающая панель Wi-Fi: текущее подключение, видимые сети и переход в системные
/// настройки. Открывается по нажатию на индикатор сети верхней панели. Живёт до закрытия:
/// повторный показ создаёт новый экземпляр, потому что повторный <c>Show</c> скрытого
/// окна WinUI ненадёжен.
/// </summary>
public sealed partial class NetworkPanelWindow : Window
{
    private const int WidthDips = 340;
    private const int HeightDips = 438;
    private long _openVersion;
    private bool _operationInProgress;
    private bool _loading;
    private WiFiNetworkInfo? _selectedNetwork;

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

    public NetworkPanelWindow(ThemeApplicator themes)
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
            HideConnectionEditor();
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
        HideConnectionEditor();
        SetMessage(null);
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
        if (Environment.TickCount64 - _shownAtTick <= 800)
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

    /// <summary>Показывает панель под индикатором сети.</summary>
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
        await RefreshAsync(version);
        if (!_closed && _anchor.IsCurrent(version))
        {
            ApplyBackdropPalette();
        }
    }

    private async Task RefreshAsync(long version, bool scan = false)
    {
        if (_closed || !_anchor.IsCurrent(version)) return;
        _loading = true;
        RefreshControls();
        StatusText.Text = "Проверка состояния…";
        SubtitleText.Text = string.Empty;

        var state = await WiFiStatusProvider.GetStateAsync(scan: scan);
        if (_closed || !_anchor.IsCurrent(version)) return;

        StatusText.Text = state.IsConnected ? $"Подключено: {state.ConnectedName}" : "Нет подключения";
        SubtitleText.Text = state.Error is not null ? "Доступ к Wi-Fi ограничен" : state.HasAdapter
            ? "Выберите сеть для подключения или отключения"
            : "Адаптер Wi-Fi не найден";
        if (state.Error is not null && ActionText.Visibility == Visibility.Collapsed) SetMessage(state.Error);

        NetworksList.ItemsSource = state.Networks.Select(network =>
            new NetworkRow(network, network.Name, Describe(network))).ToList();

        EmptyText.Visibility = state.Networks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
        RefreshControls();
        ApplyBackdropPalette();
    }

    private sealed record NetworkRow(WiFiNetworkInfo Network, string Name, string Status)
    {
        public string AccessibleName => $"{Name}, {Status}";
    }

    private static string Describe(WiFiNetworkInfo network)
    {
        var security = !network.IsSecure ? "Открытая" : network.Authentication switch
        {
            9 => "WPA3",
            7 => "WPA2",
            _ => "Защищённая",
        };
        var connection = network.IsConnected ? "Подключено · " : network.ProfileName is not null ? "Сохранена · " : "";
        return $"{connection}{security} · сигнал {network.SignalPercent} %";
    }

    private async void OnRefreshNetworks(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress || _loading) return;
        HideConnectionEditor();
        SetMessage(null);
        await RefreshAsync(_openVersion, scan: true);
    }

    private void OnNetworkSelected(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress || _loading || sender is not Button { Tag: NetworkRow row }) return;
        HideConnectionEditor();
        SetMessage(null);
        _selectedNetwork = row.Network;
        var network = row.Network;
        SelectionText.Text = network.Name;
        ConnectionEditor.Visibility = Visibility.Visible;
        ConnectionButton.Content = network.IsConnected ? "Отключить" : "Подключить";
        ConnectionButton.IsEnabled = network.IsConnected || network.CanConnect;
        var showPassword = !network.IsConnected && network.CanEnterPassword && network.ProfileName is null;
        NetworkPassword.Visibility = showPassword ? Visibility.Visible : Visibility.Collapsed;
        OtherPasswordButton.Visibility = !network.IsConnected && network.CanEnterPassword && network.ProfileName is not null
            ? Visibility.Visible : Visibility.Collapsed;
        if (showPassword) NetworkPassword.Focus(FocusState.Programmatic);
        else ConnectionEditor.StartBringIntoView();
        if (!network.IsConnected && !network.CanConnect)
            SetMessage("Эта сеть требует профиль или корпоративные данные. Откройте параметры сети Windows.");
    }

    private void OnOtherPassword(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return;
        NetworkPassword.Visibility = Visibility.Visible;
        OtherPasswordButton.Visibility = Visibility.Collapsed;
        NetworkPassword.Focus(FocusState.Programmatic);
    }

    private void OnCancelSelection(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return;
        HideConnectionEditor();
        SetMessage(null);
    }

    private async void OnApplyConnection(object sender, RoutedEventArgs e)
    {
        if (_selectedNetwork is not { } network || _operationInProgress || _loading) return;
        var askPassword = NetworkPassword.Visibility == Visibility.Visible;
        string? password = askPassword ? NetworkPassword.Password : null;
        if (askPassword && password is not { Length: > 0 })
        {
            SetMessage("Введите пароль Wi-Fi.");
            NetworkPassword.Focus(FocusState.Programmatic);
            return;
        }

        NetworkPassword.Password = string.Empty;
        var version = _openVersion;
        _operationInProgress = true;
        RefreshControls();
        SetMessage(network.IsConnected ? "Отключение…" : "Подключение…");
        string? error;
        try
        {
            var operation = network.IsConnected
                ? WiFiStatusProvider.DisconnectAsync(network, CancellationToken.None)
                : WiFiStatusProvider.ConnectAsync(network, password, CancellationToken.None);
            password = null;
            error = await operation;
        }
        finally
        {
            _operationInProgress = false;
            if (!_closed) RefreshControls();
        }

        if (_closed || !_anchor.WantsOpen) return;
        if (_anchor.IsCurrent(version))
        {
            SetMessage(error ?? (network.IsConnected ? "Сеть отключена." : "Сеть подключена."));
            if (error is null) HideConnectionEditor();
        }
        await RefreshAsync(_openVersion);
    }

    private void HideConnectionEditor()
    {
        NetworkPassword.Password = string.Empty;
        ConnectionEditor.Visibility = Visibility.Collapsed;
        _selectedNetwork = null;
    }

    private void SetMessage(string? text)
    {
        ActionText.Text = text ?? string.Empty;
        ActionText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshControls()
    {
        var idle = !_operationInProgress && !_loading;
        RefreshButton.IsEnabled = idle;
        NetworksList.IsHitTestVisible = idle;
        ConnectionEditor.IsHitTestVisible = idle;
        if (_selectedNetwork is { } network)
            ConnectionButton.IsEnabled = idle && (network.IsConnected || network.CanConnect);
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        ShellTargets.Open("ms-settings:network-wifi");
        ClosePanel();
    }
}
