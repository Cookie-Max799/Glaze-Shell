using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using GlazeShell.Core.Events;
using GlazeShell.Core.Glance;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.SystemStatus;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.Audio;
using GlazeShell.Windows.SystemStatus;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GlazeShell.App.Presentation;

/// <summary>
/// Состояние верхней панели (A6): имя активного приложения, часы и индикаторы питания
/// и сети. Данные приложения приходят из события смены активного окна, часы и статус
/// обновляются раз в секунду.
/// </summary>
public sealed class TopBarViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>Интервал обновления часов и индикаторов — 1 секунда (требование A6).</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    /// <summary>Период опроса громкости для всплывающего индикатора.</summary>
    private static readonly TimeSpan VolumeRefreshInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Сколько результатов Glance показывается одновременно (B1).</summary>
    private const int MaxResults = 8;

    private const string DefaultAppName = "Glaze Shell";

    /// <summary>Подпись рабочего стола: его окно тоже становится foreground-окном.</summary>
    private const string DesktopName = "Рабочий стол";
    private const string DesktopIconKey = "shell:desktop";

    /// <summary>Логический размер значка в левой плитке: совпадает с разметкой (16 DIP).</summary>
    private const double AppIconDips = 16;

    /// <summary>
    /// Верхняя граница растрового значка.
    /// </summary>
    private const int MaxIconPixels = 256;

    private readonly IWindowManager _windows;
    private readonly IApplicationLauncher _launcher;
    private readonly GlanceSearchCatalog _catalog;
    private readonly DispatcherQueue _dispatcher;
    private readonly IDisposable _foregroundChanged;
    private readonly DispatcherQueueTimer _timer;

    /// <summary>Быстрый опрос громкости для всплывающего индикатора.</summary>
    private readonly DispatcherQueueTimer _volumeTimer;
    private readonly int _ownProcessId = Environment.ProcessId;

    private string _appName = DefaultAppName;
    private ImageSource? _appIcon;
    private string? _appIconPath;
    private Color _appIconInk = Color.FromArgb(255, 75, 78, 88);
    private const int AppIconSourcePixels = 64;
    private readonly Dictionary<string, IconPixels?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingAppIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource> _resultIconCache = new(StringComparer.OrdinalIgnoreCase);
    private string _clockTime = string.Empty;
    private string _keyboardLanguage = string.Empty;
    private bool _showVolumeCount;
    private bool _bluetoothVisible;
    private bool _bluetoothChecking;
    private long _nextBluetoothCheck;
    private bool _devicesChecking;
    private long _nextDevicesCheck;
    private int _deviceRowLimit = UserSettings.DefaultTopBarDeviceRowLimit;
    private IReadOnlyList<DeviceRowViewModel> _visibleDevices = Array.Empty<DeviceRowViewModel>();
    private bool _hasDevices;
    private bool _devicesCollapsed;

    public string KeyboardLanguage
    {
        get => _keyboardLanguage;
        set => Set(ref _keyboardLanguage, value);
    }

    /// <summary>Мелкие цифры громкости рядом со значком: включается в настройках.</summary>
    public bool ShowVolumeCount
    {
        get => _showVolumeCount;
        set
        {
            if (Set(ref _showVolumeCount, value))
            {
                OnPropertyChanged(nameof(VolumeCountVisibility));
            }
        }
    }

    /// <summary>Видимость мелких цифр громкости: настройка переводит готовую строку в UI.</summary>
    public Microsoft.UI.Xaml.Visibility VolumeCountVisibility => _showVolumeCount
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    private bool _showAppIcons = true;

    /// <summary>
    /// Настоящие значки приложений и окон в результатах поиска (настройка). При выключении
    /// строки показывают глиф категории на тематической плитке.
    /// </summary>
    public bool ShowAppIcons
    {
        get => _showAppIcons;
        set
        {
            if (Set(ref _showAppIcons, value))
            {
                if (value)
                {
                    LoadResultIcons();
                }
                else
                {
                    foreach (var item in Results)
                    {
                        item.Icon = null;
                    }
                }
            }
        }
    }

    public bool BluetoothVisible
    {
        get => _bluetoothVisible;
        set => Set(ref _bluetoothVisible, value);
    }

    /// <summary>Все подключённые устройства с зарядом, отсортированные по имени.</summary>
    public IReadOnlyList<DeviceRowViewModel> Devices { get; private set; } =
        Array.Empty<DeviceRowViewModel>();
    private IReadOnlyList<WirelessDeviceInfo> _lastDevices = [];
    private bool _disposed;

    /// <summary>
    /// Значки устройств, которые помещаются в строку верхней панели: первые
    /// <see cref="DeviceRowLimit"/> из <see cref="Devices"/>. Когда устройств больше,
    /// строка целиком сворачивается в один значок.
    /// </summary>
    public IReadOnlyList<DeviceRowViewModel> VisibleDevices
    {
        get => _visibleDevices;
        private set => Set(ref _visibleDevices, value);
    }

    /// <summary>Есть ли хотя бы одно устройство с зарядом.</summary>
    public bool HasDevices
    {
        get => _hasDevices;
        private set => Set(ref _hasDevices, value);
    }

    /// <summary>
    /// Устройств больше, чем помещается в строку: вместо строки значков показывается
    /// один общий значок, при наведении на который раскрывается список всех устройств.
    /// </summary>
    public bool DevicesCollapsed
    {
        get => _devicesCollapsed;
        private set => Set(ref _devicesCollapsed, value);
    }

    /// <summary>
    /// Сколько значков устройств помещается в строку (настройка «Значков устройств в строке»).
    /// </summary>
    public int DeviceRowLimit
    {
        get => _deviceRowLimit;
        set
        {
            if (Set(ref _deviceRowLimit, value))
            {
                RebuildDeviceRows();
            }
        }
    }

    /// <summary>Строка устройств раскрыта: значки и список обновляются одним методом.</summary>
    private void RebuildDeviceRows()
    {
        HasDevices = Devices.Count > 0;
        DevicesCollapsed = Devices.Count > DeviceRowLimit;
        VisibleDevices = DevicesCollapsed
            ? Array.Empty<DeviceRowViewModel>()
            : Devices.Take(DeviceRowLimit).ToList();
    }

    /// <summary>
    /// Обновляет список подключённых устройств. Опрос дерева PnP дороже остальных
    /// индикаторов, поэтому он идёт не чаще раза в 5 секунд, без наложения запросов,
    /// и в фоне: поток UI ждёт только готовый список.
    /// </summary>
    private void RefreshDevices()
    {
        if (_devicesChecking || Environment.TickCount64 < _nextDevicesCheck)
        {
            return;
        }

        _devicesChecking = true;
        _nextDevicesCheck = Environment.TickCount64 + 5000;
        _ = RefreshDevicesAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        try
        {
            var devices = await Task.Run(DeviceBatteryProvider.GetDevices);
            if (_disposed || _lastDevices.SequenceEqual(devices))
            {
                return;
            }

            _lastDevices = devices;
            Devices = devices
                .Select(device => new DeviceRowViewModel(device))
                .ToList();
            RebuildDeviceRows();
            OnPropertyChanged(nameof(Devices));
        }
        catch
        {
            // Отказ PnP не должен ломать остальные индикаторы: строка просто не обновится.
        }
        finally
        {
            _devicesChecking = false;
        }
    }

    private string _clockDate = string.Empty;
    private string _batteryText = string.Empty;
    private string _batteryGlyph = "\uE83F";
    private string _networkGlyph = "\uE702";
    private string _networkText = "Нет сети";
    private string _searchText = string.Empty;
    private GlanceResultViewModel? _selectedResult;
    private int _searchGeneration;
    private int _appliedSearchGeneration;
    private Task _searchTask = Task.CompletedTask;
    private readonly HashSet<(string Path, int Size)> _pendingResultIcons = [];
    private bool _hasBattery;
    private bool _isCharging;
    private bool _isOnline;
    private double _iconScale = 1.0;
    private GpuUsageProvider? _gpu;
    private bool _statusReading;
    private int _cpuPercent;
    private int _gpuPercent;
    private bool _hasGpu;

    public TopBarViewModel(
        IWindowManager windows,
        IApplicationLauncher launcher,
        GlanceSearchCatalog catalog,
        ISettingsManager settings,
        IEventManager events,
        DispatcherQueue dispatcher)
    {
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);

        QuickSettings = new QuickSettingsViewModel(settings, new SystemVolumeProvider());
        Calendar = new CalendarViewModel();

        _foregroundChanged = events.Subscribe<ForegroundWindowChanged>(OnForegroundChanged);

        _timer = _dispatcher.CreateTimer();
        _timer.Interval = RefreshInterval;
        _timer.Tick += (_, _) => RefreshClockAndStatus();

        _timer.Start();

        // Громкость опрашивается чаще: индикатор должен появляться сразу после
        // нажатия клавиш мультимедиа, а не через секунду.
        QuickSettings.TrackVolumeAlways = true;
        _volumeTimer = _dispatcher.CreateTimer();
        _volumeTimer.Interval = VolumeRefreshInterval;
        _volumeTimer.Tick += (_, _) => QuickSettings.RefreshVolume();
        _volumeTimer.Start();

        RefreshClockAndStatus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Состояние popover «Центр управления» (D1).</summary>
    public QuickSettingsViewModel QuickSettings { get; }

    /// <summary>Состояние popover часов и календаря (D4).</summary>
    public CalendarViewModel Calendar { get; }

    public string AppName
    {
        get => _appName;
        private set
        {
            if (Set(ref _appName, value))
                OnPropertyChanged(nameof(AppInitial));
        }
    }

    /// <summary>
    /// Однотонный значок активного приложения. До загрузки показывается инициал.
    /// </summary>
    public ImageSource? AppIcon
    {
        get => _appIcon;
        private set
        {
            if (Set(ref _appIcon, value))
            {
                OnPropertyChanged(nameof(HasAppIcon));
                OnPropertyChanged(nameof(IsAppIconFallback));
            }
        }
    }

    public bool HasAppIcon => _appIcon is not null;

    /// <summary>Плитка-инициал показывается только пока настоящий значок не загружен.</summary>
    public bool IsAppIconFallback => _appIcon is null && !IsDesktopAppIcon;

    public bool IsDesktopAppIcon => _appIconPath == DesktopIconKey;

    public string AppInitial =>
        string.IsNullOrEmpty(_appName) ? "?" : char.ToUpperInvariant(_appName[0]).ToString();

    public string ClockTime
    {
        get => _clockTime;
        private set => Set(ref _clockTime, value);
    }

    public string ClockDate
    {
        get => _clockDate;
        private set => Set(ref _clockDate, value);
    }

    public string BatteryText
    {
        get => _batteryText;
        private set => Set(ref _batteryText, value);
    }

    public string BatteryGlyph
    {
        get => _batteryGlyph;
        private set => Set(ref _batteryGlyph, value);
    }

    /// <summary>Загрузка процессора в виде «ЦП 12 %» для правого pill (A6).</summary>
    public string CpuText => string.Create(CultureInfo.CurrentCulture, $"ЦП {_cpuPercent}%");

    /// <summary>Загрузка графического процессора в виде «ГП 7 %» для правого pill (A6).</summary>
    public string GpuText => string.Create(CultureInfo.CurrentCulture, $"ГП {_gpuPercent}%");

    public int CpuPercent
    {
        get => _cpuPercent;
        private set
        {
            if (Set(ref _cpuPercent, value))
            {
                OnPropertyChanged(nameof(CpuText));
            }
        }
    }

    public int GpuPercent
    {
        get => _gpuPercent;
        private set
        {
            if (Set(ref _gpuPercent, value))
            {
                OnPropertyChanged(nameof(GpuText));
            }
        }
    }

    /// <summary>
    /// Есть ли GPU с доступным счётчиком загрузки: индикатор показывается только тогда,
    /// когда счётчик существует и вернул хотя бы один движок.
    /// </summary>
    public bool HasGpu
    {
        get => _hasGpu;
        private set => Set(ref _hasGpu, value);
    }

    private int AppIconRasterEdge => Math.Clamp((int)Math.Round(AppIconDips * _iconScale), 1, MaxIconPixels);

    internal void SetAppIconInk(Color ink)
    {
        if (_appIconInk.Equals(ink)) return;
        _appIconInk = ink;
        PaintAppIcon();
    }

    /// <summary>
    /// Пересчитывает значки под масштаб монитора (I6). При смене масштаба кэш сбрасывается:
    /// значки, запрошенные под прежний размер, пришлось бы растягивать.
    /// </summary>
    public void SetIconScale(double scale)
    {
        if (scale <= 0 || Math.Abs(scale - _iconScale) < 0.001)
        {
            return;
        }

        _iconScale = scale;
        _resultIconCache.Clear();
        PaintAppIcon();
    }

    public string NetworkGlyph
    {
        get => _networkGlyph;
        private set => Set(ref _networkGlyph, value);
    }

    public string NetworkText
    {
        get => _networkText;
        private set => Set(ref _networkText, value);
    }

    public bool IsOnline
    {
        get => _isOnline;
        private set => Set(ref _isOnline, value);
    }

    public bool HasBattery
    {
        get => _hasBattery;
        private set => Set(ref _hasBattery, value);
    }

    public bool IsCharging
    {
        get => _isCharging;
        private set => Set(ref _isCharging, value);
    }

    /// <summary>
    /// Текст строки поиска Glance (B1). Изменение запускает ранжирование кандидатов;
    /// результаты появляются в <see cref="Results"/>.
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            var hadQuery = HasQuery;
            if (!Set(ref _searchText, value))
            {
                return;
            }

            if (hadQuery != HasQuery)
            {
                OnPropertyChanged(nameof(HasQuery));
            }
            _searchTask = UpdateResultsAsync();
        }
    }

    /// <summary>Результаты поиска в порядке убывания релевантности.</summary>
    public ObservableCollection<GlanceResultViewModel> Results { get; } = [];

    /// <summary>Выбранная клавиатурой строка результата.</summary>
    public GlanceResultViewModel? SelectedResult
    {
        get => _selectedResult;
        set => Set(ref _selectedResult, value);
    }

    /// <summary>Есть ли найденные результаты.</summary>
    public bool HasResults => Results.Count > 0;

    /// <summary>В строке поиска есть запрос (не только пробелы).</summary>
    public bool HasQuery => !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>Показать текст о текущем состоянии поиска над пустой выдачей.</summary>
    public bool ShowSearchMessage => HasQuery && !HasResults;

    public string SearchMessage => _searchFailed
        ? "Не удалось выполнить поиск"
        : _appliedSearchGeneration != _searchGeneration || !_catalog.IsApplicationListLoaded
            ? "Ищу приложения…"
            : "Ничего не найдено";

    private bool _searchFailed;
    private bool _activatingSearchResult;

    /// <summary>
    /// Просьба вывести главное окно Glaze Shell (команда <c>open-shell</c>). Окно
    /// верхней панели не владеет главным окном, поэтому переключает его владелец —
    /// приложение.
    /// </summary>
    public event EventHandler? ActivateRequested;

    /// <summary>
    /// Просьба открыть проводник Glaze Shell (команда <c>open-explorer</c>); аргумент — папка,
    /// которую нужно показать, или <c>null</c> для папки по умолчанию. Окном Explorer владеет
    /// приложение, поэтому панель только сообщает о желании.
    /// </summary>
    public event EventHandler<string?>? ExplorerRequested;

    /// <summary>Очищает строку поиска вместе с панелью результатов.</summary>
    public void ClearSearch() => SearchText = string.Empty;

    /// <summary>
    /// Открывает или закрывает popover «Центр управления» (D1). Открытие закрывает поиск
    /// и календарь: все панели живут под верхней панелью в одном месте.
    /// </summary>
    public void ToggleQuickSettings()
    {
        var open = !QuickSettings.IsOpen;
        QuickSettings.IsOpen = open;
    }

    /// <summary>Закрывает popover «Центр управления», не трогая поиск.</summary>
    public void CloseQuickSettings() => QuickSettings.IsOpen = false;

    /// <summary>
    /// Открывает или закрывает popover часов и календаря (D4). Открытие закрывает поиск
    /// и «Центр управления»; при каждом открытии показывается текущий месяц.
    /// </summary>
    public void ToggleCalendar()
    {
        var open = !Calendar.IsOpen;
        Calendar.IsOpen = open;
    }

    /// <summary>Закрывает popover календаря, не трогая поиск.</summary>
    public void CloseCalendar() => Calendar.IsOpen = false;

    /// <summary>Сдвигает выбор по списку результатов на <paramref name="offset"/> позиций.</summary>
    public void MoveSelection(int offset)
    {
        if (Results.Count == 0)
        {
            return;
        }

        var current = SelectedResult is null ? -1 : Results.IndexOf(SelectedResult);
        var next = Math.Clamp(current + offset, 0, Results.Count - 1);
        SelectedResult = Results[next];
    }

    /// <summary>
    /// Открывает выбранный результат: запускает приложение, переключает окно, открывает
    /// страницу настроек или выполняет команду. Строка поиска очищается, панель скрывается.
    /// </summary>
    public async Task ActivateSelectedAsync(GlanceResultViewModel? clicked = null)
    {
        if (_activatingSearchResult || !HasQuery) return;
        var generation = _searchGeneration;
        if (clicked is not null && _appliedSearchGeneration != generation) return;
        if (_appliedSearchGeneration != generation)
        {
            await _searchTask;
            if (generation != _searchGeneration || _appliedSearchGeneration != generation)
            {
                return;
            }
        }

        var selected = clicked ?? SelectedResult;
        if (_activatingSearchResult || selected is null || !Results.Contains(selected)) return;

        _activatingSearchResult = true;
        var result = selected.Result;
        ClearSearch();

        try
        {
            switch (result.Kind)
            {
                case GlanceResultKind.Application:
                    await _launcher.LaunchAsync(result.Id);
                    break;

                case GlanceResultKind.Window:
                    _windows.FocusWindow(result.Id);
                    break;

                case GlanceResultKind.Setting:
                    OpenShellTarget(result.Id);
                    break;

                case GlanceResultKind.Command:
                    await RunCommandAsync(result.Id);
                    break;

                default:
                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Glance: opening '{result.Id}' failed. {exception}");
        }
        finally
        {
            _activatingSearchResult = false;
        }
    }

    private async Task UpdateResultsAsync()
    {
        var query = _searchText;
        var generation = ++_searchGeneration;
        _searchFailed = false;
        OnPropertyChanged(nameof(ShowSearchMessage));
        OnPropertyChanged(nameof(SearchMessage));
        if (string.IsNullOrWhiteSpace(query))
        {
            ApplyResults([]);
            return;
        }

        // Wait for the latest keystroke and do enumeration and ranking off the UI thread.
        await Task.Delay(65);
        if (generation != _searchGeneration)
        {
            return;
        }

        try
        {
            var ranked = await RankQueryAsync(query);
            if (generation != _searchGeneration)
            {
                return;
            }

            ApplyResults(ranked.Select(result => new GlanceResultViewModel(result)));
            if (!_catalog.IsApplicationListLoaded)
            {
                await _catalog.EnsureApplicationsAsync();
                if (generation == _searchGeneration)
                {
                    ranked = await RankQueryAsync(query);
                    if (generation == _searchGeneration)
                    {
                        ApplyResults(ranked.Select(result => new GlanceResultViewModel(result)));
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Glance: search failed. {exception}");
            if (generation == _searchGeneration)
            {
                _searchFailed = true;
                ApplyResults([]);
            }
        }
    }

    private Task<IReadOnlyList<GlanceResult>> RankQueryAsync(string query) =>
        Task.Run(() => GlanceRanker.Rank(_catalog.BuildCandidates(), query, MaxResults));

    private void ApplyResults(IEnumerable<GlanceResultViewModel> results)
    {
        _appliedSearchGeneration = _searchGeneration;
        var hadResults = HasResults;
        var selected = SelectedResult;
        var next = results.ToList();
        for (var index = Results.Count - 1; index >= 0; index--)
        {
            if (!next.Any(item => item.Result.Kind == Results[index].Result.Kind && item.Result.Id == Results[index].Result.Id))
            {
                Results.RemoveAt(index);
            }
        }

        for (var index = 0; index < next.Count; index++)
        {
            var existing = Results.FirstOrDefault(item => item.Result.Kind == next[index].Result.Kind && item.Result.Id == next[index].Result.Id);
            if (existing is null)
            {
                Results.Insert(index, next[index]);
            }
            else
            {
                var previousIndex = Results.IndexOf(existing);
                if (previousIndex != index)
                {
                    Results.Move(previousIndex, index);
                }
                if (existing.Result != next[index].Result)
                {
                    Results[index] = next[index];
                    if (selected == existing)
                    {
                        selected = next[index];
                    }
                }
            }
        }

        SelectedResult = selected is not null && Results.Contains(selected) ? selected : Results.FirstOrDefault();
        if (hadResults != HasResults)
        {
            OnPropertyChanged(nameof(HasResults));
        }
        OnPropertyChanged(nameof(ShowSearchMessage));
        OnPropertyChanged(nameof(SearchMessage));

        if (ShowAppIcons)
        {
            LoadResultIcons();
        }
    }

    /// <summary>
    /// Загружает настоящие значки приложений и окон для текущих строк результатов. Значок
    /// достаётся shell-ом в фоне и кэшируется по пути; готовое изображение создаётся на
    /// потоке интерфейса. Строка могла исчезнуть или смениться, пока значок грузился:
    /// устаревший значок не применяется.
    /// </summary>
    private void LoadResultIcons()
    {
        var size = GetResultIconSize();

        foreach (var item in Results)
        {
            var path = item.IconPath;

            if (item.Icon is not null || string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (_resultIconCache.TryGetValue(path, out var cached))
            {
                item.Icon = cached;
                continue;
            }

            var request = (Path: path, Size: size);
            if (!_pendingResultIcons.Add(request))
            {
                continue;
            }

            _ = Task.Run(() =>
            {
                IconPixels? pixels = null;
                try
                {
                    pixels = ShellIconProvider.TryReadExecutableIcon(request.Path, request.Size)
                        ?? ShellIconProvider.TryGetIcon(request.Path, request.Size);
                }
                finally
                {
                    _ = _dispatcher.TryEnqueue(() =>
                    {
                        _pendingResultIcons.Remove(request);
                        if (!_disposed && ShowAppIcons && request.Size == GetResultIconSize() &&
                            pixels is not null && IconBitmap.Create(pixels, request.Size) is { } source)
                        {
                            _resultIconCache[request.Path] = source;
                            foreach (var result in Results.Where(result => string.Equals(result.IconPath, request.Path, StringComparison.OrdinalIgnoreCase)))
                            {
                                result.Icon = source;
                            }
                        }
                    });
                }
            });
        }
    }

    private int GetResultIconSize() =>
        Math.Clamp(
            (int)Math.Round(GlanceResultViewModel.IconDips * GlanceResultViewModel.IconOversample * _iconScale),
            (int)(GlanceResultViewModel.IconDips * GlanceResultViewModel.IconOversample),
            GlanceResultViewModel.MaxIconPixels);

    private async Task RunCommandAsync(string commandId)
    {
        switch (commandId)
        {
            case "open-shell":
                ActivateRequested?.Invoke(this, EventArgs.Empty);
                break;

            case "open-explorer":
                ExplorerRequested?.Invoke(this, null);
                break;

            case "refresh-apps":
                await _catalog.RefreshApplicationsAsync();
                break;

            case "open-downloads":
                OpenShellTarget("shell:Downloads");
                break;

            case "open-recycle-bin":
                OpenShellTarget("shell:RecycleBinFolder");
                break;

            default:
                break;
        }
    }

    /// <summary>Открывает системную цель оболочки (например, <c>ms-settings:display</c>) через ShellExecute.</summary>
    private static void OpenShellTarget(string target) => ShellTargets.Open(target);

    public void Dispose()
    {
        _disposed = true;
        _searchGeneration++;
        _timer.Stop();
        _volumeTimer.Stop();
        _foregroundChanged.Dispose();
        QuickSettings.Dispose();
        if (!_statusReading) _gpu?.Dispose();
    }

    private void OnForegroundChanged(ForegroundWindowChanged changed)
    {
        // Событие приходит с потока трекера окон: обновление состояния панели
        // переносится на поток интерфейса.
        _ = _dispatcher.TryEnqueue(() =>
        {
            if (Microsoft.UI.Xaml.Application.Current is App app &&
                (changed.Window is { } window ? app.IsReplacedSystemMenu((uint)window.ProcessId) : app.IsStartMenuOpen))
            {
                return;
            }

            ApplyForeground(changed.Window);
        });
    }

    /// <summary>
    /// Обновляет левую плитку по активному окну. Событие трекера окон приходит только для
    /// чужих окон, поэтому возврат в Glaze Shell по нему не виден: полное чтение окна
    /// выполняется при смене процесса активного окна.
    /// </summary>
    public void RefreshForeground()
    {
        WindowInfo? foreground;

        try
        {
            foreground = _windows.GetForegroundWindow();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.TopBar: reading the foreground window failed. {exception}");
            return;
        }

        if (foreground is null)
        {
            AppName = DefaultAppName;
            ApplyAppIcon(Environment.ProcessPath);
            return;
        }

        // В фокусе сама оболочка — плитка показывает Glaze Shell, как строка меню macOS
        // показывает активное приложение, а не предыдущее.
        if (foreground.ProcessId == _ownProcessId)
        {
            AppName = DefaultAppName;
            ApplyAppIcon(Environment.ProcessPath);
            return;
        }

        ApplyForeground(foreground);
    }

    private void ApplyForeground(WindowInfo? window)
    {
        if (window is null)
        {
            AppName = DefaultAppName;
            ApplyAppIcon(Environment.ProcessPath);
            return;
        }

        // Окна самого Glaze Shell не должны подменять имя активного приложения:
        // трекер может прислать их, если пропуск собственного процесса выключен.
        if (window.ProcessId == _ownProcessId)
        {
            return;
        }

        // Событие приходит без сведений о процессе, поэтому имя уточняется по идентификатору.
        var resolved = window.ProcessName is null ? _windows.GetWindow(window.Id) ?? window : window;

        // Рабочий стол — тоже foreground-окно, но имя процесса у него ничего не объясняет.
        if (IsDesktop(resolved))
        {
            AppName = DesktopName;
            ApplyAppIcon(DesktopIconKey);
            return;
        }

        var name = ApplicationNameResolver.GetFriendlyName(resolved.ProcessId)
            ?? resolved.ProcessName;

        AppName = string.IsNullOrWhiteSpace(name) ? DefaultAppName : name;


        ApplyAppIcon(resolved.ExecutablePath);
    }

    /// <summary>Окно рабочего стола: оболочка Explorer без заголовка документа.</summary>
    private static bool IsDesktop(WindowInfo window) =>
        string.Equals(window.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(window.Title) ||
         string.Equals(window.Title, "Program Manager", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Показывает значок приложения в левой плитке. Значок достаётся в фоне и кэшируется по
    /// пути: извлечение иконки через shell — небыстрая операция, а <c>WriteableBitmap</c>
    /// обязан создаваться на потоке интерфейса. Пока значка нет, плитка показывает букву.
    /// </summary>
    private void ApplyAppIcon(string? path)
    {
        if (string.Equals(path, _appIconPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _appIconPath = path;
        PaintAppIcon();
        OnPropertyChanged(nameof(IsDesktopAppIcon));
        OnPropertyChanged(nameof(IsAppIconFallback));

        if (string.IsNullOrWhiteSpace(path) || path == DesktopIconKey ||
            _iconCache.ContainsKey(path) || !_pendingAppIcons.Add(path))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var pixels = ShellIconProvider.TryReadExecutableIcon(path, AppIconSourcePixels)
                ?? ShellIconProvider.TryGetIcon(path, AppIconSourcePixels);
            _ = _dispatcher.TryEnqueue(() =>
            {
                _pendingAppIcons.Remove(path);
                if (_disposed) return;
                if (_iconCache.Count >= 128)
                {
                    foreach (var old in _iconCache.Keys
                        .Where(key => !string.Equals(key, _appIconPath, StringComparison.OrdinalIgnoreCase)).Take(32).ToArray())
                        _iconCache.Remove(old);
                }
                _iconCache[path] = pixels;
                if (string.Equals(path, _appIconPath, StringComparison.OrdinalIgnoreCase)) PaintAppIcon();
            });
        });
    }

    private void PaintAppIcon()
    {
        AppIcon = _appIconPath is { } path && _iconCache.TryGetValue(path, out var pixels) && pixels is not null
            ? IconBitmap.CreateCompactMonochrome(pixels, AppIconRasterEdge, _appIconInk)
            : null;
    }

    private void RefreshClockAndStatus()
    {
        var now = DateTime.Now;
        ClockTime = now.ToString("HH:mm", CultureInfo.CurrentCulture);
        ClockDate = now.ToString("ddd, d MMM", CultureInfo.CurrentCulture);

        RefreshBluetoothStatus();
        RefreshDevices();
        if (_statusReading) return;
        _statusReading = true;
        _ = RefreshSystemStatusAsync();
    }

    private async Task RefreshSystemStatusAsync()
    {
        try
        {
            // PDH and network discovery can block. Run one read at a time away from
            // the compositor/UI dispatcher; publish the snapshot back on that queue.
            var status = await Task.Run(() =>
            {
                var power = SystemStatusProvider.GetPowerStatus();
                var online = SystemStatusProvider.IsNetworkAvailable();
                var cpu = (int)Math.Round(SystemStatusProvider.GetCpuUsage());
                var hasGpu = (_gpu ??= new GpuUsageProvider()).TryGetUsage(out var gpu);
                return (Power: power, Online: online, Cpu: cpu, HasGpu: hasGpu, Gpu: (int)Math.Round(gpu));
            });
            if (_disposed) return;

            HasBattery = status.Power.HasBattery;
            IsCharging = status.Power.IsCharging;
            BatteryGlyph = IsCharging ? "\uE83E" : "\uE83F";
            BatteryText = HasBattery
                ? string.Create(CultureInfo.CurrentCulture, $"{status.Power.BatteryPercent}%")
                : "Сеть";
            IsOnline = status.Online;
            NetworkGlyph = IsOnline ? "\uE701" : "\uE702";
            NetworkText = IsOnline ? "В сети" : "Нет сети";
            CpuPercent = status.Cpu;
            HasGpu = status.HasGpu;
            if (HasGpu) GpuPercent = status.Gpu;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.TopBar: system status could not be read. {exception}");
        }
        finally
        {
            _statusReading = false;
            // Dispose never releases the native counter while a sample owns it.
            if (_disposed) _gpu?.Dispose();
        }
    }

    private void RefreshBluetoothStatus()
    {
        // Опрос адаптера и устройств дороже остальных индикаторов, поэтому он идёт
        // не чаще раза в 5 секунд и без наложения запросов.
        if (_bluetoothChecking || Environment.TickCount64 < _nextBluetoothCheck)
        {
            return;
        }

        _bluetoothChecking = true;
        _nextBluetoothCheck = Environment.TickCount64 + 5000;
        _ = RefreshBluetoothStatusAsync();
    }

    private async Task RefreshBluetoothStatusAsync()
    {
        try
        {
            BluetoothVisible = await GlazeShell.Windows.SystemStatus.BluetoothStatusProvider.HasAdapterAsync();
        }
        catch
        {
            BluetoothVisible = false;
        }
        finally
        {
            _bluetoothChecking = false;
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);

        if (propertyName == nameof(AppName))
        {
            OnPropertyChanged(nameof(AppInitial));
        }

        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
