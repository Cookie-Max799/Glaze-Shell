using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using GlazeShell.Core.Discovery;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Services;
using GlazeShell.Core.Settings;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using CoreApplication = GlazeShell.Core.Models.Application;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;

namespace GlazeShell.App.Presentation;

/// <summary>Вид плитки dock: элемент панели или разделитель между секциями.</summary>
public enum DockItemKind
{
    Start,
    Application,
    Folder,
    Trash,
    Separator,
}

/// <summary>
/// Состояние одной плитки dock (A1): имя, значок, признак запущенного приложения и
/// признак закрепления. Значок грузится асинхронно; пока он не получен, плитка показывает
/// букву на градиенте, поэтому панель не «мигает» пустотой.
/// </summary>
public sealed class DockItemViewModel : INotifyPropertyChanged
{
    internal const double BaseTileDips = 34;
    internal const double BaseIconDips = 28;

    private double _layoutScale = 1;
    private ImageSource? _icon;
    private bool _isRunning;
    private int _windowCount;

    public DockItemViewModel(
        DockItemKind kind,
        string key,
        string name,
        string? applicationId = null,
        string? executablePath = null,
        bool isPinned = false,
        string? glyph = null)
    {
        Kind = kind;
        Key = key;
        Name = name;
        ApplicationId = applicationId;
        ExecutablePath = executablePath;
        IsPinned = isPinned;
        Glyph = glyph;
        FallbackBrush = CreateFallbackBrush(key);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DockItemKind Kind { get; }

    public double TileDips => BaseTileDips * _layoutScale;

    public double IconDips => BaseIconDips * _layoutScale;

    internal void SetLayoutScale(double scale)
    {
        if (_layoutScale == scale)
        {
            return;
        }

        _layoutScale = scale;
        OnPropertyChanged(nameof(TileDips));
        OnPropertyChanged(nameof(IconDips));
    }

    /// <summary>Устойчивый ключ элемента: по нему обновляется состояние без пересоздания плитки.</summary>
    public string Key { get; }

    public string Name { get; }

    public string? ApplicationId { get; }

    /// <summary>Путь к файлу, из которого берётся значок: исполняемый файл или файл иконки.</summary>
    public string? ExecutablePath { get; }

    public bool IsPinned { get; }

    /// <summary>
    /// Глиф Segoe Fluent Icons для системных плиток (папка «Загрузки», корзина), если
    /// у элемента нет настоящей иконки.
    /// </summary>
    public string? Glyph { get; }

    public bool HasGlyph => !string.IsNullOrEmpty(Glyph);

    public bool IsStart => Kind == DockItemKind.Start;

    public bool IsFolder => Kind == DockItemKind.Folder;

    public bool IsTrash => Kind == DockItemKind.Trash;

    public bool IsSeparator => Kind == DockItemKind.Separator;

    public Visibility TileVisibility =>
        Kind == DockItemKind.Separator ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SeparatorVisibility =>
        Kind == DockItemKind.Separator ? Visibility.Visible : Visibility.Collapsed;

    public string Initial =>
        string.IsNullOrWhiteSpace(Name) ? "?" : StringInfo.GetNextTextElement(Name.TrimStart()).ToUpperInvariant();

    /// <summary>Запасной фон плитки: устойчивый пастельный градиент по ключу элемента.</summary>
    public Brush FallbackBrush { get; }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (!Set(ref _icon, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasIcon));
            OnPropertyChanged(nameof(HasPlate));
            OnPropertyChanged(nameof(ShowLetter));
        }
    }

    public bool HasIcon => _icon is not null;

    /// <summary>Показывать ли пастельную подложку плитки: она нужна, когда нет настоящей иконки.</summary>
    public bool HasPlate => _icon is null;

    /// <summary>Показывать ли букву-заглушку: только когда нет ни иконки, ни глифа.</summary>
    public bool ShowLetter => _icon is null && !HasGlyph;

    public bool IsRunning
    {
        get => _isRunning;
        set => Set(ref _isRunning, value);
    }

    public int WindowCount
    {
        get => _windowCount;
        set
        {
            if (Set(ref _windowCount, value))
            {
                OnPropertyChanged(nameof(ToolTip));
            }
        }
    }

    public string ToolTip => _windowCount > 1 ? $"{Name} — окон: {_windowCount}" : Name;

    public string PinLabel => IsPinned ? "Открепить из Dock" : "Закрепить в Dock";

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static LinearGradientBrush CreateFallbackBrush(string seed)
    {
        // Stable across runs; darker pastel stops maintain contrast with the white letter.
        var hash = 2166136261u;
        foreach (var character in seed) hash = unchecked((hash ^ character) * 16777619);
        var hue = (double)(hash % 360);

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };

        brush.GradientStops.Add(new GradientStop { Color = FromHsl(hue, 0.50, 0.31), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = FromHsl((hue + 28) % 360, 0.56, 0.23), Offset = 1 });

        return brush;
    }

    private static Color FromHsl(double hue, double saturation, double lightness)
    {
        var c = (1 - Math.Abs((2 * lightness) - 1)) * saturation;
        var x = c * (1 - Math.Abs(((hue / 60) % 2) - 1));
        var m = lightness - (c / 2);

        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };

        return Color.FromArgb(
            255,
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>
/// Состояние плавающего dock (A1, базовый слайс): плитка «Пуск», закреплённые приложения
/// и запущенные приложения с индикатором. Список закреплённых хранится в настройках,
/// запущенные определяются по окнам и обновляются с коалесцированием событий.
/// </summary>
public sealed class DockViewModel : IDisposable
{
    /// <summary>Задержка перед пересборкой списка запущенных: окна появляются пачкой.</summary>
    private static readonly TimeSpan RunningRefreshDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Логический размер значка плитки: 32 DIP — ровно столько, сколько занимает значок
    /// в 40-пиксельной плитке. Запрос в device-пикселях (32 × масштаб монитора) даёт
    /// чёткое изображение в покое без лишнего ресемплинга.
    /// </summary>
    private double _layoutScale = 1;

    /// <summary>Верхняя граница запроса значка: защита от неверного масштаба монитора.</summary>
    private const int MaxIconPixels = 256;

    private readonly IApplicationManager _applications;
    private readonly IApplicationLauncher _launcher;
    private readonly IWindowManager _windows;
    private readonly ISettingsManager _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly int _ownProcessId = Environment.ProcessId;

    internal const string DesktopFilePrefix = "desktop-file:";
    private readonly IDisposable _settingsChanged;
    private readonly IDisposable _windowOpened;
    private readonly IDisposable _windowClosed;
    private readonly IDisposable _windowStateChanged;
    private readonly IDisposable _explorerFolderChanged;
    private readonly EventCoalescer _runningRefresh;

    private readonly List<CoreApplication> _apps = [];
    private readonly Dictionary<string, CoreApplication> _appById = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pinnedIds = [];
    private readonly HashSet<string> _pinnedSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _runningIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DockItemViewModel> _itemsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IconLoad> _iconLoads = new(StringComparer.Ordinal);
    private readonly DockActivationGate _activationGate = new();
    private readonly Dictionary<string, string> _primaryWindowByAppId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _windowCountByAppId = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<WindowInfo> _downloadsWindows = [];
    private Task<IReadOnlyList<WindowInfo>?>? _downloadsRefresh;
    private bool _refreshDownloadsAgain;
    private string? _lastDownloadsWindowId;

    private bool _initialized;

    /// <summary>Масштаб монитора, под который запрашиваются значки (1.0 при 96 DPI).</summary>
    private double _iconScale = 1.0;

    /// <summary>Размер запроса значка в физических пикселях отображения.</summary>
    private int IconSize
    {
        get
        {
            var target = DockItemViewModel.BaseIconDips * _iconScale * DockSilhouette.TileHoverScale * 1.35;
            return target <= 64 ? 64 : target <= 96 ? 96 : target <= 128 ? 128 : MaxIconPixels;
        }
    }

    /// <summary>
    /// Пересчитывает значки под масштаб монитора (I6). Кэш сбрасывается: значки, запрошенные
    /// под прежний размер, пришлось бы растягивать на плитке.
    /// </summary>
    public void SetLayoutScale(double layoutScale, double displayScale)
    {
        if (_layoutScale != layoutScale)
        {
            _layoutScale = layoutScale;
            foreach (var item in _itemsByKey.Values)
            {
                item.SetLayoutScale(layoutScale);
            }
        }

        SetIconScale(layoutScale * displayScale);
    }

    private void SetIconScale(double scale)
    {
        if (scale <= 0 || Math.Abs(scale - _iconScale) < 0.001)
        {
            return;
        }

        _iconScale = scale;

        if (_initialized)
        {
            Rebuild();
        }
    }

    public DockViewModel(
        IApplicationManager applications,
        IApplicationLauncher launcher,
        IWindowManager windows,
        ISettingsManager settings,
        IEventManager events,
        DispatcherQueue dispatcher)
    {
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        ArgumentNullException.ThrowIfNull(events);

        _runningRefresh = new EventCoalescer(
            RunningRefreshDelay,
            QueueRebuild,
            EventCoalescer.FallbackErrorHandler("Dock"));

        _settingsChanged = events.Subscribe<SettingsChanged>(changed => _dispatcher.TryEnqueue(() =>
        {
            if (!_initialized) return;
            var pins = _settings.GetSettings().DockPinnedApps;
            if (_pinnedIds.SequenceEqual(pins, StringComparer.OrdinalIgnoreCase)) return;
            ApplyPins(pins);
            Rebuild();
            if (pins.Any(id => !TryResolvePinned(id, out _))) _ = RefreshCatalogAsync();
        }));
        _windowOpened = events.Subscribe<WindowOpened>(_ => _runningRefresh.Request());
        _windowClosed = events.Subscribe<WindowClosed>(_ => _runningRefresh.Request());
        _windowStateChanged = events.Subscribe<WindowStateChanged>(_ => _runningRefresh.Request());
        _explorerFolderChanged = events.Subscribe<ExplorerFolderChanged>(_ => _runningRefresh.Request());
    }

    /// <summary>Возникает при нажатии плитки «Пуск»: открывается меню «Пуск» Glaze Shell.</summary>
    public event EventHandler? StartRequested;

    public ObservableCollection<DockItemViewModel> Items { get; } = [];

    /// <summary>
    /// Загружает список приложений и закреплений и строит плитки. Ошибка обнаружения не
    /// прерывает работу: dock остаётся с плиткой «Пуск» и обновится по событиям окон.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            // Главное окно запускает сканирование первым, поэтому dock сначала ждёт готового
            // снимка: повторное сканирование здесь означало бы второй полный обход источников.
            var discovered = await DiscoverQuietlyAsync();
            if (!_initialized) return;

            foreach (var application in discovered)
            {
                if (_appById.TryAdd(application.Id, application))
                {
                    _apps.Add(application);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: application discovery failed. {exception}");
        }

        ApplyPins(_settings.GetSettings().DockPinnedApps);
        Rebuild();
    }

    /// <summary>
    /// Обрабатывает нажатие плитки: «Пуск» открывает меню приложений, запущенное
    /// приложение переключает на своё окно, а незапущенное — запускается.
    /// </summary>
    internal async Task ActivateItemAsync(DockItemViewModel item, Action? prepareFocusRetry = null,
        bool toggleForeground = true, Func<WindowInfo, Func<bool, bool>, Task>? animateMinimize = null,
        Func<WindowInfo, Task<bool>>? animateRestore = null,
        Func<Func<Task<ApplicationLaunchResult>>, Task<ApplicationLaunchResult>>? animateColdLaunch = null,
        Func<WindowInfo, Task<bool>>? animateNewDownloads = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsStart)
        {
            StartRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (item.IsFolder)
        {
            await ActivateDownloadsAsync(prepareFocusRetry, toggleForeground, animateMinimize, animateRestore,
                animateColdLaunch, animateNewDownloads);
            return;
        }

        if (item.IsTrash)
        {
            OpenShellTarget("shell:RecycleBinFolder");
            return;
        }

        if (item.ApplicationId is not { } applicationId)
        {
            return;
        }

        if (!_activationGate.TryBegin(applicationId, Environment.TickCount64)) return;
        var launched = false;
        try
        {
            launched = await ActivateApplicationAsync(item, applicationId, prepareFocusRetry, toggleForeground, animateMinimize, animateRestore, animateColdLaunch);
        }
        finally
        {
            _activationGate.Complete(applicationId, launched, Environment.TickCount64);
        }
    }

    private async Task<bool> ActivateApplicationAsync(DockItemViewModel item, string applicationId,
        Action? prepareFocusRetry, bool toggleForeground, Func<WindowInfo, Func<bool, bool>, Task>? animateMinimize,
        Func<WindowInfo, Task<bool>>? animateRestore,
        Func<Func<Task<ApplicationLaunchResult>>, Task<ApplicationLaunchResult>>? animateColdLaunch)
    {
        var isExplorer = IsExplorerItem(item);
        var origin = ReadActivationOrigin();
        _primaryWindowByAppId.TryGetValue(applicationId, out var cachedWindowId);
        if (DockActivationTarget.Resolve(GetWindows(item), cachedWindowId, origin.Window) is { } selected)
        {
            if (selected.State != WindowState.Minimized && IsForegroundWindow(selected.Id))
            {
                if (toggleForeground) await MinimizeDockWindowAsync(selected, animateMinimize);
                return false;
            }

            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (_windows.GetWindow(selected.Id) is not { } target ||
                    target.ProcessId != selected.ProcessId ||
                    (isExplorer && !FileExplorer.IsFolderWindow(target)))
                {
                    if (DockActivationTarget.Resolve(GetWindows(item), cachedWindowId: null) is not { } replacement)
                        break;
                    selected = replacement;
                    continue;
                }

                if (attempt == 0 && animateRestore is not null &&
                    await animateRestore(target)) return false;

                await FocusDockWindowAsync(target, origin, prepareFocusRetry);
                return false;
            }

            return false;
        }

        if (!_activationGate.CanLaunch(applicationId, Environment.TickCount64)) return false;

        var launched = false;
        try
        {
            if (isExplorer)
            {
                launched = await OpenDockTargetAsync(FileExplorer.Open, animateColdLaunch);
            }
            else if (GetPinnedFile(applicationId) is { } path)
            {
                launched = await OpenDockTargetAsync(() => ShellTargets.Open(path), animateColdLaunch);
            }
            else
            {
                Task<ApplicationLaunchResult> Launch() => _launcher.LaunchAsync(applicationId);
                launched = (await (animateColdLaunch is null ? Launch() : animateColdLaunch(Launch))).Started;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: launching '{applicationId}' failed. {exception}");
        }

        _runningRefresh.Request();
        return launched;
    }

    private async Task MinimizeDockWindowAsync(WindowInfo selected, Func<WindowInfo, Func<bool, bool>, Task>? animateMinimize)
    {
        var requested = false;
        bool Minimize(bool isolated)
        {
            if (requested || (animateMinimize is not null && !_initialized) ||
                _windows.GetWindow(selected.Id) is not { } current || current.ProcessId != selected.ProcessId ||
                current.State == WindowState.Minimized || !IsForegroundWindow(selected.Id)) return false;

            if (isolated)
            {
                if (!long.TryParse(current.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw))
                    return false;
                var identity = PreviewWindowIdentity.Read((nint)raw);
                if (identity.ProcessId != current.ProcessId || !NativeWindowMotion.TryQueueDockMinimize(identity))
                    return false;
                requested = true;
                return true;
            }

            requested = true;
            return _windows.MinimizeWindow(selected.Id);
        }

        try
        {
            if (animateMinimize is not null) await animateMinimize(selected, Minimize);
        }
        finally { _ = Minimize(false); }
    }

    private async Task ActivateDownloadsAsync(Action? prepareFocusRetry, bool toggleForeground,
        Func<WindowInfo, Func<bool, bool>, Task>? animateMinimize, Func<WindowInfo, Task<bool>>? animateRestore,
        Func<Func<Task<ApplicationLaunchResult>>, Task<ApplicationLaunchResult>>? animateColdLaunch,
        Func<WindowInfo, Task<bool>>? animateNewDownloads)
    {
        var target = FileExplorer.DownloadsTarget;
        if (!_activationGate.TryBegin(target, Environment.TickCount64)) return;
        var opened = false;
        var origin = ReadActivationOrigin();
        try
        {
            var refreshed = await RefreshDownloadsAsync();
            if (!_initialized) return;
            var candidates = new List<WindowInfo>();
            foreach (var existing in refreshed ?? _downloadsWindows)
            {
                if (_windows.GetWindow(existing.Id) is { } window && window.ProcessId == existing.ProcessId &&
                    FileExplorer.IsFolderWindow(window)) candidates.Add(window);
            }
            if (DockActivationTarget.Resolve(candidates, _lastDownloadsWindowId, origin.Window) is { } current)
            {
                _lastDownloadsWindowId = current.Id;
                if (current.State != WindowState.Minimized && IsForegroundWindow(current.Id))
                {
                    if (toggleForeground) await MinimizeDockWindowAsync(current, animateMinimize);
                    return;
                }
                if (animateRestore is not null && await animateRestore(current))
                    return;
                await FocusDockWindowAsync(current, origin, prepareFocusRetry);
                return;
            }

            if (refreshed is null || !_activationGate.CanLaunch(target, Environment.TickCount64)) return;
            _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out var foregroundPid);
            opened = await OpenDockTargetAsync(() => FileExplorer.OpenDownloads(animateNewDownloads is not null),
                animateColdLaunch);
            if (opened) _ = ObserveDownloadsLaunchAsync(animateNewDownloads, foreground, foregroundPid);
        }
        finally { _activationGate.Complete(target, opened, Environment.TickCount64, launchGraceMilliseconds: 2500); }
    }

    private async Task ObserveDownloadsLaunchAsync(Func<WindowInfo, Task<bool>>? animateNewDownloads,
        nint foreground, uint foregroundPid)
    {
        bool OriginUnchanged()
        {
            _ = OverlayWindow.TryGetForegroundWindow(out var current, out var pid);
            return current == foreground && pid == foregroundPid;
        }

        try
        {
            for (var attempt = 0; attempt < 24 && (_initialized || animateNewDownloads is not null); attempt++)
            {
                var windows = _initialized ? await RefreshDownloadsAsync() : await FileExplorer.FindDownloadsWindowsAsync();
                if (windows is { Count: > 0 })
                {
                    if (animateNewDownloads is null ||
                        DockActivationTarget.Resolve(windows, null) is not { State: WindowState.Minimized } window ||
                        !long.TryParse(window.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw)) return;
                    var identity = PreviewWindowIdentity.Read((nint)raw);
                    if (identity.ProcessId != window.ProcessId) return;
                    var revealed = false;
                    try
                    {
                        if (_initialized && OriginUnchanged()) revealed = await animateNewDownloads(window);
                    }
                    finally
                    {
                        if (!revealed) _ = NativeWindowMotion.ShowLaunchWindow(identity, OriginUnchanged());
                    }
                    return;
                }
                await Task.Delay(90);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: first Downloads window handoff failed. {exception.GetType().Name}");
        }
    }

    private Task<IReadOnlyList<WindowInfo>?> RefreshDownloadsAsync()
    {
        if (_downloadsRefresh is { IsCompleted: false } pending)
        {
            _refreshDownloadsAgain = true;
            return pending;
        }
        return _downloadsRefresh = ReadDownloadsAsync();
    }

    private async Task<IReadOnlyList<WindowInfo>?> ReadDownloadsAsync()
    {
        IReadOnlyList<WindowInfo>? current;
        do
        {
            _refreshDownloadsAgain = false;
            current = await FileExplorer.FindDownloadsWindowsAsync();
            if (!_initialized) return null;
            if (current is null) continue;

            var membershipChanged = current.Count != _downloadsWindows.Count || current.Any(window => !IsDownloadsWindow(window));
            _downloadsWindows = current;
            if (membershipChanged) Rebuild(refreshDownloads: false);
        }
        while (_refreshDownloadsAgain);
        return current;
    }

    private bool IsDownloadsWindow(WindowInfo window) =>
        _downloadsWindows.Any(candidate => candidate.Id == window.Id && candidate.ProcessId == window.ProcessId);

    private static async Task<bool> OpenDockTargetAsync(Action open,
        Func<Func<Task<ApplicationLaunchResult>>, Task<ApplicationLaunchResult>>? animateColdLaunch)
    {
        Task<ApplicationLaunchResult> Launch()
        {
            open();
            return Task.FromResult(ApplicationLaunchResult.Success(null));
        }

        return (await (animateColdLaunch is null ? Launch() : animateColdLaunch(Launch))).Started;
    }

    /// <summary>Закрепляет или открепляет приложение и сохраняет список закреплённых.</summary>
    public void TogglePinned(DockItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.ApplicationId is not { } applicationId)
        {
            return;
        }

        if (item.IsPinned)
        {
            _pinnedIds.RemoveAll(id => string.Equals(id, applicationId, StringComparison.OrdinalIgnoreCase));
            _pinnedSet.Remove(applicationId);
        }
        else if (_pinnedIds.Count < UserSettings.MaxDockPinnedApps)
        {
            _pinnedIds.Add(applicationId);
            _pinnedSet.Add(applicationId);
        }
        else
        {
            return;
        }

        PersistPins();
        Rebuild();
    }

    private bool IsExplorerItem(DockItemViewModel item) =>
        FileExplorer.IsApplication(item.ExecutablePath,
            item.ApplicationId is { } id && _appById.TryGetValue(id, out var app) ? app.ApplicationUserModelId : null);

    /// <summary>
    /// Окна приложения для контекстного меню плитки. Отбор тот же, что при пересборке
    /// dock: собственные окна, системные окна и окна без заголовка не считаются.
    /// Используется для команды открытия и контекстного меню, но не для отрисовки.
    /// </summary>
    internal async Task ActivatePreviewWindowAsync(DockItemViewModel? item, WindowInfo preview,
        Func<bool> isCurrent, Func<WindowInfo, Task<bool>>? animateRestore)
    {
        var applicationId = item?.IsFolder == true ? FileExplorer.DownloadsTarget : item?.ApplicationId;
        if (applicationId is not null && !_activationGate.TryBegin(applicationId, Environment.TickCount64)) return;

        try
        {
            if (!isCurrent() || _windows.GetWindow(preview.Id) is not { } current ||
                current.ProcessId != preview.ProcessId || (item?.IsFolder == true && !IsDownloadsWindow(current)))
                return;
            if (item?.IsFolder == true) _lastDownloadsWindowId = current.Id;
            if (IsForegroundWindow(current.Id)) return;
            var origin = ReadActivationOrigin();
            if (animateRestore is not null && await animateRestore(current)) return;

            if (isCurrent()) await FocusDockWindowAsync(current, origin, isCurrent: isCurrent);
        }
        finally
        {
            if (applicationId is not null)
                _activationGate.Complete(applicationId, launched: false, Environment.TickCount64);
        }
    }

    internal bool ClosePreviewWindow(WindowInfo preview) =>
        _windows.GetWindow(preview.Id) is { } current &&
        current.ProcessId == preview.ProcessId && CloseWindows([current]) == 1;

    public IReadOnlyList<WindowInfo> GetWindows(DockItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsFolder) return _downloadsWindows;
        if (ResolveWindowApplication(item) is not { } application) return [];

        try
        {
            var result = new List<WindowInfo>();
            var isExplorer = IsExplorerItem(item);

            foreach (var window in _windows.GetWindows())
            {
                if (MatchesDockWindow(application, isExplorer, window)) result.Add(window);
            }

            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: window lookup failed. {exception}");
            return [];
        }
    }

    internal int FindWindowTileIndex(WindowInfo window)
    {
        var current = _windows.GetWindow(window.Id);
        if (current is null || current.ProcessId != window.ProcessId) return -1;

        for (var index = 0; index < Items.Count; index++)
        {
            var item = Items[index];
            if (!item.IsRunning) continue;
            if (item.IsFolder ? IsDownloadsWindow(current) :
                ResolveWindowApplication(item) is { } application && MatchesDockWindow(application, IsExplorerItem(item), current))
                return index;
        }
        return -1;
    }

    private CoreApplication? ResolveWindowApplication(DockItemViewModel item)
    {
        if (item.ApplicationId is not { } applicationId) return null;
        if (TryResolvePinned(applicationId, out var application)) return application;
        return item.ExecutablePath is { Length: > 0 } path
            ? new CoreApplication(applicationId, item.Name, executablePath: path)
            : null;
    }

    private bool MatchesDockWindow(CoreApplication application, bool isExplorer, WindowInfo window)
    {
        if (window.ProcessId == _ownProcessId || window.Type is WindowType.None or WindowType.System ||
            string.IsNullOrWhiteSpace(window.Title)) return false;
        if (FileExplorer.HostsWindow(window) || isExplorer)
            return isExplorer && !IsDownloadsWindow(window) && FileExplorer.IsFolderWindow(window);
        return string.IsNullOrWhiteSpace(window.ExecutablePath)
            ? ApplicationProcessMatcher.Matches(application, null, window.ProcessName)
            : ApplicationProcessMatcher.MatchesExecutable(application, window.ExecutablePath);
    }

    /// <summary>
    /// Закрывает окна приложения вежливо, через <c>WM_CLOSE</c>: программа успевает
    /// спросить о несохранённых данных. Возвращает число окон, которым отправлено закрытие.
    /// </summary>
    /// <param name="all">Закрыть все окна приложения, а не только активное.</param>
    public int CloseWindows(IReadOnlyList<WindowInfo> windows)
    {
        var closed = 0;

        foreach (var window in windows)
        {
            if (_windows.CloseWindow(window.Id))
            {
                closed++;
            }
        }

        if (closed > 0)
        {
            _runningRefresh.Request();
        }

        return closed;
    }

    /// <summary>
    /// Открывает системную цель оболочки (например, <c>shell:Downloads</c>) через ShellExecute.
    /// </summary>
    private static void OpenShellTarget(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: opening '{target}' failed. {exception}");
        }
    }

    /// <summary>
    /// Проверяет, что окно приложения активно. Сравнивается идентификатор окна, а не
    /// состояние снимка: активное окно могло смениться после последней пересборки.
    /// </summary>
    private (string? Window, uint? Input) ReadActivationOrigin() =>
        (ReadForegroundId(), NativeWindowMotion.ReadInputTime());

    private string? ReadForegroundId()
    {
        try { return _windows.GetForegroundWindow()?.Id; }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: foreground lookup failed. {exception.GetType().Name}");
            return null;
        }
    }

    private async Task FocusDockWindowAsync(WindowInfo target, (string? Window, uint? Input) origin,
        Action? prepareFocusRetry = null, Func<bool>? isCurrent = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!_initialized || isCurrent?.Invoke() == false ||
                _windows.GetWindow(target.Id) is not { } current || current.ProcessId != target.ProcessId)
                return;

            var foreground = ReadForegroundId();
            if (foreground == target.Id && current.State != WindowState.Minimized) return;
            if (!DockActivationTarget.MayContinue(origin.Window, foreground, target.Id,
                    origin.Input == NativeWindowMotion.ReadInputTime())) return;

            // FocusWindow can initially return false while Windows is processing
            // a restore. Retry this click, not the next click by the user.
            if (_windows.FocusWindow(target.Id)) return;
            if (attempt == 0) prepareFocusRetry?.Invoke();
            if (attempt < 2) await Task.Delay(45);
        }
    }

    private bool IsForegroundWindow(string windowId)
    {
        try
        {
            var foreground = _windows.GetForegroundWindow();

            return foreground is not null &&
                string.Equals(foreground.Id, windowId, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: reading the foreground window failed. {exception}");
            return false;
        }
    }

    public void Dispose()
    {
        _initialized = false;
        _iconLoads.Clear();
        _settingsChanged.Dispose();
        _runningRefresh.Dispose();
        _windowOpened.Dispose();
        _windowClosed.Dispose();
        _windowStateChanged.Dispose();
        _explorerFolderChanged.Dispose();
    }

    /// <summary>
    /// Ждёт готовый снимок обнаружения. Главное окно запускает сканирование первым, и если
    /// dock запустил бы своё, источники обошлись бы дважды; поэтому здесь сначала читается
    /// готовый снимок, а пустой — перечитывается с коротким ожиданием.
    /// </summary>
    private async Task<IReadOnlyList<CoreApplication>> DiscoverQuietlyAsync()
    {
        const int maxAttempts = 15;
        var delay = TimeSpan.FromMilliseconds(300);

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var snapshot = await _applications.DiscoverAsync();

            if (snapshot.Count > 0 || attempt == maxAttempts)
            {
                return snapshot;
            }

            await Task.Delay(delay);
        }

        return [];
    }

    private void ApplyPins(IReadOnlyList<string> pinned)
    {
        _pinnedIds.Clear();
        _pinnedSet.Clear();

        foreach (var id in pinned)
        {
            if (_pinnedIds.Count >= UserSettings.MaxDockPinnedApps)
            {
                break;
            }

            if (_pinnedSet.Add(id))
            {
                _pinnedIds.Add(id);
            }
        }
    }

    private void PersistPins()
    {
        var settings = _settings.GetSettings();
        _settings.SetSettings(UserSettingsEditor.With(settings, dockPinnedApps: _pinnedIds));
    }

    private void QueueRebuild() => _ = _dispatcher.TryEnqueue(() => Rebuild());

    private void Rebuild(bool refreshDownloads = true)
    {
        if (!_initialized)
        {
            return;
        }

        ApplyPins(_settings.GetSettings().DockPinnedApps);
        var running = ComputeRunning();
        var desired = BuildDesiredItems(running);

        var desiredKeys = desired.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        for (var index = Items.Count - 1; index >= 0; index--)
        {
            if (!desiredKeys.Contains(Items[index].Key))
            {
                Items.RemoveAt(index);
            }
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var item = desired[index];
            if (index < Items.Count && Items[index] == item)
            {
                continue;
            }

            var existing = Items.IndexOf(item);
            if (existing >= 0)
            {
                Items.Move(existing, index);
            }
            else
            {
                Items.Insert(index, item);
            }
        }

        foreach (var key in _iconLoads.Keys.Where(key => !desiredKeys.Contains(key)).ToArray())
        {
            _iconLoads.Remove(key);
        }
        LoadIcons(desired, running);
        if (refreshDownloads) _ = RefreshDownloadsAsync();
    }

    /// <summary>
    /// Определяет запущенные приложения по окнам: собственный процесс, системные окна и
    /// окна без заголовка не учитываются. Приложение приводится к закреплённому или
    /// отдельному элементу по сопоставлению процесса и пути (см. <see cref="ApplicationProcessMatcher"/>).
    /// </summary>
    private List<CoreApplication> ComputeRunning()
    {
        _runningIds.Clear();
        _primaryWindowByAppId.Clear();
        _windowCountByAppId.Clear();

        IReadOnlyList<WindowInfo> all;

        try
        {
            all = _windows.GetWindows();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: window enumeration failed. {exception}");
            return [];
        }

        var candidates = new List<WindowInfo>(all.Count);

        foreach (var window in all)
        {
            if (window.ProcessId == _ownProcessId)
            {
                continue;
            }

            if (window.Type is WindowType.None or WindowType.System)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(window.Title))
            {
                continue;
            }

            if (FileExplorer.HostsWindow(window) && (IsDownloadsWindow(window) || !FileExplorer.IsFolderWindow(window)))
            {
                continue;
            }

            candidates.Add(window);
        }

        var running = new List<CoreApplication>();
        var matchedWindowIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var application in _apps)
        {
            WindowInfo? primary = null;
            var count = 0;

            foreach (var window in candidates)
            {
                if (FileExplorer.HostsWindow(window) ||
                    FileExplorer.IsApplication(application.ExecutablePath, application.ApplicationUserModelId) ||
                    !ApplicationProcessMatcher.Matches(application, window.ExecutablePath, window.ProcessName))
                {
                    continue;
                }

                count++;
                if (primary is null || WindowPriority(window, application.Name) > WindowPriority(primary, application.Name))
                {
                    primary = window;
                }
                matchedWindowIds.Add(window.Id);
            }

            if (count == 0)
            {
                continue;
            }

            // У приложения из меню «Пуск» путь к исполняемому файлу иногда не резолвится
            // (ярлык без цели или сломанный IShellItem). Окно уже запущенной программы
            // знает этот путь, поэтому значок берётся оттуда, а не остаётся буквой.
            var primaryWindow = primary!;

            running.Add(WithExecutablePath(application, primaryWindow.ExecutablePath));
            _runningIds.Add(application.Id);
            _primaryWindowByAppId[application.Id] = primaryWindow.Id;
            _windowCountByAppId[application.Id] = count;
        }

        AddUnknownRunningApplications(candidates, matchedWindowIds, running);

        return running;
    }

    /// <summary>
    /// Добавляет запущенные приложения, которых нет в результате обнаружения (портативные
    /// программы, распакованные архивы, приложения без ярлыка). Без этого dock заменял бы
    /// панель задач только для программ из меню «Пуск», а остальные окна не показывал бы.
    /// Группировка идёт по пути исполняемого файла, поэтому несколько окон одной программы
    /// получают одну плитку.
    /// </summary>
    private void AddUnknownRunningApplications(
        List<WindowInfo> candidates,
        HashSet<string> matchedWindowIds,
        List<CoreApplication> running)
    {
        var unknown = new Dictionary<string, UnknownApplication>(StringComparer.OrdinalIgnoreCase);

        foreach (var window in candidates)
        {
            var path = FileExplorer.HostsWindow(window) ? FileExplorer.ExecutablePath : window.ExecutablePath;
            if (matchedWindowIds.Contains(window.Id) || string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (unknown.TryGetValue(path, out var existing))
            {
                var primary = window.IsForeground && FileExplorer.IsApplication(path) ? window : existing.Primary;
                unknown[path] = new UnknownApplication(primary, existing.Count + 1);
                continue;
            }

            unknown[path] = new UnknownApplication(window, 1);
        }

        foreach (var (executablePath, entry) in unknown)
        {
            var isExplorer = FileExplorer.IsApplication(executablePath);
            var id = isExplorer
                ? _pinnedIds.FirstOrDefault(pin => TryResolvePinned(pin, out var app) &&
                    FileExplorer.IsApplication(app.ExecutablePath, app.ApplicationUserModelId)) ?? $"running:{executablePath}"
                : $"running:{executablePath}";
            var name = isExplorer ? "Проводник" : Path.GetFileNameWithoutExtension(executablePath);

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var application = new CoreApplication(id, name, executablePath: executablePath);

            running.Add(application);
            _runningIds.Add(application.Id);
            _primaryWindowByAppId[application.Id] = entry.Primary.Id;
            _windowCountByAppId[application.Id] = entry.Count;
        }
    }

    private static int WindowPriority(WindowInfo window, string applicationName)
    {
        if (window.IsForeground) return 3;
        if (window.Title.Equals(applicationName, StringComparison.OrdinalIgnoreCase)) return 2;
        return window.OwnerId is null ? 1 : 0;
    }

    private sealed record UnknownApplication(WindowInfo Primary, int Count);

    /// <summary>
    /// Дополняет найденное приложение путём к исполняемому файлу окна, если у ярлыка цели
    /// нет. Идентичность и остальные поля сохраняются: копия нужна только для значка и
    /// запуска, а ключом плитки остаётся прежний <see cref="CoreApplication.Id"/>.
    /// </summary>
    private static CoreApplication WithExecutablePath(CoreApplication application, string? executablePath)
    {
        if (!string.IsNullOrEmpty(application.ExecutablePath) || string.IsNullOrWhiteSpace(executablePath))
        {
            return application;
        }

        return new CoreApplication(
            application.Id,
            application.Name,
            application.Type,
            executablePath,
            application.PackageFamilyName,
            application.ApplicationUserModelId,
            application.IconPath,
            application.Description,
            application.Publisher,
            application.Version,
            application.IsSystemApplication,
            application.Arguments,
            application.WorkingDirectory,
            application.IconIndex,
            application.Source);
    }

    private async Task RefreshCatalogAsync()
    {
        try
        {
            var applications = await _applications.DiscoverAsync();
            if (!_initialized) return;
            foreach (var application in applications)
            {
                if (_appById.TryAdd(application.Id, application)) _apps.Add(application);
            }
            Rebuild();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: refreshing the application catalog failed. {exception}");
        }
    }

    private static string? GetPinnedFile(string id)
    {
        const string runningPrefix = "running:";
        var prefixLength = id.StartsWith(DesktopFilePrefix, StringComparison.OrdinalIgnoreCase)
            ? DesktopFilePrefix.Length
            : id.StartsWith(runningPrefix, StringComparison.OrdinalIgnoreCase) ? runningPrefix.Length : 0;
        return prefixLength > 0 && Path.IsPathFullyQualified(id[prefixLength..]) ? id[prefixLength..] : null;
    }

    private bool TryResolvePinned(string id, out CoreApplication application)
    {
        if (_appById.TryGetValue(id, out application!)) return true;
        if (GetPinnedFile(id) is not { } path) return false;
        application = new CoreApplication(id, Path.GetFileNameWithoutExtension(path), ApplicationType.Win32, path);
        return true;
    }

    private List<DockItemViewModel> BuildDesiredItems(List<CoreApplication> running)
    {
        var desired = new List<DockItemViewModel> { GetOrCreateStart() };

        foreach (var id in _pinnedIds)
        {
            if (!TryResolvePinned(id, out var application)) continue;
            if (desired.Count == 1) desired.Add(GetOrCreateSeparator("sep-pinned"));
            desired.Add(GetOrCreatePinned(application));
        }

        var runningOrder = Items.Where(item => item is { IsPinned: false, ApplicationId: not null })
            .Select((item, index) => (item.ApplicationId, index))
            .ToDictionary(entry => entry.ApplicationId!, entry => entry.index, StringComparer.OrdinalIgnoreCase);
        var runningOnly = running.Where(application => !_pinnedSet.Contains(application.Id) &&
            !FileExplorer.IsApplication(application.ExecutablePath))
            .OrderBy(application => runningOrder.GetValueOrDefault(application.Id, int.MaxValue))
            .ToList();

        if (runningOnly.Count > 0)
        {
            desired.Add(GetOrCreateSeparator("sep-running"));

            foreach (var application in runningOnly)
            {
                desired.Add(GetOrCreateRunning(application));
            }
        }

        // Секция системных папок по DESIGN §7.5: папка «Загрузки» и корзина в конце dock.
        desired.Add(GetOrCreateSeparator("sep-folders"));
        if (!desired.Any(IsExplorerItem))
        {
            desired.Add(GetOrCreateRunning(new CoreApplication(
                $"running:{FileExplorer.ExecutablePath}", "Проводник", executablePath: FileExplorer.ExecutablePath)));
        }
        var downloads = GetOrCreateDownloads();
        downloads.IsRunning = _downloadsWindows.Count > 0;
        downloads.WindowCount = _downloadsWindows.Count;
        desired.Add(downloads);
        desired.Add(GetOrCreateTrash());

        foreach (var item in desired)
        {
            if (item.ApplicationId is not { } applicationId)
            {
                continue;
            }

            item.IsRunning = _runningIds.Contains(applicationId);
            item.WindowCount = _windowCountByAppId.TryGetValue(applicationId, out var count) ? count : 0;
        }

        return desired;
    }

    private DockItemViewModel GetOrCreateStart()
    {
        const string key = "start";

        return _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(
                DockItemKind.Start,
                key,
                "Glaze Shell",
                executablePath: Environment.ProcessPath));
    }

    private DockItemViewModel GetOrCreateSeparator(string key) =>
        _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(DockItemKind.Separator, key, string.Empty));

    /// <summary>Папка «Загрузки» — открывается в проводнике (DESIGN §7.5).</summary>
    private DockItemViewModel GetOrCreateDownloads()
    {
        const string key = "folder:downloads";

        return _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(
                DockItemKind.Folder,
                key,
                "Загрузки",
                glyph: "\uE8B7"));
    }

    /// <summary>Корзина — открывает системную папку «Корзина» (DESIGN §7.5).</summary>
    private DockItemViewModel GetOrCreateTrash()
    {
        const string key = "trash";

        return _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(
                DockItemKind.Trash,
                key,
                "Корзина",
                glyph: "\uE74D"));
    }

    private DockItemViewModel GetOrCreatePinned(CoreApplication application)
    {
        var key = $"pinned:{application.Id}";

        return _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(
                DockItemKind.Application,
                key,
                application.Name,
                application.Id,
                ResolveIconPath(application),
                isPinned: true));
    }

    private DockItemViewModel GetOrCreateRunning(CoreApplication application)
    {
        var key = $"running:{application.Id}";

        return _itemsByKey.TryGetValue(key, out var existing)
            ? existing
            : Register(new DockItemViewModel(
                DockItemKind.Application,
                key,
                application.Name,
                application.Id,
                ResolveIconPath(application)));
    }

    private DockItemViewModel Register(DockItemViewModel item)
    {
        item.SetLayoutScale(_layoutScale);
        _itemsByKey[item.Key] = item;


        return item;
    }

    private static string? ResolveIconPath(CoreApplication application)
    {
        if (!string.IsNullOrEmpty(application.ExecutablePath))
        {
            return application.ExecutablePath;
        }

        return string.IsNullOrEmpty(application.IconPath) ? null : application.IconPath;
    }

    private readonly record struct IconRequest(Uri? SystemIcon, DockIconIdentity Identity, int Size);

    private sealed class IconLoad(IconRequest request, string? windowId, int attempt)
    {
        internal readonly IconRequest Request = request;
        internal readonly string? WindowId = windowId;
        internal readonly int Attempt = attempt;
        internal bool Finished;
        internal bool HasIcon;
        internal long RetryAt;
    }

    private void LoadIcons(List<DockItemViewModel> desired, List<CoreApplication> running)
    {
        var runningById = running.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var item in desired)
        {
            if (item.IsSeparator) continue;
            CoreApplication? app = null;
            CoreApplication? liveApp = null;
            string? windowId = null;
            if (item.ApplicationId is { } id)
            {
                if (TryResolvePinned(id, out var known)) app = known;
                runningById.TryGetValue(id, out liveApp);
                _primaryWindowByAppId.TryGetValue(id, out windowId);
            }

            var systemIcon = item.Kind switch
            {
                DockItemKind.Start => null,
                DockItemKind.Folder => SystemIcons.TryGetUri("downloads"),
                DockItemKind.Trash => SystemIcons.TryGetUri("recycle-bin"),
                _ => SystemIcons.TryGetUri(app?.ApplicationUserModelId ?? liveApp?.ApplicationUserModelId)
                    ?? SystemIcons.TryGetUri(app?.ExecutablePath ?? liveApp?.ExecutablePath),
            };
            // An existing real icon is reusable across focus changes. A different
            // source/size, or a newly available HWND after failure, merits another read.
            var identity = new DockIconIdentity(app?.ApplicationUserModelId ?? liveApp?.ApplicationUserModelId,
                app?.PackageFamilyName ?? liveApp?.PackageFamilyName,
                item.Kind == DockItemKind.Start
                    ? Path.Combine(AppContext.BaseDirectory, "Assets", "glaze-logo.png")
                    : app?.IconPath ?? liveApp?.IconPath,
                app?.IconIndex ?? liveApp?.IconIndex ?? 0,
                app?.ExecutablePath ?? item.ExecutablePath, liveApp?.ExecutablePath);
            var request = new IconRequest(systemIcon, identity, IconSize);
            var attempt = 1;
            if (_iconLoads.TryGetValue(item.Key, out var existing) && existing.Request == request)
            {
                if (existing.HasIcon) continue;
                if (existing.WindowId == windowId)
                {
                    if (!existing.Finished || existing.Attempt >= 3 || Environment.TickCount64 < existing.RetryAt)
                        continue;
                    attempt = existing.Attempt + 1;
                }
            }

            var load = new IconLoad(request, windowId, attempt);
            _iconLoads[item.Key] = load;
            _ = LoadIconAsync(item, load);
        }
    }

    private async Task LoadIconAsync(DockItemViewModel item, IconLoad load)
    {
        if (load.Request.SystemIcon is { } location &&
            await TryLoadSystemIconAsync(location, load.Request.Size).ConfigureAwait(false) is { } branded)
        {
            _ = _dispatcher.TryEnqueue(() => ApplyIcon(item, load, branded));
            return;
        }

        IconPixels? pixels = null;
        try
        {
            pixels = await Task.Run(() =>
                DockIconResolver.TryResolveAsync(load.Request.Identity, load.WindowId, load.Request.Size)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: icon lookup failed. {exception}");
        }

        _ = _dispatcher.TryEnqueue(() =>
        {
            if (IsCurrent(item.Key, load))
                ApplyIcon(item, load, pixels is null ? null : IconBitmap.Create(pixels, load.Request.Size));
        });
    }

    private static async Task<SvgImageSource?> TryLoadSystemIconAsync(Uri uri, int physicalSize)
    {
        try
        {
            // Validate the vector before replacing the monogram with a source that
            // might fail to decode. These are packaged assets, never external URLs.
            var asset = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            var path = Path.Combine(AppContext.BaseDirectory, asset.Replace('/', Path.DirectorySeparatorChar));
            var image = new SvgImageSource
            {
                RasterizePixelWidth = physicalSize,
                RasterizePixelHeight = physicalSize,
            };
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            return await image.SetSourceAsync(stream) == SvgImageSourceLoadStatus.Success ? image : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: branded icon could not be opened. {exception}");
            return null;
        }
    }

    private bool IsCurrent(string key, IconLoad load) =>
        _initialized && _iconLoads.TryGetValue(key, out var current) && ReferenceEquals(current, load);

    private void ApplyIcon(DockItemViewModel item, IconLoad load, ImageSource? source)
    {
        if (!IsCurrent(item.Key, load)) return;

        load.Finished = true;
        load.HasIcon = source is not null;
        if (source is not null)
        {
            item.Icon = source;
            return;
        }

        if (load.Attempt < 3)
        {
            var delay = TimeSpan.FromSeconds(2 * load.Attempt);
            load.RetryAt = Environment.TickCount64 + (long)delay.TotalMilliseconds;
            _ = RetryIconAsync(item.Key, load, delay);
        }
    }

    private async Task RetryIconAsync(string key, IconLoad load, TimeSpan delay)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        _ = _dispatcher.TryEnqueue(() =>
        {
            if (IsCurrent(key, load)) Rebuild();
        });
    }
}
