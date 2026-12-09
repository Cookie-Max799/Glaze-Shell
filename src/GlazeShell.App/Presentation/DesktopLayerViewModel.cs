using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace GlazeShell.App.Presentation;

/// <summary>
/// Состояние одного значка на безопасном слое рабочего стола Glaze: позиция, подпись,
/// иконка и путь, который открывается по щелчку. Значок грузится асинхронно через
/// <see cref="ShellIconProvider"/>, как в dock (A1): пока иконки нет, видна буква на
/// пастельном градиенте, поэтому слой не «мигает» пустотой.
/// </summary>
public sealed class DesktopIconViewModel : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private readonly SolidColorBrush _labelForeground = new(Microsoft.UI.Colors.White);

    public Brush LabelForeground => _labelForeground;

    internal void SetLabelForeground(GlazeColor color)
    {
        var next = Color.FromArgb(color.A, color.R, color.G, color.B);
        if (_labelForeground.Color != next) _labelForeground.Color = next;
    }

    private string _name;
    private string? _executablePath;

    public DesktopIconViewModel(
        string id,
        string tabId,
        string name,
        string? path,
        bool isDesktopFile = false)
    {
        Id = id;
        TabId = tabId;
        _name = name;
        Path = path;
        IsDesktopFile = isDesktopFile;
        FallbackBrush = CreateFallbackBrush(id);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; }

    /// <summary>Вкладка layout, которой принадлежит значок: нужна для удаления.</summary>
    public string TabId { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (string.Equals(_name, value, StringComparison.Ordinal))
            {
                return;
            }

            _name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Initial));
        }
    }

    /// <summary>Путь к файлу или идентификатор приложения Glaze.</summary>
    public string? Path { get; }

    /// <summary>
    /// Путь к исполняемому файлу приложения: нужен для «расположения файла», «свойств» и
    /// копирования пути. Заполняется асинхронно после поиска приложения.
    /// </summary>
    public string? ExecutablePath
    {
        get => _executablePath;
        set
        {
            if (string.Equals(_executablePath, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _executablePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasExecutablePath));
        }
    }

    public bool HasExecutablePath => _executablePath is { Length: > 0 };
    internal string? ApplicationUserModelId { get; set; }

    private double _iconSlotSize = 58;
    public double IconSlotSize
    {
        get => _iconSlotSize;
        set
        {
            if (_iconSlotSize != value)
            {
                _iconSlotSize = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsDesktopFile { get; }
    internal bool HasCustomLabel { get; init; }

    public string Initial =>
        string.IsNullOrEmpty(Name) ? "?" : char.ToUpperInvariant(Name[0]).ToString();

    /// <summary>Запасной фон плитки: устойчивый пастельный градиент по ключу элемента.</summary>
    public Brush FallbackBrush { get; }

    public bool HasIcon => Icon is not null;
    internal bool IconRequested { get; set; }
    internal int IconRevision { get; set; }

    /// <summary>Показывает букву-заполнителю, пока иконка не загружена.</summary>
    public bool ShowPlaceholder => !HasIcon;

    public Microsoft.UI.Xaml.Visibility PlaceholderVisibility =>
        HasIcon ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public Microsoft.UI.Xaml.Visibility IconVisibility =>
        HasIcon ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value))
            {
                return;
            }

            _icon = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasIcon));
            OnPropertyChanged(nameof(ShowPlaceholder));
            OnPropertyChanged(nameof(PlaceholderVisibility));
            OnPropertyChanged(nameof(IconVisibility));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Устойчивый пастельный градиент по ключу, как у плиток dock без иконки.</summary>
    private static LinearGradientBrush CreateFallbackBrush(string key)
    {
        var hash = 0;

        foreach (var character in key)
        {
            hash = (hash * 31) + character;
        }

        var hue = (hash % 360 + 360) % 360;
        var from = ColorFromHsv(hue, 0.45, 0.52);
        var to = ColorFromHsv(hue + 24, 0.55, 0.42);

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };

        brush.GradientStops.Add(new GradientStop { Color = from, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = to, Offset = 1 });
        return brush;
    }

    private static Color ColorFromHsv(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var sector = hue / 60;
        var x = chroma * (1 - Math.Abs(sector % 2 - 1));
        var (r, g, b) = ((int)sector % 6) switch
        {
            0 => (chroma, x, 0.0),
            1 => (x, chroma, 0.0),
            2 => (0.0, chroma, x),
            3 => (0.0, x, chroma),
            4 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };

        var offset = value - chroma;
        return Color.FromArgb(
            255,
            (byte)Math.Round((r + offset) * 255),
            (byte)Math.Round((g + offset) * 255),
            (byte)Math.Round((b + offset) * 255));
    }
}

/// <summary>
/// Представление безопасного слоя рабочего стола Glaze. Читает активную вкладку
/// <see cref="IDesktopManager"/> и показывает её приложения рядом с файлами рабочего
/// стола. Сетка размещает значки по доступной ширине, а образы загружаются по мере показа.
/// </summary>
public sealed class DesktopLayerViewModel
{
    private int _iconPixels = 96;

    private readonly IDesktopManager _desktopManager;
    private readonly IApplicationManager _applications;
    private readonly IApplicationLauncher _launcher;
    private readonly DispatcherQueue _dispatcher;
    private readonly IDisposable _layoutSubscription;
    private bool _initialized;
    private bool _disposed;
    private readonly string[] _desktopFolders =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
    ];
    private readonly List<FileSystemWatcher> _fileWatchers = [];
    private readonly DispatcherQueueTimer _fileRefresh;
    private IReadOnlyList<DesktopIconViewModel> _desktopFiles = [];
    private int _fileRefreshQueued;
    private int _fileScanGeneration;

    /// <summary>
    /// Поколение набора значков. Перестройка увеличивает его, а асинхронная загрузка иконки
    /// сверяет его перед применением: иначе результат для старого набора попадал бы в новый.
    /// </summary>
    private int _generation;

    public DesktopLayerViewModel(
        IDesktopManager desktopManager,
        IApplicationManager applications,
        IApplicationLauncher launcher,
        IEventManager events,
        DispatcherQueue dispatcher)
    {
        _desktopManager = desktopManager ?? throw new ArgumentNullException(nameof(desktopManager));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        ArgumentNullException.ThrowIfNull(events);

        _layoutSubscription = events.Subscribe<DesktopChanged>(OnDesktopChanged);
        _fileRefresh = dispatcher.CreateTimer();
        _fileRefresh.IsRepeating = false;
        _fileRefresh.Interval = TimeSpan.FromMilliseconds(180);
        _fileRefresh.Tick += (_, _) => _ = RefreshFilesAsync();
    }

    public ObservableCollection<DesktopIconViewModel> Icons { get; } = [];

    /// <summary>
    /// Загружает список приложений и строит значки. Ошибка обнаружения не прерывает
    /// работу: слой остаётся пустым и обновится по событию <see cref="DesktopChanged"/>.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        StartFileWatchers();
        var files = RefreshFilesAsync();

        try
        {
            await _applications.DiscoverAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.DesktopLayer: application discovery failed. {exception}");
        }

        await files;
        Rebuild();
    }

    /// <summary>
    /// Открывает приложение Glaze или объект рабочего стола через оболочку Windows.
    /// </summary>
    public async Task<int?> ActivateAsync(DesktopIconViewModel icon)
    {
        ArgumentNullException.ThrowIfNull(icon);

        if (icon.Path is not { Length: > 0 } target)
        {
            return null;
        }

        if (icon.IsDesktopFile)
        {
            return ShellTargets.OpenAndGetProcessId(target);
        }

        try
        {
            var result = await _launcher.LaunchAsync(target);
            return result.Started ? result.ProcessId : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.DesktopLayer: launching '{target}' failed. {exception}");
            return null;
        }
    }

    /// <summary>
    /// Убирает значок из слоя: элемент удаляется из layout активной вкладки. Файлы на диске
    /// не трогаются — безопасный слой показывает ярлыки Glaze, а не сами приложения.
    /// </summary>
    public bool Remove(DesktopIconViewModel icon)
    {
        ArgumentNullException.ThrowIfNull(icon);

        if (icon.IsDesktopFile) return false;

        if (_desktopManager.RemoveApplication(icon.TabId, icon.Id))
        {
            return true;
        }

        Trace.WriteLine($"GlazeShell.DesktopLayer: '{icon.Id}' was not removed from the layout.");
        return false;
    }

    internal void SetIconScale(double iconDips, double monitorScale)
    {
        var pixels = IconRasterScale.DesktopSourceEdge(iconDips, monitorScale);
        if (_disposed || _iconPixels == pixels) return;
        _iconPixels = pixels;
        foreach (var icon in Icons)
        {
            if (!icon.IconRequested) continue;
            icon.IconRequested = false;
            LoadIcon(icon);
        }
    }

    internal void LoadIcon(DesktopIconViewModel icon)
    {
        if (_disposed || icon.IconRequested)
        {
            return;
        }
        icon.IconRequested = true;
        var revision = ++icon.IconRevision;
        var size = _iconPixels;

        _ = Task.Run(async () =>
        {
            IconPixels? pixels = null;
            try
            {
                pixels = await ReadIconAsync(icon, size).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                Trace.WriteLine($"GlazeShell.DesktopLayer: icon for '{icon.Id}' failed. {exception}");
            }

            _ = _dispatcher.TryEnqueue(() =>
            {
                if (!_disposed && revision == icon.IconRevision && Icons.Contains(icon) &&
                    pixels is not null && IconBitmap.Create(pixels, size) is { } bitmap)
                {
                    icon.Icon = bitmap;
                }
            });
        });
    }

    internal bool Rename(DesktopIconViewModel icon, string label) =>
        !icon.IsDesktopFile && _desktopManager.RenameApplication(icon.TabId, icon.Id, label);

    internal async Task<string?> FindApplicationIdAsync(DesktopIconViewModel icon)
    {
        if (!icon.IsDesktopFile || icon.Path is not { } path) return icon.Path;
        var link = Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            ? await Task.Run(() => ShellLinkResolver.TryResolve(path, out var target, out _) ? target : null)
            : null;
        var targetPath = link?.Path ?? path;
        var applications = await _applications.DiscoverAsync();
        var comparer = StringComparer.OrdinalIgnoreCase;
        return applications.FirstOrDefault(app => comparer.Equals(app.ExecutablePath, targetPath) &&
            comparer.Equals(app.Arguments ?? "", link?.Arguments ?? ""))?.Id ?? DockViewModel.DesktopFilePrefix + path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _fileRefresh.Stop();
        foreach (var watcher in _fileWatchers)
        {
            watcher.Dispose();
        }
        _layoutSubscription.Dispose();
    }

    private void StartFileWatchers()
    {
        foreach (var folder in _desktopFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes };
                watcher.Created += (_, _) => QueueFileRefresh();
                watcher.Deleted += (_, _) => QueueFileRefresh();
                watcher.Renamed += (_, _) => QueueFileRefresh();
                watcher.Changed += (_, _) => QueueFileRefresh();
                watcher.Error += (_, _) => QueueFileRefresh();
                watcher.EnableRaisingEvents = true;
                _fileWatchers.Add(watcher);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                watcher?.Dispose();
                Trace.WriteLine($"GlazeShell.DesktopLayer: desktop changes cannot be watched. {exception}");
            }
        }
    }

    private void QueueFileRefresh()
    {
        if (Interlocked.Exchange(ref _fileRefreshQueued, 1) == 0 && !_dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _fileRefreshQueued, 0);
            if (!_disposed)
            {
                _fileRefresh.Stop();
                _fileRefresh.Start();
            }
        }))
        {
            Interlocked.Exchange(ref _fileRefreshQueued, 0);
        }
    }

    public async Task RefreshFilesAsync()
    {
        if (_disposed)
        {
            return;
        }

        var generation = ++_fileScanGeneration;
        var paths = await Task.Run(ReadDesktopFiles);
        if (_disposed || generation != _fileScanGeneration ||
            _desktopFiles.Select(icon => icon.Path).SequenceEqual(paths, StringComparer.Ordinal))
        {
            return;
        }

        var previous = _desktopFiles.ToDictionary(icon => icon.Id, StringComparer.Ordinal);
        var current = paths.ToHashSet(StringComparer.Ordinal);
        foreach (var file in _desktopFiles.Where(file => !current.Contains(file.Id)))
        {
            Icons.Remove(file);
        }

        _desktopFiles = paths.Select(path => previous.TryGetValue(path, out var existing)
            ? existing : new DesktopIconViewModel(path, string.Empty,
                Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path), path, isDesktopFile: true)).ToArray();
        foreach (var file in _desktopFiles.Where(file => !previous.ContainsKey(file.Id)))
        {
            Icons.Add(file);
        }
    }

    private string[] ReadDesktopFiles()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var folder in _desktopFolders)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }

            try
            {
                files.UnionWith(Directory.EnumerateFileSystemEntries(folder, "*", options));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"GlazeShell.DesktopLayer: desktop folder could not be read. {exception}");
            }
        }

        return files.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void OnDesktopChanged(DesktopChanged message)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.HasThreadAccess)
        {
            _ = _dispatcher.TryEnqueue(Rebuild);
            return;
        }

        Rebuild();
    }

    private void Rebuild()
    {
        if (_disposed)
        {
            return;
        }

        var generation = ++_generation;
        Icons.Clear();

        var layout = _desktopManager.GetLayout();
        var tab = layout.Tabs.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, layout.ActiveTabId, StringComparison.Ordinal))
            ?? (layout.Tabs.Count > 0 ? layout.Tabs[0] : null);

        if (tab is not null)
        {
            foreach (var category in tab.Categories)
            {
                foreach (var item in category.Items)
                {
                    Icons.Add(new DesktopIconViewModel(item.Id, tab.Id,
                        item.Label ?? item.ApplicationId, item.ApplicationId) { HasCustomLabel = item.Label is not null });
                }
            }
        }

        foreach (var file in _desktopFiles)
        {
            Icons.Add(file);
        }

        _ = EnrichAsync(generation);
    }

    /// <summary>
    /// Подставляет настоящие имена приложений и загружает иконки. Поиск по одному запросу
    /// на элемент: <c>IApplicationManager</c> не отдаёт снимок синхронно. Перебор идёт по
    /// снимку набора и прерывается, если за время поиска набор перестроили.
    /// </summary>
    private async Task EnrichAsync(int generation)
    {
        foreach (var icon in Icons.ToList())
        {
            if (_disposed || generation != _generation)
            {
                return;
            }

            if (icon.IsDesktopFile || icon.Path is not { Length: > 0 } applicationId)
            {
                continue;
            }

            try
            {
                var application = await _applications.GetAsync(applicationId);

                if (_disposed || generation != _generation)
                {
                    return;
                }

                if (application is null)
                {
                    continue;
                }

                if (!icon.HasCustomLabel) icon.Name = application.Name;
                icon.ExecutablePath = application.ExecutablePath;
                icon.ApplicationUserModelId = application.ApplicationUserModelId;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                Trace.WriteLine($"GlazeShell.DesktopLayer: resolving '{applicationId}' failed. {exception}");
            }
        }

    }

    private async Task<IconPixels?> ReadIconAsync(DesktopIconViewModel icon, int size)
    {
        if (icon.Path is not { Length: > 0 } applicationId)
        {
            return null;
        }

        if (icon.IsDesktopFile)
        {
            var extension = Path.GetExtension(applicationId);
            if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase) &&
                ShellIconProvider.TryReadInternetShortcutIcon(applicationId, size) is { } internetIcon)
                return internetIcon;
            if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                ShellLinkResolver.TryResolve(applicationId, out var link, out _) && link is not null)
            {
                return ShellIconProvider.TryReadResourceIcon(link.IconPath, link.IconIndex, size)
                    ?? ShellIconProvider.TryReadExecutableIcon(ShellLinkResolver.FindDesktopIconTarget(link), size)
                    ?? ShellIconProvider.TryGetIcon(applicationId, size)
                    ?? ShellIconProvider.TryGetIcon(link.Path, size)
                    ?? ShellIconProvider.TryReadResourceIcon(link.Path, 0, size);
            }
            return ShellIconProvider.TryReadExecutableIcon(applicationId, size)
                ?? ShellIconProvider.TryGetIcon(applicationId, size)
                ?? ShellIconProvider.TryReadResourceIcon(applicationId, 0, size);
        }

        var application = await _applications.GetAsync(applicationId).ConfigureAwait(false);
        return ShellIconProvider.TryGetApplicationIcon(application?.ApplicationUserModelId, size)
            ?? ShellIconProvider.TryReadResourceIcon(application?.IconPath, application?.IconIndex ?? 0, size)
            ?? ShellIconProvider.TryGetIcon(application?.IconPath, size)
            ?? ShellIconProvider.TryReadExecutableIcon(application?.ExecutablePath, size)
            ?? ShellIconProvider.TryGetIcon(application?.ExecutablePath, size)
            ?? ShellIconProvider.TryReadResourceIcon(application?.ExecutablePath, 0, size);
    }
}
