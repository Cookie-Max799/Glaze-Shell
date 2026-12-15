using System.Diagnostics;
using System.Globalization;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Configuration;
using GlazeShell.Core.Diagnostics;
using GlazeShell.Core.Discovery;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Settings;
using GlazeShell.Core.Persistence;
using GlazeShell.Core.Recovery;
using GlazeShell.Core.Services;
using GlazeShell.Data.Persistence;
using GlazeShell.Data.Recovery;
using GlazeShell.Data.Themes;
using GlazeShell.Infrastructure.Diagnostics;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.Infrastructure.System;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.DisplayManagement;
using GlazeShell.Windows.FileSystem;
using GlazeShell.Windows.Lifecycle;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.SystemEvents;
using GlazeShell.Windows.Theming;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using DesktopLayout = GlazeShell.Core.Models.DesktopLayout;

namespace GlazeShell.App;

#pragma warning disable CA1001 // App не IDisposable, ресурсы высвобождаются в Shutdown()
public partial class App : Application
{
    private const long StartGestureDebounceMilliseconds = 280;
    private long? _lastStartGesture;

    /// <summary>
    /// Пауза перед повторным закрытием поиска Windows: во время анимации открытия окно
    /// игнорирует <c>WM_CLOSE</c>, и первое сообщение пропадает.
    /// </summary>
    private static readonly TimeSpan SystemSearchDismissRetry = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Сколько раз повторить закрытие поиска Windows: окно доигрывает анимацию открытия
    /// и может появиться снова, если процесс пересоздал его после первого закрытия.
    /// </summary>
    private const int SystemSearchDismissAttempts = 5;

    private readonly FileLogger _logger;

    private readonly RecoveryCommandLineOptions _commandLine;
    private Window? _window;
    private SingleInstanceLease? _singleInstanceLease;

    /// <summary>
    /// Верхняя панель (A6) — отдельное окно. Создаётся и закрывается по настройке
    /// <see cref="GlazeShell.Core.Models.UserSettings.TopBarEnabled"/>.
    /// </summary>
    private TopBarWindow? _topBar;

    /// <summary>
    /// Плавающий dock (A1) — отдельное окно. Создаётся и закрывается по настройке
    /// <see cref="GlazeShell.Core.Models.UserSettings.DockEnabled"/>.
    /// </summary>
    private DockWindow? _dock;

    /// <summary>
    /// Проводник Glaze Shell (E1/E2) — обычное окно приложения. Создаётся лениво по
    /// первому запросу (кнопка главного окна или команда Glance) и переиспользуется,
    /// чтобы в системе не было двух проводников Glaze.
    /// </summary>
    private ExplorerWindow? _explorer;

    /// <summary>
    /// Дополнительные проводники, открытые пунктом «Открыть в новом окне». Ссылка нужна,
    /// чтобы окно не собрал сборщик мусора; удаляется при закрытии окна.
    /// </summary>
    private readonly List<ExplorerWindow> _extraExplorers = [];

    /// <summary>
    /// Окно настроек Glaze (I1) — создаётся лениво и переиспользуется.
    /// </summary>
    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// Скрытие системной панели задач, пока активен интерфейс Glaze Shell.
    /// </summary>
    private TaskbarHider? _taskbarHider;
    private bool _replaceTaskbar;
    private bool _startMenuOpen;

    /// <summary>
    /// Упреждающее скрытие системных окон (поиск, «Пуск», Widgets), открываемых жестом
    /// тачпада: скрытие запрашивается при показе или активации системного окна.
    /// </summary>
    private GestureSystemWindowSuppressor? _gestureSuppressor;

    /// <summary>
    /// Перенос оформления Glaze на Windows: акцент, режим приложений и прозрачность.
    /// Исходные значения запоминаются и возвращаются при выключении и выходе.
    /// </summary>
    private SystemAppearance? _systemAppearance;

    /// <summary>Обои рабочего стола в оформлении Glaze и их исходный снимок.</summary>
    private GlazeWallpaper? _glazeWallpaper;

    /// <summary>
    /// Безопасный слой рабочего стола Glaze: неактивирующее окно уровня рабочего стола со
    /// значками приложений. Создаётся и закрывается по настройке
    /// <see cref="GlazeShell.Core.Models.UserSettings.GlazeDesktopLayerEnabled"/>.
    /// </summary>
    private DesktopLayerWindow? _desktopLayer;

    /// <summary>
    /// Глобальная горячая клавиша <c>Ctrl K</c> (B1): открывает поиск Glance в верхней
    /// панели, даже когда приложение не в фокусе.
    /// </summary>
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _gestureHotkey;
    private GlobalHotkey? _desktopGestureHotkey;

    /// <summary>
    /// Редкая горячая клавиша восстановления интерфейса Windows (I2). Регистрируется всегда,
    /// пока она включена в настройках: это последний путь к рабочему столу, когда оболочка
    /// уже сломалась.
    /// </summary>
    private GlobalHotkey? _recoveryHotkey;


    /// <summary>
    /// Сторож восстановления (I2): отдельный процесс, который возвращает интерфейс Windows,
    /// если оболочка завершилась неожиданно.
    /// </summary>
    private Process? _watchdog;

    /// <summary>Хранилище состояния восстановления (I2).</summary>
    private RecoveryStore? _recoveryStore;

    /// <summary>
    /// Низкоуровневый перехват клавиши Windows (этап 5): активен, пока панель задач
    /// заменяется, и открывает заглушку меню «Пуск» вместо штатного меню.
    /// </summary>
    private WindowsKeyInterceptor? _winKeyInterceptor;

    /// <summary>
    /// Перехват аппаратных клавиш громкости: пока верхняя панель рисует собственный
    /// индикатор, системный не должен появляться поверх стекла.
    /// </summary>
    private VolumeKeyInterceptor? _volumeKeyInterceptor;

    /// <summary>
    /// Переключатель приложений Alt+Tab в стиле macOS: перехват клавиш, порядок MRU и
    /// панель со значками. Создаётся по настройке и живёт до выключения или выхода.
    /// </summary>
    private AppSwitcherController? _appSwitcher;
    private bool _windowOverviewVisible;
    private bool _taskViewVisible;
    private WindowTransitionWindow? _windowTransition;

    /// <summary>Заглушка меню «Пуск» (этап 5), открывающаяся клавишей Windows.</summary>
    private StartMenuWindow? _startMenu;

    /// <summary>Общий лаунчер приложений: используется и заглушкой «Пуск».</summary>
#pragma warning disable CA1859 // Интерфейс используется во многих сервисах и передаётся в конструкторы
    private IApplicationLauncher? _launcher;
#pragma warning restore CA1859

    /// <summary>Каталог приложений для списка закреплённых в заглушке «Пуск».</summary>
#pragma warning disable CA1859 // Интерфейс используется несколькими services, конкретный тип sealed не ускорит
    private IApplicationManager? _applications;
#pragma warning restore CA1859

    /// <summary>Счётчик падений оболочки (I2).</summary>
    private CrashTracker? _crashes;

    /// <summary>
    /// Работает ли оболочка в безопасном режиме (I2): без хуков и оверлеев.
    /// </summary>
    private bool _safeMode;
    private DesktopEdgeTransfer? _desktopEdgeTransfer;
    private NativeSnapUi? _nativeSnapUi;
    private MaximizeLayoutHover? _maximizeLayoutHover;

    /// <summary>
    /// Источники системных событий: в безопасном режиме не запускаются, а кнопка
    /// «Вернуть UI Glaze Shell» запускает их при выходе из него.
    /// </summary>
    private ShellEventCoordinator? _eventSources;

    /// <summary>
    /// Повторно применяет включение панелей по текущим настройкам. Нужен кнопке возврата
    /// интерфейса: локальные функции запуска недоступны обработчикам окна.
    /// </summary>
    private Action? _applyUiMode;

    private bool _eventSourcesStarted;

    private IDisposable? _settingsChangedSubscription;

    /// <summary>
    /// Подписка на смену активного окна: системный поиск, открытый жестом в обход хука,
    /// закрывается, а вместо него показывается интерфейс Glaze Shell.
    /// </summary>

    /// <summary>
    /// Повторное закрытие поиска Windows после анимации открытия. Таймер хранится
    /// в поле: без ссылки сборщик мусора может забрать его до срабатывания.
    /// </summary>
    private DispatcherQueueTimer? _searchDismissTimer;

    /// <summary>
    /// Значок Glaze Shell в области уведомлений (трей). Если система не позволила создать
    /// значок, остаётся <c>null</c>: закрытие крестиком завершит процесс как раньше.
    /// </summary>
    private TrayIcon? _trayIcon;
    private PersistingSettingsManager? _settingsManager;

    /// <summary>
    /// Активная тема хранится в поле, а не в локальной переменной: менеджер должен
    /// пережить создание окна, иначе выбор темы потерял бы подписчиков и состояние.
    /// </summary>
    private ThemeManager? _themeManager;

    public App()
    {
        _commandLine = RecoveryCommandLine.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
        _logger = new FileLogger(UserDataPaths.GetLogFilePath(GlazeShellConfiguration.CreateDefault()));
        UnhandledException += (_, args) =>
        {
            LogUnhandledException("WinUI", args.Exception, args.Message);

            // Исключение из async void в обработчике разметки не должно ронять оболочку:
            // без этой строки WinUI завершает процесс через CoreMessagingXP (0xc000027b).
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogUnhandledException("AppDomain", args.ExceptionObject as Exception, $"Terminating: {args.IsTerminating}.");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogUnhandledException("TaskScheduler", args.Exception, "An unobserved task failed.");
            args.SetObserved();
        };

        // Сторож работает отдельным процессом и не должен касаться единственного экземпляра:
        // иначе он сразу же выйдет, не дождавшись оболочки.
        if (_commandLine.WatchdogProcessId is int watchdogProcessId)
        {
            RunWatchdog(watchdogProcessId);
            return;
        }

        // Восстановление по ключу командной строки: возвращаем системный интерфейс и выходим.
        if (_commandLine.RestoreUserInterface)
        {
            RestoreUserInterfaceOnly();
            return;
        }

        _singleInstanceLease = SingleInstanceHelper.Acquire();
        if (_singleInstanceLease is null)
        {
            SingleInstanceHelper.ActivateExistingInstance();
            Environment.Exit(0);
            return;
        }

        InitializeComponent();
    }

    private void LogUnhandledException(string source, Exception? exception, string message)
    {
        try
        {
            _logger.Write(
                GlazeLogLevel.Error,
                "Crash",
                $"Source: {source}; process: {Environment.ProcessId}; thread: {Environment.CurrentManagedThreadId}; HRESULT: 0x{exception?.HResult ?? 0:X8}. {message}",
                exception);
        }
        catch (Exception loggingException)
        {
            Debug.WriteLine(loggingException);
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _logger.Write(GlazeLogLevel.Information, "App", "Application launched.");

        var performance = new PerformanceMonitor(_logger);
        var eventLatency = new EventLatencyRecorder();

        var (store, configuration) = CreateUserDataStore();
        var arrangementMarker = Path.Combine(store.RootDirectory, "window-arrangement.pending");
        DesktopEdgeTransfer.RestoreWindowArrangement(arrangementMarker);
        var nativeSnapUi = new NativeSnapUi(Path.Combine(store.RootDirectory, "native-snap-ui.json"));
        _nativeSnapUi = nativeSnapUi;

        var options = ApplicationDiscoveryOptions.Default;
        var eventManager = new EventManager(
            exception => _logger.Write(GlazeLogLevel.Error, "Events", "Unhandled event dispatch failure.", exception),
            eventLatency);

        var discovery = new ApplicationDiscoveryService(
            [new PackagedApplicationSource(), new StartMenuShortcutSource(options)],
            eventManager,
            options);

        // Отказ источника не прерывает запуск, но раньше о нём не оставалось следа:
        // предупреждения обнаружения попадают в лог, чтобы пустой список был объясним.
        discovery.DiscoveryCompleted += (_, report) => ReportDiscovery(report);

        var launcher = new WindowsApplicationLauncher(
            discovery,
            new ProcessInspector(),
            error => _logger.Write(GlazeLogLevel.Warning, "ApplicationLauncher", error));

        // Плитки заглушки «Пуск» и запуск из неё используют общий лаунчер и каталог.
        _launcher = launcher;
        _applications = discovery;

        var windowManager = new WindowManager(eventManager);
        var monitorManager = new MonitorManager(eventManager, ReportEventFailure);
        var eventSources = new ShellEventCoordinator(eventManager, windowManager, monitorManager, errorHandler: ReportEventFailure);
        _eventSources = eventSources;

        var desktopManager = new DesktopManager(eventManager, LoadLayout(store, monitorManager));

        var layoutWriter = new DesktopLayoutPersistenceWriter(store, eventManager, ReportPersistence);
        var settingsManager = new PersistingSettingsManager(store, eventManager, ReportPersistence);
        _settingsManager = settingsManager;
        ReportPersistenceStatus(settingsManager.Load());

        var settings = settingsManager.GetSettings();

        // Оформление Windows переносится из темы Glaze: снимок исходных значений лежит
        // рядом с настройками, поэтому прежний вид возвращается и после падения оболочки.
        _systemAppearance = new SystemAppearance(Path.Combine(store.RootDirectory, "system-appearance.json"));
        _glazeWallpaper = new GlazeWallpaper(
            Path.Combine(store.RootDirectory, "wallpaper"),
            Path.Combine(store.RootDirectory, "wallpaper-snapshot.json"));

        // Восстановление (I2): незавершённая прошлая сессия означает падение оболочки,
        // а несколько падений подряд включают безопасный режим.
        _safeMode = PrepareRecovery(store.RootDirectory, settings).IsSafeMode;

        _themeManager = CreateThemeManager(store, eventManager, settingsManager.GetSettings().ActiveThemeId);

        var themeApplicator = new ThemeApplicator(settingsManager, _logger);

        var window = new MainWindow(
            configuration.ApplicationName,
            discovery,
            launcher,
            windowManager,
            monitorManager,
            desktopManager,
            settingsManager,
            eventManager,
            themeApplicator);
        _window = window;

        // Проводник Glaze Shell (E1/E2): создаётся лениво и переиспользуется — повторное
        // открытие показывает уже существующее окно и, если передана папка, переходит в неё.
        void OpenExplorer(string? path)
        {
            if (_explorer is null)
            {
                _explorer = CreateExplorer(path);

                _explorer.Closed += (_, _) => _explorer = null;
                _explorer.Activate();
                return;
            }

            _explorer.Activate();

            if (!string.IsNullOrWhiteSpace(path))
            {
                _ = _explorer.ViewModel.NavigateAsync(path);
            }
        }

        // «Открыть в новом окне» создаёт второй проводник; первый остаётся на месте.
        ExplorerWindow CreateExplorer(string? path)
        {
            var explorer = new ExplorerWindow(
                new NativeFileSystemBrowser(),
                settingsManager,
                eventManager,
                themeApplicator,
                new NativeFilePreviewReader(),
                path);

            explorer.NewWindowRequested += (_, folder) => OpenExplorerWindow(folder);
            return explorer;
        }

        void OpenExplorerWindow(string folder)
        {
            var explorer = CreateExplorer(folder);
            _extraExplorers.Add(explorer);
            explorer.Closed += (_, _) => _extraExplorers.Remove(explorer);
            explorer.Activate();
        }

        // Настройки Glaze Shell (I1): создаются лениво и переиспользуются, чтобы не плодить окна.
        void OpenSettings()
        {
            if (_settingsWindow is null)
            {
                _settingsWindow = new SettingsWindow(settingsManager, eventManager, themeApplicator, discovery);

                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
                _settingsWindow.Activate();
                return;
            }

            _settingsWindow.Activate();
        }

        // Кнопка «Проводник» в главном окне и команда open-explorer в Glance ведут в одно окно.
        window.ExplorerRequested += (_, path) => OpenExplorer(path);
        window.SettingsRequested += (_, _) => OpenSettings();

        // Кнопка «Восстановить UI» в главном окне возвращает системный интерфейс на место.
        window.RecoveryRequested += (_, _) => RestoreWindowsUi("the main window");
        window.RestoreGlazeRequested += (_, _) => RestoreGlazeShellUi();

        // Верхняя панель создаётся до активации главного окна: панель показывается без
        // перехвата фокуса, поэтому фокус остаётся у главного окна.
        void ApplyTopBar(bool enabled)
        {
            if (enabled && _topBar is null)
            {
                _topBar = new TopBarWindow(
                    settingsManager,
                    discovery,
                    launcher,
                    windowManager,
                    eventManager,
                    monitorManager,
                    themeApplicator,
                    window,
                    store.RootDirectory);

                _topBar.OverviewDesktopRequested += id => _appSwitcher?.SwitchOverviewDesktop(id);
                _topBar.OverviewDesktopRenameRequested += desktop => _appSwitcher?.RenameOverviewDesktop(desktop);
                _topBar.OverviewDesktopRemoveRequested += desktop => _appSwitcher?.RemoveOverviewDesktop(desktop);
                _topBar.OverviewLayoutChanged += () => _appSwitcher?.UpdateOverviewLayout();
                _topBar.SetTaskViewMode(_taskViewVisible);
                _topBar.SetOverviewVisible(_windowOverviewVisible && !_taskViewVisible);

                // Аппаратные клавиши громкости забираются у системы: иначе Windows рисует
                // свой индикатор поверх стеклянных панелей.
                _volumeKeyInterceptor ??= new VolumeKeyInterceptor();
                if (_volumeKeyInterceptor.Start())
                {
                    _volumeKeyInterceptor.VolumeKeyPressed += OnVolumeKeyPressed;
                    _volumeKeyInterceptor.SetEnabled(true);
                }
                else
                {
                    _volumeKeyInterceptor.Dispose();
                    _volumeKeyInterceptor = null;
                    _logger.Write(GlazeLogLevel.Warning, "VolumeKey", "The volume key hook was not installed; Windows shows its own indicator.");
                }

                // Команда open-explorer приходит сюда из панели: окном Explorer владеет
                // приложение, поэтому панель только пересылает запрос.
                _topBar.ExplorerRequested += (_, path) => OpenExplorer(path);

                // Кнопка «Закрыть Glaze Shell» в «Центре управления» скрывает главное окно
                // в трей, если трей создан. Панели и оформление продолжают работать.
                _topBar.HideRequested += (_, _) =>
                {
                    if (_trayIcon is not null)
                    {
                        window.HideToTray();
                    }
                };
            }
            else if (!enabled)
            {
                _topBar?.Close();
                _topBar = null;

                if (_volumeKeyInterceptor is not null)
                {
                    _volumeKeyInterceptor.VolumeKeyPressed -= OnVolumeKeyPressed;
                    _volumeKeyInterceptor.Dispose();
                    _volumeKeyInterceptor = null;
                }
            }
        }

        void UpdateDesktopDockBounds() => _desktopLayer?.UpdateDockBounds(_dock?.OverviewBounds);

        void ApplyDock(bool enabled)
        {
            if (enabled)
            {
                _dock ??= new DockWindow(
                    settingsManager,
                    discovery,
                    launcher,
                    windowManager,
                    eventManager,
                    monitorManager,
                    themeApplicator,
                    window);

                if (_dock is not null)
                {
                    _dock.StartRequested -= OnDockStartRequested;
                    _dock.StartRequested += OnDockStartRequested;
                    _dock.WindowPreviewInvoked -= OnDockWindowPreviewInvoked;
                    _dock.WindowPreviewInvoked += OnDockWindowPreviewInvoked;
                    _dock.SetTaskViewHidden(_taskViewVisible);
                    _dock.SetOverviewVisible(_windowOverviewVisible && !_taskViewVisible);
                    _dock.BoundsChanged -= UpdateDesktopDockBounds;
                    _dock.BoundsChanged += UpdateDesktopDockBounds;
                }
            }
            else
            {
                if (_dock is not null)
                {
                    _dock.StartRequested -= OnDockStartRequested;
                    _dock.WindowPreviewInvoked -= OnDockWindowPreviewInvoked;
                    _dock.BoundsChanged -= UpdateDesktopDockBounds;
                }

                _dock?.Close();
                _dock = null;
            }
        }

        void ApplyDesktopLayer(bool enabled)
        {
            if (enabled)
            {
                _desktopLayer ??= new DesktopLayerWindow(
                    desktopManager,
                    discovery,
                    launcher,
                    eventManager,
                    monitorManager,
                    themeApplicator,
                    store,
                    _logger);
                _desktopLayer.OpenGlazeSettings = OpenSettings;
                _desktopLayer.PinToDock = TryPinToDock;
                _desktopLayer.GetDockTileBounds = id => _dock?.GetPinnedTileBounds(id);
            }
            else
            {
                _desktopLayer?.Close();
                _desktopLayer = null;
            }
        }

        // Переключатель приложений Alt+Tab живёт отдельно от панелей: ему нужен только
        // хук, MRU и собственное окно панели. В безопасном режиме он не запускается.
        void ApplyAppSwitcher(bool enabled, bool replaceAltTab = false)
        {
            if (!enabled)
            {
                _appSwitcher?.Dispose();
                _appSwitcher = null;
                return;
            }

            if (_appSwitcher is not null)
            {
                _appSwitcher.SetAltTabEnabled(replaceAltTab);
                return;
            }

            var controller = new AppSwitcherController(
                settingsManager,
                monitorManager,
                themeApplicator,
                eventManager,
                window.DispatcherQueue,
                _logger,
                store);

            controller.DockBounds = () => _taskViewVisible ? null : _dock?.OverviewBounds;
            controller.IsPointerOverDockPreview = () => _dock?.IsCursorOverWindowPreviews() == true;
            controller.KeepPanelsAbove = KeepPanelsAbove;
            controller.PlayWindowTransition = (handle, origin, kind) => PlayWindowTransitionAsync(handle, origin, kind);
            controller.HasCompactDesktopStrip = monitor => _topBar?.IsOnMonitor(monitor.Id) == true;
            controller.FindTopBarDesktop = (x, y) => _topBar?.FindOverviewDesktop(x, y);
            controller.HighlightTopBarDesktop = desktop => _topBar?.HighlightOverviewDropTarget(desktop);
            controller.GetOverviewBarBounds = () => _topBar?.GetOverviewBarBounds() ?? [];
            controller.GetAttachedBarFill = id => _topBar?.IsOnMonitor(id) == true ? _topBar.OverviewGlassColor : null;
            controller.GetAttachedBarPalette = id => _topBar?.IsOnMonitor(id) == true ? _topBar.OverviewPanelColors : null;
            controller.DesktopListChanged = () => _topBar?.RefreshOverviewDesktops();
            controller.OverviewVisibilityChanged += SetWindowOverviewVisible;
            controller.TaskViewModeChanged += SetTaskViewVisible;
            controller.TaskViewKeyboardWindowChanged += hwnd => _winKeyInterceptor?.SetTaskViewNavigationWindow(hwnd);
            controller.PanelSwitchStarted += () =>
            {
                _panelToggleUntil = DateTimeOffset.MinValue;
                _topBar?.BeginPanelSwitch();
                _dock?.BeginPanelSwitch();
            };
            controller.PanelSwitchEnded += dismiss =>
            {
                _topBar?.EndPanelSwitch(dismiss);
                _dock?.EndPanelSwitch(dismiss);
            };
            controller.PanelActivationFinished += succeeded =>
            {
                _topBar?.FinishPanelActivation(succeeded);
                _dock?.FinishPanelActivation(succeeded);
            };
            controller.DesktopChanged += (id, name) =>
            {
                _desktopLayer?.RefreshDesktopPlacement();
                if (!_taskViewVisible) _topBar?.ShowDesktopChanged(id, name);
            };

            if (controller.Start(replaceAltTab))
            {
                _appSwitcher = controller;
            }
            else
            {
                controller.Dispose();
            }
        }

        void ToggleDesktopRequested(object? sender, EventArgs args) =>
            RunOnUiThread(ToggleDesktop);

        void ApplyStartMenu(bool enabled)
        {
            if (!enabled)
            {
                _gestureHotkey?.Dispose();
                _gestureHotkey = null;
                _desktopGestureHotkey?.Dispose();
                _desktopGestureHotkey = null;
                _searchDismissTimer?.Stop();
                _startMenu?.Close();
                _startMenu = null;
                _lastStartGesture = null;
                return;
            }

            if (_startMenu is null)
            {
                _startMenu = new StartMenuWindow(themeApplicator, monitorManager, settingsManager, eventManager,
                    () => _dock?.IsPointerOverStartTile() == true);
                _startMenu.MenuVisibilityChanged += (_, visible) => _startMenuOpen = visible;
                _startMenu.ItemActivated += OnStartMenuItemActivated;
                _startMenu.PinToggleRequested += OnStartMenuPinToggleRequested;
                _startMenu.SettingsRequested += (_, _) => OpenSettings();
                _startMenu.ExplorerRequested += (_, _) => OpenExplorer(null);
                _startMenu.MainWindowRequested += (_, _) => window.ShowFromTray();
                _ = LoadStartMenuItemsAsync();
            }

            if (_desktopGestureHotkey is null)
            {
                _desktopGestureHotkey = GlobalHotkey.TryRegister(
                    GlobalHotkey.Modifier.Control | GlobalHotkey.Modifier.Alt | GlobalHotkey.Modifier.NoRepeat,
                    (uint)'D',
                    exception => _logger.Write(GlazeLogLevel.Error, "Gesture", "The desktop hotkey handler failed.", exception));
                if (_desktopGestureHotkey is not null)
                {
                    _desktopGestureHotkey.Pressed += ToggleDesktopRequested;
                }
            }

            if (_gestureHotkey is null)
            {
                _gestureHotkey = GlobalHotkey.TryRegister(
                    GlobalHotkey.Modifier.Control | GlobalHotkey.Modifier.Alt | GlobalHotkey.Modifier.NoRepeat,
                    (uint)'G',
                    exception => _logger.Write(GlazeLogLevel.Error, "Gesture", "The gesture hotkey handler failed.", exception));
                if (_gestureHotkey is not null)
                {
                    _gestureHotkey.Pressed += OnGestureHotkeyPressed;
                }
                else
                {
                    _logger.Write(GlazeLogLevel.Warning, "Gesture", "Ctrl+Alt+G could not be registered.");
                }
            }
        }

        // Панель задач скрывается только вместе с dock: без него переключение окон
        // осталось бы без штатной панели. Скрытие обратимо и повторяется после
        // перезапуска Explorer; при выходе панель возвращается на место.
        void ApplyTaskbarReplacement(bool enabled)
        {
            if (_replaceTaskbar != enabled)
            {
                _replaceTaskbar = enabled;
                UpdateTaskbarVisibility();
            }
        }

        void ApplySystemMenuReplacement(bool enabled, bool taskbarReplaced, bool replaceTaskView)
        {
            if (!enabled && !replaceTaskView)
            {
                _winKeyInterceptor?.Dispose();
                _winKeyInterceptor = null;
            }
            else if (_winKeyInterceptor is null)
            {
                var interceptor = new WindowsKeyInterceptor(
                    exception => _logger.Write(GlazeLogLevel.Error, "WinKey", "The Windows key handler failed.", exception));
                interceptor.Pressed += OnWindowsKeyPressed;
                interceptor.GesturePressed += OnWindowsKeyGesture;
                interceptor.DesktopTogglePressed += ToggleDesktopRequested;
                interceptor.TaskViewPressed += (_, _) => RunOnUiThread(() => _appSwitcher?.ToggleTaskView());
                interceptor.TaskViewTabPressed += direction => _appSwitcher?.NavigateTaskView(direction);
                if (interceptor.Start())
                {
                    _winKeyInterceptor = interceptor;
                }
                else
                {
                    _logger.Write(GlazeLogLevel.Warning, "WinKey", "The low-level keyboard hook was not installed.");
                    interceptor.Dispose();
                }
            }

            _winKeyInterceptor?.SetEnabled(enabled, taskbarReplaced, replaceTaskView);
            if (!enabled)
            {
                _gestureSuppressor?.Dispose();
                _gestureSuppressor = null;
                _searchDismissTimer?.Stop();
                _searchDismissTimer = null;
                return;
            }

            if (_gestureSuppressor is null)
            {
                var suppressor = new GestureSystemWindowSuppressor(_logger);
                _gestureSuppressor = suppressor;
                suppressor.SystemWindowShown += (hwnd, processId) =>
                    RunOnUiThread(() =>
                    {
                        if (ReferenceEquals(_gestureSuppressor, suppressor))
                        {
                            OnSystemSearchOpened(hwnd, processId);
                        }
                    });
                suppressor.SetEnabled(true, taskbarReplaced);
                suppressor.Start();
            }
            else
            {
                _gestureSuppressor.SetEnabled(true, taskbarReplaced);
            }
        }

        // Предыдущий запуск мог завершиться аварийно и оставить панель задач за краем
        // экрана: сохранённого положения в этом случае нет, поэтому панель возвращается
        // к нижней границе монитора до решения о новом скрытии.
        _ = TaskbarHider.RestoreIfOffScreen();

        // В безопасном режиме (I2) оболочка ничего не меняет в системе: ни хуков, ни
        // оверлеев, ни скрытой панели задач.
        void ApplyUiMode()
        {
            var current = settingsManager.GetSettings();
            if (_safeMode)
            {
                ApplyAppSwitcher(false);
                _windowTransition?.Close();
                _windowTransition = null;
            }
            ApplyTopBar(!_safeMode && current.TopBarEnabled);
            var useGlazeLayouts = !_safeMode && current.TopBarEnabled && _topBar is not null;
            nativeSnapUi.SetSuppressed(useGlazeLayouts);
            if (useGlazeLayouts && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                _maximizeLayoutHover ??= new MaximizeLayoutHover(DispatcherQueue.GetForCurrentThread(), () => themeApplicator.ReduceMotion);
            else
            {
                _maximizeLayoutHover?.Dispose();
                _maximizeLayoutHover = null;
            }
            ApplyDock(!_safeMode && current.DockEnabled);
            ApplyStartMenu(!_safeMode && (current.TopBarEnabled || current.DockEnabled));
            ApplyTaskbarReplacement(IsShellUiActive);

            ApplyDesktopLayer(!_safeMode && current.GlazeDesktopLayerEnabled);
            RefreshDesktopAppearance(current);
            if (!_safeMode) ApplyAppSwitcher(current.AltTabSwitcherEnabled || IsShellUiActive,
                replaceAltTab: current.AltTabSwitcherEnabled);
            ApplySystemMenuReplacement(IsShellUiActive, _replaceTaskbar, _appSwitcher is not null);
            if (!_safeMode && (current.EdgeDesktopDrag || current.TopBarEnabled || current.DockEnabled))
                _desktopEdgeTransfer ??= new DesktopEdgeTransfer(DispatcherQueue.GetForCurrentThread(),
                    (window, bounds) =>
                    {
                        _topBar?.SetWindowMove(window, bounds);
                        _dock?.SetWindowMove(window, bounds);
                    },
                    (x, y) => _topBar?.GetMoveLayout(x, y),
                    layout => _topBar?.SetMoveLayout(layout),
                    () => themeApplicator.ReduceMotion,
                    KeepPanelsAbove,
                    visible => _topBar?.SetMoveZonesVisible(visible),
                    () => settingsManager.GetSettings().EdgeDesktopDrag,
                    () => _topBar is not null,
                    arrangementMarker);
            else
            {
                _desktopEdgeTransfer?.Dispose();
                _desktopEdgeTransfer = null;
            }
            UpdateSearchHotkey();
        }

        void RefreshDesktopAppearance(Core.Models.UserSettings current)
        {
            _desktopLayer?.UpdateAppearance(current.TopBarEnabled, current.DockEnabled, SettingsImpacts.HideDesktopIcons(current));
            UpdateDesktopDockBounds();
        }

        _applyUiMode = ApplyUiMode;
        ApplyUiMode();
        ApplySystemAppearance();

        // Редкая клавиша восстановления (I2) и сторож: оба работают и в безопасном режиме,
        // потому что это единственный путь вернуть системный интерфейс.
        RegisterRecoveryHotkey(settings);
        StartWatchdog();

        var appliedSettings = settingsManager.GetSettings();
        _settingsChangedSubscription = eventManager.Subscribe<SettingsChanged>(
            _ => RunOnUiThread(() =>
            {
                var current = settingsManager.GetSettings();
                var impact = SettingsImpacts.Between(appliedSettings, current);
                appliedSettings = current;
                if (impact.HasFlag(SettingsImpact.ShellIntegration)) ApplyUiMode();
                else if ((impact & (SettingsImpact.Palette | SettingsImpact.DesktopIcons | SettingsImpact.Motion)) != 0)
                    RefreshDesktopAppearance(current);
                if (impact.HasFlag(SettingsImpact.WindowsAppearance)) ApplySystemAppearance();
                if (impact.HasFlag(SettingsImpact.Recovery)) RegisterRecoveryHotkey(current);
            }));

        if (_safeMode)
        {
            _logger.Write(
                GlazeLogLevel.Information,
                "Recovery",
                "The system event sources are not started in the safe mode.");
        }
        else
        {
            // Координатор запускается после создания окна: подписчики уже зарегистрированы,
            // поэтому ни одно событие не теряется между подпиской и первым проходом источника.
            try
            {
                StartEventSources(eventSources);
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
            {
                _logger.Write(GlazeLogLevel.Warning, "Events", "System event sources failed to start.", exception);
            }
            catch (Exception exception)
            {
                _logger.Write(GlazeLogLevel.Error, "Events", "Unexpected failure while starting system event sources.", exception);
            }
        }

        window.Closed += (_, _) => Shutdown(layoutWriter, eventSources, performance, eventLatency);

        // Значок в трее (этап 4) создаётся после главного окна: если создать не удалось,
        // приложение продолжит работать, но закрытие в трей будет недоступно — крестик завершит
        // процесс как раньше. События приходят с потока значка, поэтому переключаем на поток UI.
        _trayIcon = TrayIcon.TryCreate(exception =>
        {
            _logger.Write(GlazeLogLevel.Error, "Tray", "Tray icon event handler threw an exception.", exception);
        });

        if (_trayIcon is not null)
        {
            window.TrayAvailable = true;
            _trayIcon.OpenRequested += (_, _) => window.ShowFromTray();
            _trayIcon.SettingsRequested += (_, _) => window.DispatcherQueue.TryEnqueue(OpenSettings);
            _trayIcon.ExitRequested += (_, _) => window.CloseForExit();
            _trayIcon.UiRecoveryRequested += (_, _) => RestoreWindowsUi("the command line");

            _logger.Write(GlazeLogLevel.Information, "Tray", "The tray icon was successfully created.");
        }
        else
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "Tray",
                "The tray icon could not be created; the main window will close the app as usual.");
        }

        if (_desktopLayer is null || _trayIcon is null)
            window.Activate();

        // Baseline снимается после активации окна: время работы процесса в этом снимке —
        // фактическое время запуска приложения, а не только время композиции объектов.
        performance.LogBaseline();
        StartPerformanceSampling(performance);
    }

    /// <summary>
    /// Готовит состояние восстановления (I2) и выбирает режим запуска.
    /// </summary>
    /// <remarks>
    /// Незавершённая прошлая сессия считается падением: её момент добавляется к счётчику,
    /// а несколько падений подряд включают безопасный режим. Текущая сессия сразу
    /// записывается как незавершённая — она станет завершённой только при штатном выходе.
    /// </remarks>
    private StartupDecision PrepareRecovery(string rootDirectory, Core.Models.UserSettings settings)
    {
        var store = new RecoveryStore(rootDirectory);
        var snapshot = store.Load(out var diagnostics);

        foreach (var diagnostic in diagnostics)
        {
            _logger.Write(GlazeLogLevel.Warning, "Recovery", diagnostic);
        }

        var tracker = new CrashTracker(snapshot.Crashes);

        if (!snapshot.SessionCompleted)
        {
            tracker.RecordCrash(DateTimeOffset.UtcNow);
            _logger.Write(
                GlazeLogLevel.Warning,
                "Recovery",
                "The previous session did not finish, so the shell is treated as crashed.");
        }

        tracker.Prune(DateTimeOffset.UtcNow);

        _recoveryStore = store;
        _crashes = tracker;

        try
        {
            store.Save(new RecoverySnapshot(SessionCompleted: false, tracker.Crashes));
        }
        catch (Exception exception) when (exception is PersistenceException or IOException or UnauthorizedAccessException)
        {
            ReportPersistence("The recovery state could not be saved.", exception);
        }

        var decision = StartupModeResolver.Resolve(
            requestedByCommandLine: _commandLine.SafeMode,
            enabledInSettings: settings.SafeModeEnabled,
            repeatedCrashes: tracker.ShouldEnterSafeMode(DateTimeOffset.UtcNow));

        _logger.Write(
            decision.IsSafeMode ? GlazeLogLevel.Warning : GlazeLogLevel.Information,
            "Recovery",
            $"Startup mode: {decision.Mode}. {decision.Reason}");

        return decision;
    }

    /// <summary>
    /// Регистрирует редкую клавишу восстановления (I2). Комбинацию может занимать другая
    /// программа: тогда оболочка работает без неё, а причина попадает в лог.
    /// </summary>
    private void RegisterRecoveryHotkey(Core.Models.UserSettings settings)
    {
        _recoveryHotkey?.Dispose();
        _recoveryHotkey = null;

        if (!settings.RecoveryHotkeyEnabled)
        {
            return;
        }

        var hotkey = RecoveryHotkey.ParseOrDefault(settings.RecoveryHotkeyId);

        _recoveryHotkey = GlobalHotkey.TryRegister(
            ToGlobalModifiers(hotkey.Modifiers),
            hotkey.VirtualKey,
            exception => _logger.Write(GlazeLogLevel.Error, "Recovery", "The recovery hotkey handler failed.", exception));

        if (_recoveryHotkey is null)
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "Recovery",
                $"The recovery hotkey {hotkey.Id} is unavailable; it is probably taken by another application.");
            return;
        }

        _recoveryHotkey.Pressed += OnRecoveryHotkeyPressed;
    }

    /// <summary>
    /// Запускает сторож восстановления (I2): отдельный процесс, который вернёт интерфейс
    /// Windows, если оболочка завершится неожиданно.
    /// </summary>
    private void StartWatchdog()
    {
        try
        {
            _watchdog = WatchdogLauncher.TryLaunch(Environment.ProcessId);

            if (_watchdog is null)
            {
                _logger.Write(
                    GlazeLogLevel.Warning,
                    "Recovery",
                    "The watchdog could not be started; the interface is restored on the next start only.");
            }
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Warning, "Recovery", "The watchdog could not be started.", exception);
        }
    }

    /// <summary>
    /// Режим сторожа: ждёт завершения оболочки и возвращает интерфейс Windows. Выполняется
    /// в отдельном процессе, поэтому хуки и оверлеи здесь не создаются.
    /// </summary>
    private void RunWatchdog(int parentProcessId)
    {
        try
        {
            _logger.Write(
                GlazeLogLevel.Information,
                "Recovery",
                $"The watchdog watches the process {parentProcessId}.");

            var finished = ProcessExitWatcher.WaitForExit(parentProcessId);

            if (!finished)
            {
                return;
            }

            var result = WindowsUiRestorer.Restore();
            RestoreSystemAppearanceFromDisk();

            _logger.Write(
                GlazeLogLevel.Information,
                "Recovery",
                result.HasChanges
                    ? $"The shell has finished, the Windows interface was restored. {string.Join(" ", result.Notes)}"
                    : "The shell has finished, the Windows interface did not need any changes.");
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Error, "Recovery", "The watchdog failed.", exception);
        }

        Environment.Exit(0);
    }

    /// <summary>
    /// Режим восстановления по ключу командной строки: возвращает системную панель задач и
    /// иконки рабочего стола, показывает результат и завершает работу.
    /// </summary>
    private void RestoreUserInterfaceOnly()
    {
        try
        {
            if (TrayIcon.TryRequestUiRecovery())
            {
                Environment.Exit(0);
                return;
            }
            var result = WindowsUiRestorer.Restore();
            RestoreSystemAppearanceFromDisk();

            _logger.Write(
                GlazeLogLevel.Information,
                "Recovery",
                result.HasChanges
                    ? $"The Windows interface was restored. {string.Join(" ", result.Notes)}"
                    : "The Windows interface did not need any changes.");

            UserNotifier.ShowInformation(
                result.HasChanges
                    ? "Системная панель задач и значки рабочего стола возвращены на место."
                    : "Системному интерфейсу не потребовалось восстановление.",
                "Glaze Shell");
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Error, "Recovery", "The Windows interface could not be restored.", exception);
        }

        Environment.Exit(0);
    }

    /// <summary>
    /// Переносит оформление Glaze на Windows: акцент, режим приложений, прозрачность и,
    /// если включено, обои рабочего стола. В безопасном режиме система не меняется, а
    /// ранее применённое оформление возвращается к исходному.
    /// </summary>
    private void ApplySystemAppearance()
    {
        var appearance = _systemAppearance;

        if (appearance is null || _settingsManager is null)
        {
            return;
        }

        if (_safeMode)
        {
            appearance.Restore();
            _glazeWallpaper?.Restore();
            return;
        }

        var settings = _settingsManager.GetSettings();

        if (!settings.SystemAppearanceEnabled)
        {
            appearance.Restore();
        }

        if (!settings.GlazeWallpaperEnabled)
        {
            _glazeWallpaper?.Restore();
        }

        var light = Core.Services.ThemeModeResolver.Resolve(
            settings.ThemeMode,
            Theming.ThemeApplicator.SystemUsesLightTheme()) == Core.Models.ThemeMode.Light;
        var theme = Core.Theming.GlazePalette.Create(
            light,
            settings.BaseColorId,
            settings.AccentId,
            settings.TopBarTransparency);

        if (settings.SystemAppearanceEnabled)
        {
            // Для системной темы режим приложений не навязывается: иначе выбор
            // «системная» переставал бы означать «как в Windows».
            var applied = appearance.Apply(
                theme.DefaultAccent,
                light,
                applyColorMode: settings.ThemeMode != Core.Models.ThemeMode.System,
                settings.TransparencyEnabled);

            if (!applied)
            {
                _logger.Write(
                    GlazeLogLevel.Warning,
                    "SystemAppearance",
                    "The Windows appearance could not be changed.");
            }
        }

        if (settings.GlazeWallpaperEnabled)
        {
            ApplyGlazeWallpaper(theme);
        }
    }

    /// <summary>
    /// Ставит обои Glaze по текущей теме. Вынесено отдельно: оформление Windows и обои
    /// включаются независимо, и сбой обоев не должен мешать акценту.
    /// </summary>
    private void ApplyGlazeWallpaper(Core.Theming.GlazeTheme theme)
    {
        var wallpaper = _glazeWallpaper;

        if (wallpaper is null)
        {
            return;
        }

        if (wallpaper.Apply(theme.Background, theme.DefaultAccent) is null)
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "SystemAppearance",
                "The Glaze wallpaper could not be applied.");
        }
    }

    /// <summary>
    /// Возвращает системное оформление по снимкам на диске. Нужно путям, которые работают
    /// без основного объекта приложения: сторож и ключ <c>--restore-ui</c>. Снимки читаются
    /// из того же каталога данных, что и при применении темы.
    /// </summary>
    private void RestoreSystemAppearanceFromDisk()
    {
        try
        {
            var (store, _) = CreateUserDataStore();

            DesktopEdgeTransfer.RestoreWindowArrangement(Path.Combine(store.RootDirectory, "window-arrangement.pending"));
            new NativeSnapUi(Path.Combine(store.RootDirectory, "native-snap-ui.json")).SetSuppressed(false);
            new SystemAppearance(Path.Combine(store.RootDirectory, "system-appearance.json")).Restore();

            var wallpaper = new GlazeWallpaper(
                Path.Combine(store.RootDirectory, "wallpaper"),
                Path.Combine(store.RootDirectory, "wallpaper-snapshot.json"));

            wallpaper.Restore();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "SystemAppearance",
                "The Windows appearance could not be restored.",
                exception);
        }
    }

    /// <summary>
    /// Возвращает интерфейс Windows к штатному виду: панель задач и значки рабочего стола
    /// оказываются на месте, скрытие панели прекращается.
    /// </summary>
    /// <param name="source">Откуда пришёл запрос — для журнала.</param>
    private void RestoreWindowsUi(string source)
    {
        if (_window is MainWindow mainWindow && !mainWindow.DispatcherQueue.HasThreadAccess)
        {
            _ = mainWindow.DispatcherQueue.TryEnqueue(() => RestoreWindowsUi(source));
            return;
        }

        try
        {
            _safeMode = true;
            _applyUiMode?.Invoke();
            if (_settingsManager is not null)
            {
                var current = _settingsManager.GetSettings();
                if (!current.SafeModeEnabled)
                    _settingsManager.SetSettings(Core.Settings.UserSettingsEditor.With(current, safeModeEnabled: true));
            }
            var result = WindowsUiRestorer.Restore();

            // Оформление Windows тоже возвращается к исходному: «Восстановить UI»
            // означает прежний вид системы, а не только вернувшуюся панель задач.
            _systemAppearance?.Restore();
            _glazeWallpaper?.Restore();

            _logger.Write(
                GlazeLogLevel.Information,
                "Recovery",
                $"Glaze shell integrations were disabled from {source}. {string.Join(" ", result.Notes)}");
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Error, "Recovery", $"The Windows interface could not be restored from {source}.", exception);
        }
    }

    private void RestoreGlazeShellUi()
    {
        if (_settingsManager is null)
        {
            return;
        }

        // Безопасный режим — тоже восстановимый: кнопка возвращает панели и запускает
        // источники событий, которые в нём не стартовали.
        if (_safeMode)
        {
            _safeMode = false;

            // История падений сбрасывается: иначе следующий запуск снова уйдёт в безопасный
            // режим, хотя пользователь явно вернул интерфейс.
            _crashes = new CrashTracker();
            try
            {
                _recoveryStore?.Save(new RecoverySnapshot(SessionCompleted: false, []));
            }
            catch (Exception exception) when (exception is PersistenceException or IOException or UnauthorizedAccessException)
            {
                ReportPersistence("The recovery state could not be saved.", exception);
            }

            if (_eventSources is { } sources)
            {
                try
                {
                    StartEventSources(sources);
                }
                catch (Exception exception)
                {
                    _logger.Write(GlazeLogLevel.Error, "Recovery", "The system event sources could not be started after leaving the safe mode.", exception);
                }
            }
        }

        try
        {
            var current = _settingsManager.GetSettings();
            var resumed = Core.Settings.UserSettingsEditor.ResumeGlazeUi(current);
            if (ReferenceEquals(current, resumed))
            {
                _applyUiMode?.Invoke();
                ApplySystemAppearance();
            }
            else
            {
                _settingsManager.SetSettings(resumed);
            }
            RevealPanels();
            _logger.Write(GlazeLogLevel.Information, "Recovery", "The Glaze Shell interface was restored from the main window.");
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Error, "Recovery", "The Glaze Shell interface could not be restored.", exception);
        }
    }

    /// <summary>
    /// Обработка редкой клавиши восстановления (I2). Приходит с потока слушателя, поэтому
    /// сама операция не трогает интерфейс и безопасна из любого потока.
    /// </summary>
    private void OnRecoveryHotkeyPressed(object? sender, EventArgs e) =>
        RestoreWindowsUi("the recovery hotkey");

    /// <summary>
    /// Аппаратная клавиша громкости. Возвращает признак «клавиша поглощена»: если верхняя
    /// панель не может принять запрос, клавиша уходит системе и громкость меняет Windows.
    /// </summary>
    private bool OnVolumeKeyPressed(VolumeKeyAction action) =>
        _topBar?.HandleVolumeKey(action) == true;

    /// <summary>
    /// Одиночное нажатие клавиши Windows (этап 5): вместо системного меню «Пуск»
    /// показываются верхняя и нижняя панели Glaze Shell. Приходит с потока хука —
    /// показ окна переводится в UI-поток.
    /// </summary>
    private void OnWindowsKeyPressed(object? sender, EventArgs e) =>
        RunOnUiThread(() =>
        {
            if (!IsShellUiActive)
            {
                return;
            }

            TogglePanels();
        });

    private DateTimeOffset _panelToggleUntil;

    private void TogglePanels()
    {
        _appSwitcher?.ReleaseOverviewForPanels();
        if (OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId) &&
            IsDesktopWindow(hwnd, processId))
        {
            RevealPanels();
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now < _panelToggleUntil)
        {
            _panelToggleUntil = DateTimeOffset.MinValue;
            _topBar?.SetSuppressed(true);
            _dock?.SetSuppressed(true);
        }
        else
        {
            _panelToggleUntil = now.AddMilliseconds(1200);
            RevealPanels();
        }
    }

    internal bool IsDesktopWindow(nint hwnd, uint processId) =>
        _desktopLayer?.OwnsWindow(hwnd) == true || ShellForeground.IsDesktop(hwnd, processId);

    internal bool IsPointerOverDockGroup() => _dock?.IsPointerOverGroup() == true;

    internal bool IsPanelWindow(nint hwnd) =>
        (_topBar is { } topBar && hwnd == WinRT.Interop.WindowNative.GetWindowHandle(topBar)) ||
        (_dock is { } dock && hwnd == WinRT.Interop.WindowNative.GetWindowHandle(dock));

    private void UpdateTaskbarVisibility()
    {
        if (!_safeMode && _replaceTaskbar)
        {
            _taskbarHider ??= new TaskbarHider();
            _ = _taskbarHider.Hide();
        }
        else
        {
            _ = _taskbarHider?.Restore();
        }
    }

    private bool IsShellUiActive => !_safeMode && (_topBar is not null || _dock is not null);

    internal bool IsStartMenuOpen => _startMenuOpen;

    internal bool IsStartMenuWindow(nint hwnd) => _startMenu?.OwnsWindow(hwnd) == true;

    internal bool IsReplacedSystemMenu(uint processId) =>
        IsShellUiActive && (ShellForeground.IsStartOrSearchUi(processId) ||
            (_replaceTaskbar && ShellForeground.IsWidgetsUi(processId)));

    private void OnGestureHotkeyPressed(object? sender, EventArgs e) => RunOnUiThread(() => ToggleStartMenuFromGesture());

    private void OnWindowsKeyGesture(object? sender, EventArgs e) => RunOnUiThread(() => ToggleStartMenuFromGesture());

    private void OnSystemSearchOpened(nint hwnd, uint processId)
    {
        if (!IsReplacedSystemMenu(processId))
        {
            return;
        }

        if (ShellForeground.IsSystemStartUi(processId))
        {
            RevealPanelsFromStartButton();
        }
        else if (_startMenu is not null)
        {
            ToggleStartMenuFromGesture(fromSystemSearch: true);
        }
        else
        {
            return;
        }
        _searchDismissTimer?.Stop();
        _searchDismissTimer = _window?.DispatcherQueue.CreateTimer();
        if (_searchDismissTimer is not { } timer)
        {
            return;
        }

        var attempts = 0;
        timer.Interval = SystemSearchDismissRetry;
        timer.IsRepeating = true;
        timer.Tick += (_, _) =>
        {
            if (IsReplacedSystemMenu(processId))
            {
                WindowManager.DismissGestureSystemWindow(hwnd, processId);
            }
            if (++attempts >= SystemSearchDismissAttempts)
            {
                timer.Stop();
            }
        };
        timer.Start();
    }

    private void ToggleStartMenuFromGesture(bool fromSystemSearch = false)
    {
        if (!IsShellUiActive || _startMenu is not { } menu)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (_lastStartGesture is { } previous && now - previous < StartGestureDebounceMilliseconds)
        {
            menu.RestoreInput();
            return;
        }

        _lastStartGesture = now;
        if (fromSystemSearch && _startMenuOpen)
        {
            menu.HideMenu();
        }
        else
        {
            menu.Toggle();
        }
    }

    /// <summary>Выполняет действие в потоке интерфейса, откуда бы его ни вызвали.</summary>
    private void RunOnUiThread(Action action)
    {
        var window = _window;

        if (window is null || window.DispatcherQueue.HasThreadAccess)
        {
            action();
            return;
        }

        _ = window.DispatcherQueue.TryEnqueue(() => action());
    }

    private void ToggleDesktop()
    {
        if (!IsShellUiActive) return;
        _startMenu?.HideMenu();
        _ = DesktopActions.ToggleDesktop();
    }

    private Task PlayWindowTransitionAsync(nint handle, PixelRect? origin, WindowTransitionKind kind,
        Func<bool>? canLand = null, Func<Task>? land = null, string? title = null,
        Microsoft.UI.Xaml.Media.ImageSource? snapshot = null)
    {
        if (_safeMode) return Task.CompletedTask;
        try
        {
            _windowTransition ??= new WindowTransitionWindow();
            return _windowTransition.PlayAsync(handle, origin, kind, canLand, land, title, snapshot);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "WindowTransition", "The window preview animation could not start.");
            return Task.CompletedTask;
        }
    }

    private void KeepPanelsAbove(nint window)
    {
        _topBar?.KeepAboveOverview(window);
        if (!_taskViewVisible) _dock?.KeepAboveOverview(window);
    }

    private void SetWindowOverviewVisible(bool visible)
    {
        _windowOverviewVisible = visible;
        _topBar?.SetOverviewVisible(visible && !_taskViewVisible);
        _dock?.SetOverviewVisible(visible && !_taskViewVisible);
    }

    internal bool TryToggleTaskView()
    {
        if (_appSwitcher is not { } switcher) return false;
        switcher.ToggleTaskView();
        return true;
    }

    private void SetTaskViewVisible(bool visible)
    {
        if (_taskViewVisible == visible) return;
        _taskViewVisible = visible;
        if (visible) _startMenu?.HideMenu();
        _topBar?.SetTaskViewMode(visible);
        _dock?.SetTaskViewHidden(visible);
    }

    private void RevealPanels()
    {
        _topBar?.Reveal();
        _dock?.Reveal();
    }

    private void OnDockWindowPreviewInvoked() => _appSwitcher?.ReleaseOverviewForPanels();

    private void OnDockStartRequested(object? sender, EventArgs e)
    {
        if (!IsShellUiActive) return;
        RevealPanelsFromStartButton();
        _startMenu?.Toggle();
    }

    private void RevealPanelsFromStartButton()
    {
        _panelToggleUntil = DateTimeOffset.MinValue;
        _appSwitcher?.ReleaseOverviewForPanels();
        RevealPanels();
    }

    private void OnStartMenuItemActivated(object? sender, StartMenuItemViewModel item)
    {
        var menu = sender as StartMenuWindow;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _launcher!.LaunchAsync(item.ApplicationId);
                if (!result.Started)
                {
                    _logger.Write(GlazeLogLevel.Warning, "StartMenu", $"Launching '{item.ApplicationId}' failed: {result.Error}");
                    RunOnUiThread(() => menu?.ShowLaunchError(item));
                }
            }
            catch (Exception exception)
            {
                _logger.Write(GlazeLogLevel.Error, "StartMenu", $"Launching '{item.ApplicationId}' failed.", exception);
                RunOnUiThread(() => menu?.ShowLaunchError(item));
            }
        });
    }

    /// <summary>
    /// Закрепляет или открепляет приложение меню «Пуск» в dock. Список закреплённых хранится
    /// в настройках, поэтому dock обновляется сам по событию изменений; при переполнении
    /// новое приложение не добавляется (лимит <see cref="UserSettings.MaxDockPinnedApps"/>).
    /// </summary>
    private void OnStartMenuPinToggleRequested(object? sender, StartMenuItemViewModel item)
    {
        if (_settingsManager is null)
        {
            return;
        }

        var settings = _settingsManager.GetSettings();
        var pinned = settings.DockPinnedApps.ToList();
        var index = pinned.FindIndex(id => string.Equals(id, item.ApplicationId, StringComparison.OrdinalIgnoreCase));

        if (index >= 0)
        {
            pinned.RemoveAt(index);
        }
        else if (pinned.Count < Core.Models.UserSettings.MaxDockPinnedApps)
        {
            _ = TryPinToDock(item.ApplicationId, out _);
            return;
        }
        else
        {
            return;
        }

        _settingsManager.SetSettings(Core.Settings.UserSettingsEditor.With(settings, dockPinnedApps: pinned));
    }

    private bool TryPinToDock(string applicationId, out bool added)
    {
        added = false;
        if (_settingsManager is null) return false;
        var settings = _settingsManager.GetSettings();
        if (settings.DockPinnedApps.Contains(applicationId, StringComparer.OrdinalIgnoreCase)) return true;
        if (settings.DockPinnedApps.Count >= Core.Models.UserSettings.MaxDockPinnedApps) return false;
        _settingsManager.SetSettings(Core.Settings.UserSettingsEditor.With(settings,
            dockPinnedApps: settings.DockPinnedApps.Append(applicationId).ToArray()));
        added = true;
        return true;
    }

    /// <summary>Заполняет меню «Пуск» приложениями каталога и догружает их значки.</summary>
    private async Task LoadStartMenuItemsAsync()
    {
        var menu = _startMenu;
        if (menu is null)
        {
            return;
        }

        try
        {
            var iconPixels = menu.IconRequestPixels;
            var applications = _applications is null
                ? []
                : await _applications.DiscoverAsync();

            if (!ReferenceEquals(menu, _startMenu))
            {
                return;
            }

            var entries = applications
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(app => (Item: new StartMenuItemViewModel(app.Id, app.Name, app.ExecutablePath),
                    app.ApplicationUserModelId))
                .ToArray();

            menu.SetItems(entries.Select(entry => entry.Item).ToArray());

            await Task.Run(() =>
            {
                foreach (var (item, appUserModelId) in entries)
                {
                    if (menu.IsClosed)
                    {
                        break;
                    }

                    var pixels = ShellIconProvider.TryGetApplicationIcon(appUserModelId, iconPixels)
                        ?? ShellIconProvider.TryReadExecutableIcon(item.ExecutablePath, iconPixels)
                        ?? ShellIconProvider.TryGetIcon(item.ExecutablePath, iconPixels);

                    if (pixels is not null)
                    {
                        menu.DispatcherQueue.TryEnqueue(() =>
                        {
                            if (ReferenceEquals(menu, _startMenu))
                            {
                                item.Icon = IconBitmap.Create(pixels, iconPixels);
                            }
                        });
                    }
                }
            });
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Error, "StartMenu", "Loading start menu items failed.", exception);
            if (ReferenceEquals(menu, _startMenu))
            {
                menu.SetCatalogFailed();
            }
        }
    }

    private static GlobalHotkey.Modifier ToGlobalModifiers(HotkeyModifiers modifiers)
    {
        var result = GlobalHotkey.Modifier.None;

        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            result |= GlobalHotkey.Modifier.Alt;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            result |= GlobalHotkey.Modifier.Control;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            result |= GlobalHotkey.Modifier.Shift;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Windows))
        {
            result |= GlobalHotkey.Modifier.Windows;
        }

        return result;
    }

    /// <summary>
    /// Освобождает ресурсы при закрытии окна. Каждый шаг изолирован: сбой одной очистки
    /// не должен мешать остальным и не должен удерживать процесс в памяти, из-за чего
    /// закрытое окно выглядело бы как «незакрывающееся» приложение. Сбой логируется.
    /// </summary>
    private void Shutdown(
        DesktopLayoutPersistenceWriter layoutWriter,
        ShellEventCoordinator eventSources,
        PerformanceMonitor performance,
        EventLatencyRecorder eventLatency)
    {
        _logger.Write(GlazeLogLevel.Information, "App", "Application window closed, releasing resources.");

        // Панель задач возвращается первой: даже если закрытие панелей или запись
        // данных ниже сорвётся, пользователь не останется без системной панели.
        TryShutdownStep("taskbar", () =>
        {
            _replaceTaskbar = false;
            _startMenuOpen = false;
            _taskbarHider?.Dispose();
            _taskbarHider = null;
        });

        // Горячая клавиша снимается до закрытия панели: иначе нажатие Ctrl K могло бы
        // прийти в уже закрывающееся окно.
        TryShutdownStep("hotkey", () =>
        {
            _hotkey?.Dispose();
            _hotkey = null;
            _gestureHotkey?.Dispose();
            _gestureHotkey = null;
            _desktopGestureHotkey?.Dispose();
            _desktopGestureHotkey = null;
        });

        TryShutdownStep("tray", () =>
        {
            _trayIcon?.Dispose();
            _trayIcon = null;
        });

        // Клавиша восстановления снимается по той же причине: нажатие не должно прийти
        // в закрывающееся приложение.
        TryShutdownStep("recovery hotkey", () =>
        {
            _recoveryHotkey?.Dispose();
            _recoveryHotkey = null;
        });

        // Перехват клавиши Windows (этап 5) снимается при выходе: хук не должен
        // оставаться активным после закрытия оболочки.
        TryShutdownStep("windows key", () =>
        {
            _winKeyInterceptor?.Dispose();
            _winKeyInterceptor = null;
            _startMenu?.Close();
            _startMenu = null;
        });

        // Подавитель системных окон снимает WinEvent-хук при выходе: хук не должен
        // оставаться активным после закрытия оболочки.
        TryShutdownStep("gesture suppressor", () =>
        {
            _gestureSuppressor?.Dispose();
            _gestureSuppressor = null;
        });

        // Оформление Windows остаётся, если настройки включены: обычное завершение не
        // должно возвращать акцент и вызывать мигание при перезапуске. Восстановление
        // выполняется только по «Восстановить UI», выключению настроек, безопасному
        // режиму, сторожу и ключу --restore-ui (они вызывают RestoreSystemAppearanceFromDisk).
        TryShutdownStep("system appearance", () =>
        {
            _glazeWallpaper?.Cleanup();
            _systemAppearance = null;
            _glazeWallpaper = null;
        });

        // Сторож завершается вместе с оболочкой: панель задач уже возвращена, а отдельный
        // процесс после выхода пользователя не нужен.
        TryShutdownStep("watchdog", () =>
        {
            _watchdog?.Kill();
            _watchdog?.Dispose();
            _watchdog = null;
        });

        // Сессия отмечена завершённой: следующий запуск не посчитает выход аварийным.
        TryShutdownStep("recovery state", () =>
        {
            _recoveryStore?.Save(new RecoverySnapshot(SessionCompleted: true, _crashes?.Crashes ?? []));
        });

        TryShutdownStep("system menu dismissal", () =>
        {
            _searchDismissTimer?.Stop();
            _searchDismissTimer = null;
        });

        // Переключатель приложений снимает свой хук вместе с оболочкой: иначе Alt+Tab
        // перестал бы работать в системе после выхода.
        TryShutdownStep("alt tab switcher", () =>
        {
            _appSwitcher?.Dispose();
            _appSwitcher = null;
        });

        TryShutdownStep("window transition", () =>
        {
            _windowTransition?.Close();
            _windowTransition = null;
        });
        TryShutdownStep("desktop edge transfer", () =>
        {
            _desktopEdgeTransfer?.Dispose();
            _desktopEdgeTransfer = null;
        });

        TryShutdownStep("native snap UI", () =>
        {
            _maximizeLayoutHover?.Dispose();
            _maximizeLayoutHover = null;
            _nativeSnapUi?.SetSuppressed(false);
            _nativeSnapUi = null;
        });

        TryShutdownStep("top bar", () =>
        {
            _settingsChangedSubscription?.Dispose();
            _settingsChangedSubscription = null;
            _topBar?.Close();
            _topBar = null;

            if (_volumeKeyInterceptor is not null)
            {
                _volumeKeyInterceptor.VolumeKeyPressed -= OnVolumeKeyPressed;
                _volumeKeyInterceptor.Dispose();
                _volumeKeyInterceptor = null;
            }
        });

        TryShutdownStep("dock", () =>
        {
            _dock?.Close();
            _dock = null;
        });

        TryShutdownStep("desktop layer", () =>
        {
            _desktopLayer?.Close();
            _desktopLayer = null;
        });

        TryShutdownStep("explorer", () =>
        {
            _explorer?.Close();
            _explorer = null;
        });

        TryShutdownStep("settings", () =>
        {
            _settingsWindow?.Close();
            _settingsWindow = null;
        });

        TryShutdownStep("layout writer", () =>
        {
            layoutWriter.Flush();
            layoutWriter.Dispose();
        });

        TryShutdownStep("event sources", eventSources.Dispose);
        TryShutdownStep("single-instance lease", () =>
        {
            _singleInstanceLease?.Dispose();
            _singleInstanceLease = null;
        });

        TryShutdownStep("performance summary", () => LogPerformanceSummary(performance, eventLatency));

        _logger.Write(GlazeLogLevel.Information, "App", "Application resources released.");
    }

    /// <summary>
    /// Пишет задержку доставки событий, итог сессии по ресурсам и вердикт по бюджетам
    /// производительности (функция I6). Вызывается из пути закрытия после освобождения
    /// хуков: к этому моменту счётчики handles и потоков показывают состояние после
    /// остановки источников событий.
    /// </summary>
    private void LogPerformanceSummary(PerformanceMonitor performance, EventLatencyRecorder eventLatency)
    {
        _logger.Write(
            GlazeLogLevel.Information,
            "Performance",
            $"Event dispatch latency: {eventLatency.Snapshot().ToLogString()}.");

        var session = performance.LogSession();
        performance.Dispose();

        if (session is null)
        {
            return;
        }

        // Бюджеты I6: idle CPU берётся как средняя загрузка за сессию, а память — как рабочий
        // набор на момент закрытия. Время открытия Glance не измеряется: без замера бюджет
        // просто не попадает в отчёт, а не считается нарушенным.
        var measurement = new PerformanceMeasurement(
            idleCpuPercent: session.Summary.AverageCpuUtilizationPercent,
            idleMemoryBytes: session.End.WorkingSetBytes);

        var report = PerformanceBudgetEvaluator.Evaluate(PerformanceBudgets.Default, measurement);

        _logger.Write(
            report.IsWithinBudget ? GlazeLogLevel.Information : GlazeLogLevel.Warning,
            "Performance",
            report.ToLogString());
    }

    /// <summary>
    /// Включает периодическую запись idle-снимков, если задан интервал через переменную
    /// окружения <c>GLAZESHELL_PERF_INTERVAL_MS</c>. По умолчанию профилирование idle выключено:
    /// постоянный таймер — это фоновая нагрузка, которую не создают без потребности.
    /// </summary>
    private void StartPerformanceSampling(PerformanceMonitor performance)
    {
        var configured = Environment.GetEnvironmentVariable("GLAZESHELL_PERF_INTERVAL_MS");
        if (!int.TryParse(configured, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds) ||
            milliseconds <= 0)
        {
            return;
        }

        performance.StartSampling(TimeSpan.FromMilliseconds(milliseconds));
        _logger.Write(
            GlazeLogLevel.Information,
            "Performance",
            $"Idle sampling is enabled every {milliseconds} ms.");
    }

    private void TryShutdownStep(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception exception)
        {
            _logger.Write(GlazeLogLevel.Warning, "App", $"Releasing the {name} failed while closing.", exception);
        }
    }

    /// <summary>
    /// Создаёт хранилище пользовательских данных вместе с уже загруженной конфигурацией.
    /// Корневой каталог определяется конфигурацией, поэтому конфигурация читается первой —
    /// из каталога по умолчанию, а перечитывать её из нового корня нельзя: там её ещё нет,
    /// и иначе смена каталога молча сбрасывала бы имя приложения и имя каталога.
    /// </summary>
    private (JsonUserDataStore Store, GlazeShellConfiguration Configuration) CreateUserDataStore()
    {
        var defaults = GlazeShellConfiguration.CreateDefault();
        var defaultRoot = UserDataPaths.GetRootDirectory(defaults);
        var bootstrap = new JsonUserDataStore(defaultRoot, ReportPersistence);

        var configuration = bootstrap.LoadConfiguration();
        ReportPersistenceStatus(configuration);

        if (string.Equals(configuration.Value.DataDirectoryName, defaults.DataDirectoryName, StringComparison.Ordinal))
        {
            return (bootstrap, configuration.Value);
        }

        var root = UserDataPaths.GetRootDirectory(configuration.Value);

        _logger.Write(
            GlazeLogLevel.Information,
            "Persistence",
            $"The configured data directory '{root}' is used. The log file of this session stays in '{defaultRoot}'.");

        return (new JsonUserDataStore(root, ReportPersistence), configuration.Value);
    }

    /// <summary>
    /// Загружает layout и снимает привязки к недоступным мониторам. Результат сверки сразу
    /// сохраняется, иначе снятые привязки повторно вычислялись бы при каждом запуске.
    /// </summary>
    private DesktopLayout LoadLayout(JsonUserDataStore store, MonitorManager monitors)
    {
        var loaded = store.LoadLayout();
        ReportPersistenceStatus(loaded);

        var reconciliation = MonitorLayoutBinding.Reconcile(loaded.Value, monitors.GetMonitors());
        if (!reconciliation.HasChanges)
        {
            return reconciliation.Layout;
        }

        foreach (var tabId in reconciliation.ClearedTabIds)
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "Persistence",
                $"The monitor binding of tab '{tabId}' was cleared because the monitor is unavailable.");
        }

        try
        {
            store.SaveLayout(reconciliation.Layout);
        }
        catch (Exception exception) when (exception is PersistenceException or IOException or UnauthorizedAccessException)
        {
            ReportPersistence("The reconciled layout could not be saved.", exception);
        }

        return reconciliation.Layout;
    }

    /// <summary>
    /// Загружает пользовательские темы и выбирает тему из настроек.
    /// Темы наполняет пользователь, поэтому их отсутствие или повреждение — не повод
    /// прерывать запуск: применяется встроенная тема, а причины попадают в лог.
    /// </summary>
    private ThemeManager CreateThemeManager(JsonUserDataStore store, IEventManager eventManager, string? activeThemeId)
    {
        var loaded = new ThemeStore(store.RootDirectory).LoadThemes();

        foreach (var diagnostic in loaded.Diagnostics)
        {
            _logger.Write(GlazeLogLevel.Warning, "Theme", diagnostic);
        }

        var manager = new ThemeManager(eventManager, loaded.Themes, activeThemeId);
        var active = manager.GetActiveTheme();

        if (activeThemeId is not null && !string.Equals(activeThemeId, active.Id, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "Theme",
                $"The configured theme '{activeThemeId}' is not available, so the theme '{active.Id}' is used.");
        }

        _logger.Write(
            GlazeLogLevel.Information,
            "Theme",
            $"Theme '{active.Id}' is active, {manager.GetThemes().Count} user theme(s) are loaded.");

        return manager;
    }

    private void ReportDiscovery(DiscoveryReport report)
    {
        foreach (var warning in report.Warnings)
        {
            _logger.Write(GlazeLogLevel.Warning, "Discovery", warning);
        }
    }

    private void ReportPersistenceStatus<T>(PersistenceLoadResult<T> result)
    {
        if (result.Status == PersistenceStatus.Loaded)
        {
            return;
        }

        var level = result.Status == PersistenceStatus.Unsupported ? GlazeLogLevel.Warning : GlazeLogLevel.Information;
        foreach (var diagnostic in result.Diagnostics)
        {
            _logger.Write(level, "Persistence", diagnostic);
        }
    }

    private void ReportPersistence(string message, Exception? exception) =>
        _logger.Write(GlazeLogLevel.Warning, "Persistence", message, exception);

    private void ReportEventFailure(Exception exception) =>
        _logger.Write(GlazeLogLevel.Warning, "Events", "A system event source failed.", exception);

    /// <summary>
    /// Обработка нажатия глобальной горячей клавиши <c>Ctrl K</c>. Приходит с потока
    /// слушателя, поэтому <see cref="TopBarWindow.FocusSearch"/> сам переключается на
    /// поток интерфейса.
    /// </summary>
    private void UpdateSearchHotkey()
    {
        if (_topBar is null)
        {
            _hotkey?.Dispose();
            _hotkey = null;
            return;
        }
        if (_hotkey is not null) return;
        _hotkey = GlobalHotkey.TryRegister(GlobalHotkey.Modifier.Control, (uint)'K',
            exception => _logger.Write(GlazeLogLevel.Error, "Hotkey", "The Ctrl K handler failed.", exception));
        if (_hotkey is not null) _hotkey.Pressed += OnHotkeyPressed;
    }

    private void OnHotkeyPressed(object? sender, EventArgs e) => _topBar?.FocusSearch();

    private void StartEventSources(ShellEventCoordinator sources)
    {
        if (_eventSourcesStarted) return;
        ReportEventStatus(sources.Start());
        _eventSourcesStarted = true;
    }

    /// <summary>
    /// Пишет результат запуска источников системных событий. Отдельный отказ не является
    /// поводом прерывать запуск: приложение остаётся рабочим, но соответствующие события
    /// не приходят, поэтому причина попадает в лог как warning.
    /// </summary>
    private void ReportEventStatus(ShellEventStatus status)
    {
        foreach (var diagnostic in status.Diagnostics)
        {
            _logger.Write(GlazeLogLevel.Warning, "Events", diagnostic);
        }

        _logger.Write(
            GlazeLogLevel.Information,
            "Events",
            $"System event sources: window events {Describe(status.WindowEventsStarted)}, " +
            $"display events {Describe(status.DisplayEventsStarted)}, " +
            $"process events {Describe(status.ProcessEventsStarted)}.");

        static string Describe(bool started) => started ? "started" : "unavailable";
    }
}
