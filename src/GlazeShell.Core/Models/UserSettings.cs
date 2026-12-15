using GlazeShell.Core.Recovery;
using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Models;

public sealed record UserSettings
{
    private static readonly IReadOnlyDictionary<string, string> EmptyMonitorNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Максимальное число закреплённых в dock приложений (функция A1).</summary>
    public const int MaxDockPinnedApps = 32;

    /// <summary>Максимальное число избранных папок Explorer (функция E2).</summary>
    public const int MaxExplorerFavorites = 32;

    /// <summary>
    /// Прозрачность верхней панели по умолчанию: 35 %. При 0 % панель непрозрачная,
    /// при 90 % почти растворяется в рабочем столе.
    /// </summary>
    public const int DefaultTopBarTransparency = 35;

    /// <summary>
    /// Прозрачность dock по умолчанию: 45 % — чуть заметнее, чем у верхней панели,
    /// потому что dock стоит у нижней кромки экрана.
    /// </summary>
    public const int DefaultDockTransparency = 45;
    public const int DefaultDockSizePercent = 120;
    public const int MinDockSizePercent = 80;
    public const int MaxDockSizePercent = 160;
    public const int DefaultDockMaxWidthPercent = 80;
    public const int MinDockMaxWidthPercent = 35;
    public const int MaxDockMaxWidthPercent = 100;

    /// <summary>
    /// Прозрачность меню «Пуск» по умолчанию: 35 % — как у верхней панели, рядом с которой
    /// меню открывается.
    /// </summary>
    public const int DefaultStartMenuTransparency = 35;

    /// <summary>
    /// Сколько значков подключённых устройств помещается в строке верхней панели.
    /// </summary>
    public const int DefaultTopBarDeviceRowLimit = 3;

    /// <summary>
    /// Минимум устройств в строке верхней панели: хотя бы один значок должен помещаться.
    /// </summary>
    public const int MinTopBarDeviceRowLimit = 1;

    /// <summary>
    /// Максимум устройств в строке верхней панели. Дальше строка становится слишком
    /// широкой и вытесняет остальные индикаторы, поэтому лишние устройства сворачиваются
    /// в один значок со списком.
    /// </summary>
    public const int MaxTopBarDeviceRowLimit = 6;

    /// <summary>
    /// Предел прозрачности, который пользователь может выставить ползунком. Дальше панель
    /// почти сливается с фоном, и подписи теряют читаемость.
    /// </summary>
    public const int MaxTransparency = 90;

    /// <summary>
    /// Задержка показа панели переключателя Alt+Tab по умолчанию: 130 мс. Быстрое нажатие
    /// и отпускание Alt+Tab успевает переключить приложение, не показывая панель.
    /// </summary>
    public const int DefaultAltTabPanelDelayMs = 130;

    /// <summary>Минимальная задержка панели: она появляется сразу.</summary>
    public const int MinAltTabPanelDelayMs = 0;

    /// <summary>
    /// Максимальная задержка панели. Дольше 300 мс панель воспринимается как зависание,
    /// а не как защита от мигания при быстром переключении.
    /// </summary>
    public const int MaxAltTabPanelDelayMs = 300;

    private static readonly IReadOnlyList<string> EmptyDockPinnedApps = Array.Empty<string>();

    private static readonly IReadOnlyList<string> EmptyExplorerFavorites = Array.Empty<string>();

    public UserSettings(
        bool startWithWindows = false,
        bool minimizeToTray = false,
        bool showDesktopOnStartup = true,
        bool restoreLastLayout = true,
        string language = "system",
        string? activeThemeId = null,
        IReadOnlyDictionary<string, string>? monitorNames = null,
        ThemeMode themeMode = ThemeMode.System,
        string? accentId = null,
        string? baseColorId = null,
        bool topBarEnabled = true,
        bool dockEnabled = true,
        IReadOnlyList<string>? dockPinnedApps = null,
        bool dockReplacesTaskbar = true,
        IReadOnlyList<string>? explorerFavorites = null,
        ExplorerViewMode explorerViewMode = ExplorerViewMode.Icons,
        bool reduceMotion = false,
        bool highContrast = false,
        bool recoveryHotkeyEnabled = true,
        string? recoveryHotkeyId = null,
        bool safeModeEnabled = false,
        bool transparencyEnabled = true,
        int topBarTransparency = DefaultTopBarTransparency,
        int dockTransparency = DefaultDockTransparency,
        bool hidePanelsInGlazeShell = true,
        int startMenuTransparency = DefaultStartMenuTransparency,
        bool topBarHidesWithQuickSettings = false,
        bool topBarVolumePercent = false,
        int topBarDeviceRowLimit = DefaultTopBarDeviceRowLimit,
        bool glanceAppIcons = true,
        bool systemAppearanceEnabled = true,
        bool glazeWallpaperEnabled = false,
        bool glazeDesktopLayerEnabled = false,
        bool altTabSwitcherEnabled = true,
        int altTabPanelDelayMs = DefaultAltTabPanelDelayMs,
        bool altTabRestoreMinimized = false,
        int dockSizePercent = DefaultDockSizePercent,
        int dockMaxWidthPercent = DefaultDockMaxWidthPercent,
        StartMenuPosition? startMenuPosition = null, bool overviewDesktopDrag = true, bool edgeDesktopDrag = true,
        bool overviewHints = false, StartMenuEdge startMenuEdge = StartMenuEdge.Right,
        bool topBarMatte = true, bool dockMatte = true, bool startMenuMatte = true, bool dockMonochromeIcons = false,
        bool dockGroupsEnabled = false, bool hideGroupedDesktopIcons = false, IReadOnlyList<DockAppGroup>? dockAppGroups = null,
        bool dockGroupsEdgeOverWindows = false)
    {
        Language = ModelValidation.Required(language, nameof(language));
        ActiveThemeId = ModelValidation.Optional(activeThemeId, nameof(activeThemeId));
        MonitorNames = NormalizeMonitorNames(monitorNames);
        ThemeMode = ValidateThemeMode(themeMode, nameof(themeMode));
        AccentId = NormalizeAccent(accentId);
        BaseColorId = NormalizeAccent(baseColorId);
        TopBarEnabled = topBarEnabled;
        DockEnabled = dockEnabled;
        DockMonochromeIcons = dockMonochromeIcons;
        DockGroupsEnabled = dockGroupsEnabled;
        DockGroupsEdgeOverWindows = dockGroupsEdgeOverWindows;
        HideGroupedDesktopIcons = hideGroupedDesktopIcons;
        DockAppGroups = Array.AsReadOnly((dockAppGroups ?? []).DistinctBy(group => group.Id).ToArray());
        DockSizePercent = Math.Clamp(dockSizePercent, MinDockSizePercent, MaxDockSizePercent);
        DockMaxWidthPercent = Math.Clamp(dockMaxWidthPercent, MinDockMaxWidthPercent, MaxDockMaxWidthPercent);
        DockPinnedApps = NormalizeDockPinnedApps(dockPinnedApps);
        DockReplacesTaskbar = dockReplacesTaskbar;
        ExplorerFavorites = NormalizeExplorerFavorites(explorerFavorites);
        ExplorerViewMode = ValidateExplorerViewMode(explorerViewMode, nameof(explorerViewMode));
        ReduceMotion = reduceMotion;
        HighContrast = highContrast;
        RecoveryHotkeyEnabled = recoveryHotkeyEnabled;
        RecoveryHotkeyId = RecoveryHotkey.ParseOrDefault(recoveryHotkeyId).Id;
        SafeModeEnabled = safeModeEnabled;
        TransparencyEnabled = transparencyEnabled;
        TopBarTransparency = NormalizeTransparency(topBarTransparency);
        DockTransparency = NormalizeTransparency(dockTransparency);
        StartMenuTransparency = NormalizeTransparency(startMenuTransparency);
        TopBarMatte = topBarMatte;
        DockMatte = dockMatte;
        StartMenuMatte = startMenuMatte;
        StartMenuPosition = startMenuPosition;
        StartMenuEdge = Enum.IsDefined(startMenuEdge) ? startMenuEdge : StartMenuEdge.Right;
        OverviewDesktopDrag = overviewDesktopDrag;
        EdgeDesktopDrag = edgeDesktopDrag;
        OverviewHints = overviewHints;
        HidePanelsInGlazeShell = hidePanelsInGlazeShell;
        TopBarHidesWithQuickSettings = topBarHidesWithQuickSettings;
        TopBarVolumePercent = topBarVolumePercent;
        TopBarDeviceRowLimit = NormalizeDeviceRowLimit(topBarDeviceRowLimit);
        GlanceAppIcons = glanceAppIcons;
        SystemAppearanceEnabled = systemAppearanceEnabled;
        GlazeWallpaperEnabled = glazeWallpaperEnabled;
        GlazeDesktopLayerEnabled = glazeDesktopLayerEnabled;
        AltTabSwitcherEnabled = altTabSwitcherEnabled;
        AltTabPanelDelayMs = NormalizeAltTabPanelDelay(altTabPanelDelayMs);
        AltTabRestoreMinimized = altTabRestoreMinimized;
        StartWithWindows = startWithWindows;
        MinimizeToTray = minimizeToTray;
        ShowDesktopOnStartup = showDesktopOnStartup;
        RestoreLastLayout = restoreLastLayout;
    }

    public bool StartWithWindows { get; }

    public bool MinimizeToTray { get; }

    public bool ShowDesktopOnStartup { get; }

    public bool RestoreLastLayout { get; }

    public string Language { get; }

    public string? ActiveThemeId { get; }

    /// <summary>
    /// Пользовательские имена дисплеев: идентификатор монитора (HEX HMONITOR) → имя.
    /// Пустая карта означает, что используются имена по умолчанию.
    /// </summary>
    public IReadOnlyDictionary<string, string> MonitorNames { get; }

    /// <summary>
    /// Режим оформления: следовать системе либо явно светлая/тёмная тема.
    /// </summary>
    public ThemeMode ThemeMode { get; }

    /// <summary>
    /// Идентификатор выбранного акцентного цвета (<see cref="AccentPalette"/>) или
    /// <c>null</c>, если используется акцент темы по умолчанию.
    /// </summary>
    public string? AccentId { get; }

    /// <summary>
    /// Идентификатор основного цвета оформления.
    /// </summary>
    public string? BaseColorId { get; }

    /// <summary>
    /// Показывать ли плавающую верхнюю панель (Top bar, функция A6).
    /// </summary>
    public bool TopBarEnabled { get; }

    /// <summary>
    /// Показывать ли плавающий dock (функция A1).
    /// </summary>
    public bool DockEnabled { get; }

    public int DockSizePercent { get; }

    public bool DockMonochromeIcons { get; }

    public bool DockGroupsEnabled { get; }

    public bool DockGroupsEdgeOverWindows { get; }

    public bool HideGroupedDesktopIcons { get; }

    public IReadOnlyList<DockAppGroup> DockAppGroups { get; }

    public int DockMaxWidthPercent { get; }

    /// <summary>
    /// Идентификаторы приложений, закреплённых в dock (функция A1), в порядке отображения.
    /// Закреплённые показываются отдельно от запущенных и переживают перезапуск.
    /// </summary>
    public IReadOnlyList<string> DockPinnedApps { get; }

    /// <summary>
    /// Заменяет ли dock системную панель задач: пока dock показан и настройка включена,
    /// панель задач сдвигается за край экрана и возвращается при выходе.
    /// </summary>
    public bool DockReplacesTaskbar { get; }

    /// <summary>
    /// Полные пути папок, добавленных пользователем в «Избранное» сайдбара Explorer (E2),
    /// в порядке отображения. Системные папки из этого списка не хранятся: они показываются
    /// всегда и приходят из <c>IFileSystemBrowser</c>.
    /// </summary>
    public IReadOnlyList<string> ExplorerFavorites { get; }

    /// <summary>
    /// Вид списка Explorer (E1): иконки или список. Значение общее для всех папок, а не
    /// отдельное на каждую: память вида по папке — следующий шаг.
    /// </summary>
    public ExplorerViewMode ExplorerViewMode { get; }

    /// <summary>
    /// Уменьшение движения (доступность, I5): анимации магнификации dock и переходов
    /// сокращаются или отключаются, если пользователь просит меньше движения.
    /// </summary>
    public bool ReduceMotion { get; }

    /// <summary>
    /// Высокая контрастность (доступность, I5): стекло отключается, приглушённые цвета
    /// заменяются контрастными. Системная высокая контрастность Windows действует всегда,
    /// независимо от этого переключателя — он лишь включает её принудительно.
    /// </summary>
    public bool HighContrast { get; }

    /// <summary>
    /// Включена ли горячая клавиша восстановления интерфейса Windows (функция I2).
    /// </summary>
    public bool RecoveryHotkeyEnabled { get; }

    /// <summary>
    /// Комбинация клавиш восстановления интерфейса Windows (I2), например
    /// <c>Ctrl+Alt+Shift+F12</c>. Значение приводится к поддерживаемому виду: неизвестная
    /// комбинация заменяется на <see cref="Recovery.RecoveryHotkey.Default"/>.
    /// </summary>
    public string RecoveryHotkeyId { get; }

    /// <summary>
    /// Безопасный режим (функция I2): оболочка запускается без хуков и оверлеев и ничего
    /// не меняет в системе.
    /// </summary>
    public bool SafeModeEnabled { get; }

    /// <summary>
    /// Включена ли настраиваемая прозрачность панелей. Когда выключена, верхняя панель и
    /// dock рисуются непрозрачными, а ползунки прозрачности на них не влияют.
    /// </summary>
    public bool TransparencyEnabled { get; }

    /// <summary>
    /// Прозрачность верхней панели в процентах (0–90): 0 % — плотная заливка,
    /// 90 % — панель почти полностью пропускает рабочий стол.
    /// </summary>
    public int TopBarTransparency { get; }

    /// <summary>
    /// Прозрачность dock в процентах (0–90): настраивается отдельно от верхней панели.
    /// </summary>
    public int DockTransparency { get; }

    /// <summary>
    /// Прозрачность меню «Пуск» в процентах (0–90): у меню собственный ползунок, потому
    /// что это большая панель посреди экрана, а не полоса у кромки.
    /// </summary>
    public int StartMenuTransparency { get; }

    public bool TopBarMatte { get; }

    public bool DockMatte { get; }

    public bool StartMenuMatte { get; }

    public StartMenuPosition? StartMenuPosition { get; }
    public StartMenuEdge StartMenuEdge { get; }
    public bool OverviewDesktopDrag { get; }
    public bool EdgeDesktopDrag { get; }
    public bool OverviewHints { get; }

    /// <summary>
    /// Скрывать верхнюю и нижнюю панели, пока активно окно Glaze Shell. Когда фокус уходит
    /// на рабочий стол, панели возвращаются. По умолчанию включено: внутри приложения
    /// панели отнимают полезную площадь, но остаются доступны касанием кромки экрана.
    /// </summary>
    public bool HidePanelsInGlazeShell { get; }

    /// <summary>
    /// Разрешать верхней панели закрываться, пока открыт «Центр управления». Сам popover
    /// следует за полосой всегда: он живёт в том же окне. Когда параметр выключен, открытый
    /// центр управления удерживает панель на экране. По умолчанию выключен.
    /// </summary>
    public bool TopBarHidesWithQuickSettings { get; }

    /// <summary>
    /// Показывать рядом со значком громкости верхней панели маленькие цифры текущего
    /// уровня (0–100). По умолчанию выключено: панель остаётся компактной.
    /// </summary>
    public bool TopBarVolumePercent { get; }

    /// <summary>
    /// Сколько значков подключённых устройств с зарядом помещается в строке верхней
    /// панели (1–6). Когда устройств больше, строка сворачивается в один значок, при
    /// наведении на который показывается список всех устройств.
    /// </summary>
    public int TopBarDeviceRowLimit { get; }

    /// <summary>
    /// Показывать в результатах глобального поиска настоящие значки приложений и открытых
    /// окон вместо единых значков категории. По умолчанию включено: поиск должен узнаваться
    /// так же, как dock и слой рабочего стола.
    /// </summary>
    public bool GlanceAppIcons { get; }

    /// <summary>
    /// Переносить оформление Glaze на Windows: системный акцент, светлый или тёмный режим
    /// приложений и прозрачность. Системные приложения и рамки окон окрашиваются так же,
    /// как оболочка. Исходные значения запоминаются и возвращаются при выключении.
    /// </summary>
    public bool SystemAppearanceEnabled { get; }

    /// <summary>
    /// Заменять обои рабочего стола градиентом из основного цвета и акцента Glaze.
    /// Исходные обои запоминаются и возвращаются при выключении. По умолчанию выключено:
    /// обои — личный выбор пользователя, менять их без согласия нельзя.
    /// </summary>
    public bool GlazeWallpaperEnabled { get; }

    /// <summary>
    /// Показывать безопасный слой рабочего стола Glaze: неактивирующее окно уровня
    /// рабочего стола со значками приложений активной вкладки. Explorer при этом не
    /// заменяется, обычные окна остаются поверх слоя. По умолчанию выключено.
    /// </summary>
    public bool GlazeDesktopLayerEnabled { get; }

    /// <summary>
    /// Заменять системный Alt+Tab переключателем приложений в стиле macOS: панель со
    /// значками приложений, одна иконка на приложение, выбор Tab или стрелками, отпускание
    /// Alt активирует выбранное. По умолчанию включено.
    /// </summary>
    public bool AltTabSwitcherEnabled { get; }

    /// <summary>
    /// Задержка показа панели переключателя в миллисекундах (0–300). Быстрое нажатие и
    /// отпускание Alt+Tab переключает приложение без появления панели.
    /// </summary>
    public int AltTabPanelDelayMs { get; }

    /// <summary>
    /// Разворачивать свёрнутые окна при активации через переключатель. По умолчанию
    /// выключено, как в macOS: свёрнутое приложение активируется, но остаётся свёрнутым.
    /// Shift при отпускании Alt разворачивает окно и при выключенной настройке.
    /// </summary>
    public bool AltTabRestoreMinimized { get; }

    public static UserSettings CreateDefault() => new();

    private static ExplorerViewMode ValidateExplorerViewMode(ExplorerViewMode mode, string parameterName) =>
        mode is ExplorerViewMode.Icons or ExplorerViewMode.List
            ? mode
            : throw new ArgumentOutOfRangeException(parameterName, mode, "The Explorer view mode is not supported.");

    /// <summary>
    /// Ограничивает прозрачность панелей безопасным диапазоном. Значение вне диапазона
    /// не отклоняется, а приводится к ближайшей границе: документ настроек, записанный
    /// другой версией приложения, не должен считаться повреждённым.
    /// </summary>
    private static int NormalizeTransparency(int transparency) =>
        Math.Clamp(transparency, 0, MaxTransparency);

    /// <summary>
    /// Приводит число устройств в строке к безопасному диапазону. Значение вне диапазона
    /// не отклоняется, а приводится к ближайшей границе: документ настроек, записанный
    /// другой версией приложения, не должен считаться повреждённым.
    /// </summary>
    private static int NormalizeDeviceRowLimit(int limit) =>
        Math.Clamp(limit, MinTopBarDeviceRowLimit, MaxTopBarDeviceRowLimit);

    /// <summary>
    /// Приводит задержку панели переключателя к безопасному диапазону. Значение вне
    /// диапазона не отклоняется, а приводится к ближайшей границе: документ настроек,
    /// записанный другой версией приложения, не должен считаться повреждённым.
    /// </summary>
    private static int NormalizeAltTabPanelDelay(int delay) =>
        Math.Clamp(delay, MinAltTabPanelDelayMs, MaxAltTabPanelDelayMs);

    /// <summary>
    /// Нормализует избранные папки Explorer: отбрасывает пустые и повторяющиеся пути,
    /// сохраняя порядок пользователя, и ограничивает число элементов.
    /// </summary>
    private static IReadOnlyList<string> NormalizeExplorerFavorites(IReadOnlyList<string>? favorites)
    {
        if (favorites is null || favorites.Count == 0)
        {
            return EmptyExplorerFavorites;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(Math.Min(favorites.Count, MaxExplorerFavorites));

        foreach (var favorite in favorites)
        {
            var normalized = favorite?.Trim().TrimEnd('\\');

            if (string.IsNullOrEmpty(normalized) || !seen.Add(normalized))
            {
                continue;
            }

            result.Add(normalized);

            if (result.Count >= MaxExplorerFavorites)
            {
                break;
            }
        }

        return result.Count == 0 ? EmptyExplorerFavorites : result;
    }

    private static ThemeMode ValidateThemeMode(ThemeMode mode, string parameterName) =>
        mode is ThemeMode.System or ThemeMode.Light or ThemeMode.Dark
            ? mode
            : throw new ArgumentOutOfRangeException(parameterName, mode, "The theme mode is not supported.");

    private static string? NormalizeAccent(string? accentId)
    {
        var normalized = ModelValidation.Optional(accentId, nameof(accentId));

        if (normalized is null)
        {
            return null;
        }

        if (!AccentPalette.IsKnown(normalized))
        {
            throw new ArgumentException($"The accent '{normalized}' is not supported.", nameof(accentId));
        }

        return normalized;
    }

    private static IReadOnlyDictionary<string, string> NormalizeMonitorNames(IReadOnlyDictionary<string, string>? names)
    {
        if (names is null || names.Count == 0)
        {
            return EmptyMonitorNames;
        }

        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in names)
        {
            var normalizedKey = key?.Trim();
            var normalizedValue = value?.Trim();

            if (string.IsNullOrEmpty(normalizedKey) || string.IsNullOrEmpty(normalizedValue))
            {
                continue;
            }

            copy[normalizedKey] = normalizedValue;
        }

        return copy.Count == 0 ? EmptyMonitorNames : copy;
    }

    /// <summary>
    /// Нормализует список закреплённых в dock приложений: отбрасывает пустые и повторяющиеся
    /// идентификаторы, сохраняя порядок пользователя, и ограничивает число элементов.
    /// </summary>
    private static IReadOnlyList<string> NormalizeDockPinnedApps(IReadOnlyList<string>? apps)
    {
        if (apps is null || apps.Count == 0)
        {
            return EmptyDockPinnedApps;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(Math.Min(apps.Count, MaxDockPinnedApps));

        foreach (var appId in apps)
        {
            var normalized = appId?.Trim();

            if (string.IsNullOrEmpty(normalized) || !seen.Add(normalized))
            {
                continue;
            }

            result.Add(normalized);

            if (result.Count >= MaxDockPinnedApps)
            {
                break;
            }
        }

        return result.Count == 0 ? EmptyDockPinnedApps : result;
    }
}
