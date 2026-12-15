using GlazeShell.Core.Models;

namespace GlazeShell.Data.Serialization;

public sealed class DockAppGroupDocument
{
    public Guid Id { get; set; }
    public string? Name { get; set; }
    public DockGroupSide Side { get; set; }
    public List<string>? AppIds { get; set; }
    public List<string>? Folders { get; set; }
    public bool? OpenFolderDirectly { get; set; }
}

/// <summary>
/// Документ настроек пользователя (`settings.json`).
/// </summary>
public sealed class SettingsDocument
{
    public const string DefaultLanguage = "system";

    public int SchemaVersion { get; set; } = SchemaVersions.Settings;

    public bool StartWithWindows { get; set; }

    public bool MinimizeToTray { get; set; }

    public bool ShowDesktopOnStartup { get; set; } = true;

    public bool RestoreLastLayout { get; set; } = true;

    public string? Language { get; set; } = DefaultLanguage;

    public string? ActiveThemeId { get; set; }

    public string? ThemeMode { get; set; }

    public string? AccentId { get; set; }

    public string? BaseColorId { get; set; }

    public bool TopBarEnabled { get; set; } = true;

    public bool DockEnabled { get; set; } = true;

    /// <summary>Заменяет ли dock системную панель задач, скрывая её на время работы.</summary>
    public bool DockReplacesTaskbar { get; set; } = true;

    /// <summary>Идентификаторы приложений, закреплённых в dock, в порядке отображения.</summary>
    public List<string>? DockPinnedApps { get; set; }

    /// <summary>Полные пути папок, добавленных в «Избранное» Explorer (E2).</summary>
    public List<string>? ExplorerFavorites { get; set; }

    /// <summary>Вид списка Explorer (E1): <c>icons</c> или <c>list</c>.</summary>
    public string? ExplorerViewMode { get; set; }

    /// <summary>Уменьшение движения (доступность, I5): сокращённые или отключённые анимации.</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>Высокая контрастность (доступность, I5): принудительный контрастный режим.</summary>
    public bool HighContrast { get; set; }

    /// <summary>Включена ли горячая клавиша восстановления интерфейса Windows (I2).</summary>
    public bool RecoveryHotkeyEnabled { get; set; } = true;

    /// <summary>Комбинация клавиш восстановления интерфейса Windows (I2).</summary>
    public string? RecoveryHotkeyId { get; set; }

    /// <summary>Безопасный режим запуска без хуков и оверлеев (I2).</summary>
    public bool SafeModeEnabled { get; set; }

    /// <summary>
    /// Включена ли настраиваемая прозрачность панелей. Отсутствие значения в старом
    /// документе означает значение по умолчанию.
    /// </summary>
    public bool? TransparencyEnabled { get; set; }

    /// <summary>Прозрачность верхней панели в процентах (0–90).</summary>
    public int? TopBarTransparency { get; set; }

    /// <summary>Прозрачность dock в процентах (0–90).</summary>
    public int? DockTransparency { get; set; }

    public int? DockSizePercent { get; set; }

    public bool? DockMonochromeIcons { get; set; }

    public bool? DockGroupsEnabled { get; set; }

    public bool? DockGroupsEdgeOverWindows { get; set; }

    public bool? HideGroupedDesktopIcons { get; set; }

    public List<DockAppGroupDocument?>? DockAppGroups { get; set; }

    public int? DockMaxWidthPercent { get; set; }

    /// <summary>Прозрачность меню «Пуск» в процентах (0–90).</summary>
    public int? StartMenuTransparency { get; set; }

    public bool? TopBarMatte { get; set; }

    public bool? DockMatte { get; set; }

    public bool? StartMenuMatte { get; set; }

    public StartMenuPosition? StartMenuPosition { get; set; }
    public StartMenuEdge StartMenuEdge { get; set; }
    public bool? OverviewDesktopDrag { get; set; }
    public bool? EdgeDesktopDrag { get; set; }
    public bool? OverviewHints { get; set; }

    /// <summary>
    /// Скрывать панели, пока активно окно Glaze Shell. Отсутствие значения в старом
    /// документе означает включённое поведение.
    /// </summary>
    public bool? HidePanelsInGlazeShell { get; set; }

    /// <summary>
    /// Разрешать верхней панели закрываться при открытом «Центре управления». Отсутствие
    /// значения в старом документе означает выключенное поведение (панель удерживается).
    /// </summary>
    public bool? TopBarHidesWithQuickSettings { get; set; }

    /// <summary>Мелкие цифры громкости у значка в верхней панели. По умолчанию выключены.</summary>
    public bool? TopBarVolumePercent { get; set; }

    /// <summary>
    /// Сколько значков подключённых устройств с зарядом помещается в строке верхней панели.
    /// Отсутствие значения в старом документе означает значение по умолчанию.
    /// </summary>
    public int? TopBarDeviceRowLimit { get; set; }

    /// <summary>
    /// Настоящие значки приложений и окон в результатах поиска. Отсутствие значения в
    /// старом документе означает включённое поведение.
    /// </summary>
    public bool? GlanceAppIcons { get; set; }

    /// <summary>
    /// Переносить оформление Glaze на Windows. Отсутствие значения в старом документе
    /// означает включённое поведение.
    /// </summary>
    public bool? SystemAppearanceEnabled { get; set; }

    /// <summary>Заменять обои рабочего стола градиентом Glaze. По умолчанию выключено.</summary>
    public bool? GlazeWallpaperEnabled { get; set; }

    /// <summary>Показывать безопасный слой рабочего стола Glaze. По умолчанию выключено.</summary>
    public bool? GlazeDesktopLayerEnabled { get; set; }

    /// <summary>
    /// Заменять системный Alt+Tab переключателем приложений в стиле macOS. Отсутствие
    /// значения в старом документе означает включённое поведение.
    /// </summary>
    public bool? AltTabSwitcherEnabled { get; set; }

    /// <summary>Задержка появления панели переключателя в миллисекундах (0–300).</summary>
    public int? AltTabPanelDelayMs { get; set; }

    /// <summary>Разворачивать свёрнутые окна при активации. По умолчанию выключено.</summary>
    public bool? AltTabRestoreMinimized { get; set; }

    /// <summary>
    /// Старое общее значение прозрачности стекла (0–90). Сохранено для чтения документов
    /// предыдущих версий: если новые поля отсутствуют, значение переносится в оба ползунка.
    /// </summary>
    public int? GlassTransparency { get; set; }

    public Dictionary<string, string>? MonitorNames { get; set; }

    public static SettingsDocument FromSettings(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new SettingsDocument
        {
            SchemaVersion = SchemaVersions.Settings,
            StartWithWindows = settings.StartWithWindows,
            MinimizeToTray = settings.MinimizeToTray,
            ShowDesktopOnStartup = settings.ShowDesktopOnStartup,
            RestoreLastLayout = settings.RestoreLastLayout,
            Language = settings.Language,
            ActiveThemeId = settings.ActiveThemeId,
            ThemeMode = settings.ThemeMode.ToId(),
            AccentId = settings.AccentId,
            BaseColorId = settings.BaseColorId,
            TopBarEnabled = settings.TopBarEnabled,
            DockEnabled = settings.DockEnabled,
            DockReplacesTaskbar = settings.DockReplacesTaskbar,
            DockPinnedApps = settings.DockPinnedApps.Count == 0
                ? null
                : new List<string>(settings.DockPinnedApps),
            ExplorerFavorites = settings.ExplorerFavorites.Count == 0
                ? null
                : new List<string>(settings.ExplorerFavorites),
            ExplorerViewMode = settings.ExplorerViewMode.ToId(),
            ReduceMotion = settings.ReduceMotion,
            HighContrast = settings.HighContrast,
            RecoveryHotkeyEnabled = settings.RecoveryHotkeyEnabled,
            RecoveryHotkeyId = settings.RecoveryHotkeyId,
            SafeModeEnabled = settings.SafeModeEnabled,
            TransparencyEnabled = settings.TransparencyEnabled,
            TopBarTransparency = settings.TopBarTransparency,
            DockTransparency = settings.DockTransparency,
            DockSizePercent = settings.DockSizePercent,
            DockMonochromeIcons = settings.DockMonochromeIcons,
            DockGroupsEnabled = settings.DockGroupsEnabled,
            DockGroupsEdgeOverWindows = settings.DockGroupsEdgeOverWindows,
            HideGroupedDesktopIcons = settings.HideGroupedDesktopIcons,
            DockAppGroups = settings.DockAppGroups.Select(group => (DockAppGroupDocument?)new DockAppGroupDocument
            {
                Id = group.Id, Name = group.Name, Side = group.Side, AppIds = group.AppIds.ToList(), Folders = group.Folders.ToList(),
                OpenFolderDirectly = group.OpenFolderDirectly,
            }).ToList(),
            DockMaxWidthPercent = settings.DockMaxWidthPercent,
            StartMenuTransparency = settings.StartMenuTransparency,
            TopBarMatte = settings.TopBarMatte,
            DockMatte = settings.DockMatte,
            StartMenuMatte = settings.StartMenuMatte,
            StartMenuPosition = settings.StartMenuPosition,
            StartMenuEdge = settings.StartMenuEdge,
            OverviewDesktopDrag = settings.OverviewDesktopDrag,
            EdgeDesktopDrag = settings.EdgeDesktopDrag,
            OverviewHints = settings.OverviewHints,
            HidePanelsInGlazeShell = settings.HidePanelsInGlazeShell,
            TopBarHidesWithQuickSettings = settings.TopBarHidesWithQuickSettings,
            TopBarVolumePercent = settings.TopBarVolumePercent,
            TopBarDeviceRowLimit = settings.TopBarDeviceRowLimit,
            GlanceAppIcons = settings.GlanceAppIcons,
            SystemAppearanceEnabled = settings.SystemAppearanceEnabled,
            GlazeWallpaperEnabled = settings.GlazeWallpaperEnabled,
            GlazeDesktopLayerEnabled = settings.GlazeDesktopLayerEnabled,
            AltTabSwitcherEnabled = settings.AltTabSwitcherEnabled,
            AltTabPanelDelayMs = settings.AltTabPanelDelayMs,
            AltTabRestoreMinimized = settings.AltTabRestoreMinimized,
            MonitorNames = settings.MonitorNames.Count == 0
                ? null
                : new Dictionary<string, string>(settings.MonitorNames, StringComparer.OrdinalIgnoreCase)
        };
    }
}

/// <summary>
/// Преобразование документа настроек в доменную модель.
/// </summary>
public static class SettingsDocumentMapper
{
    public static bool TryMap(SettingsDocument? document, out UserSettings? settings, out IReadOnlyList<string> diagnostics)
    {
        var messages = new List<string>();

        if (document is null)
        {
            settings = null;
            diagnostics = ["The settings document is missing."];
            return false;
        }

        var language = document.Language ?? SettingsDocument.DefaultLanguage;
        if (!PersistenceLimits.IsValidIdentifier(language))
        {
            messages.Add($"The language '{document.Language}' is not valid.");
        }

        if (document.ActiveThemeId is not null && !PersistenceLimits.IsValidIdentifier(document.ActiveThemeId))
        {
            messages.Add($"The theme identifier '{document.ActiveThemeId}' is not valid.");
        }

        var themeMode = ThemeMode.System;
        if (document.ThemeMode is not null && !ThemeModeExtensions.TryParse(document.ThemeMode, out themeMode))
        {
            messages.Add($"The theme mode '{document.ThemeMode}' is not valid.");
        }

        if (document.AccentId is not null && !AccentPalette.IsKnown(document.AccentId))
        {
            messages.Add($"The accent '{document.AccentId}' is not valid.");
        }

        if (document.BaseColorId is not null && !AccentPalette.IsKnown(document.BaseColorId))
        {
            messages.Add($"The base color '{document.BaseColorId}' is not valid.");
        }

        var explorerViewMode = ExplorerViewMode.Icons;
        if (document.ExplorerViewMode is not null && !ExplorerViewModeExtensions.TryParse(document.ExplorerViewMode, out explorerViewMode))
        {
            messages.Add($"The Explorer view mode '{document.ExplorerViewMode}' is not valid.");
        }

        var monitorNames = MapMonitorNames(document.MonitorNames, messages);
        var dockPinnedApps = MapDockPinnedApps(document.DockPinnedApps, messages);
        var explorerFavorites = MapExplorerFavorites(document.ExplorerFavorites, messages);
        // Старый документ хранил одну общую прозрачность стекла. Переносим её в оба
        // ползунка, чтобы после обновления панели не стали внезапно непрозрачными.
        var topBarTransparency = document.TopBarTransparency
            ?? document.GlassTransparency
            ?? UserSettings.DefaultTopBarTransparency;
        var dockTransparency = document.DockTransparency
            ?? document.GlassTransparency
            ?? UserSettings.DefaultDockTransparency;
        var startMenuTransparency = document.StartMenuTransparency
            ?? UserSettings.DefaultStartMenuTransparency;

        if (topBarTransparency < 0 || topBarTransparency > UserSettings.MaxTransparency)
        {
            messages.Add($"The top bar transparency '{topBarTransparency}' is not valid.");
        }

        if (dockTransparency < 0 || dockTransparency > UserSettings.MaxTransparency)
        {
            messages.Add($"The dock transparency '{dockTransparency}' is not valid.");
        }

        if (startMenuTransparency < 0 || startMenuTransparency > UserSettings.MaxTransparency)
        {
            messages.Add($"The start menu transparency '{startMenuTransparency}' is not valid.");
        }

        if (messages.Count > 0)
        {
            settings = null;
            diagnostics = messages;
            return false;
        }

        settings = new UserSettings(
            document.StartWithWindows,
            document.MinimizeToTray,
            document.ShowDesktopOnStartup,
            document.RestoreLastLayout,
            language,
            document.ActiveThemeId,
            monitorNames,
            themeMode,
            document.AccentId,
            document.BaseColorId,
            document.TopBarEnabled,
            document.DockEnabled,
            dockPinnedApps,
            document.DockReplacesTaskbar,
            explorerFavorites,
            explorerViewMode,
            document.ReduceMotion,
            document.HighContrast,
            document.RecoveryHotkeyEnabled,
            document.RecoveryHotkeyId,
            document.SafeModeEnabled,
            document.TransparencyEnabled ?? true,
            topBarTransparency,
            dockTransparency,
            document.HidePanelsInGlazeShell ?? true,
            startMenuTransparency,
            document.TopBarHidesWithQuickSettings ?? false,
            document.TopBarVolumePercent ?? false,
            document.TopBarDeviceRowLimit ?? UserSettings.DefaultTopBarDeviceRowLimit,
            document.GlanceAppIcons ?? true,
            document.SystemAppearanceEnabled ?? true,
            document.GlazeWallpaperEnabled ?? false,
            document.GlazeDesktopLayerEnabled ?? false,
            document.AltTabSwitcherEnabled ?? true,
            document.AltTabPanelDelayMs ?? UserSettings.DefaultAltTabPanelDelayMs,
            document.AltTabRestoreMinimized ?? false,
            document.DockSizePercent ?? UserSettings.DefaultDockSizePercent,
            document.DockMaxWidthPercent ?? UserSettings.DefaultDockMaxWidthPercent,
            document.StartMenuPosition, document.OverviewDesktopDrag ?? true, document.EdgeDesktopDrag ?? true,
            document.OverviewHints ?? false, document.StartMenuEdge,
            document.TopBarMatte ?? true, document.DockMatte ?? true, document.StartMenuMatte ?? true,
            dockMonochromeIcons: document.DockMonochromeIcons ?? false,
            dockGroupsEnabled: document.DockGroupsEnabled ?? false,
            dockGroupsEdgeOverWindows: document.DockGroupsEdgeOverWindows ?? false,
            hideGroupedDesktopIcons: document.HideGroupedDesktopIcons ?? false,
            dockAppGroups: ReadDockGroups(document.DockAppGroups));
        diagnostics = Array.Empty<string>();
        return true;
    }

    private static List<DockAppGroup> ReadDockGroups(List<DockAppGroupDocument?>? documents)
    {
        var groups = new List<DockAppGroup>();
        var seen = new HashSet<Guid>();
        foreach (var document in documents ?? [])
        {
            if (document is not { Name: { } name } || document.Id == Guid.Empty ||
                !Enum.IsDefined(document.Side) || name.Trim().Length is 0 or > DockAppGroup.MaxName ||
                name.Any(char.IsControl) || !seen.Add(document.Id)) continue;
            groups.Add(new DockAppGroup(document.Id, name, document.Side, document.AppIds, document.Folders, document.OpenFolderDirectly ?? false));
        }
        return groups;
    }

    private static Dictionary<string, string> MapMonitorNames(
        Dictionary<string, string>? names,
        List<string> messages)
    {
        if (names is null || names.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        if (names.Count > PersistenceLimits.MaxMonitorNames)
        {
            messages.Add($"The settings document contains more than {PersistenceLimits.MaxMonitorNames} monitor names.");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in names)
        {
            if (string.IsNullOrWhiteSpace(key) || !PersistenceLimits.IsValidIdentifier(key))
            {
                messages.Add($"The monitor identifier '{key}' is not valid.");
                continue;
            }

            if (!PersistenceLimits.IsValidName(value))
            {
                messages.Add($"The monitor name of '{key}' is not valid.");
                continue;
            }

            parsed[key] = value;
        }

        return parsed;
    }

    private static List<string> MapDockPinnedApps(List<string>? apps, List<string> messages)
    {
        var parsed = new List<string>();

        if (apps is null || apps.Count == 0)
        {
            return parsed;
        }

        if (apps.Count > UserSettings.MaxDockPinnedApps)
        {
            messages.Add($"The settings document contains more than {UserSettings.MaxDockPinnedApps} dock pinned applications.");
            return parsed;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var appId in apps)
        {
            if (!PersistenceLimits.IsValidIdentifier(appId))
            {
                messages.Add($"The dock pinned application '{appId}' is not valid.");
                continue;
            }

            if (seen.Add(appId))
            {
                parsed.Add(appId);
            }
        }

        return parsed;
    }

    /// <summary>
    /// Разбирает избранные папки Explorer (E2). Полный путь бывает длиннее обычного имени,
    /// поэтому проверяется только отсутствие управляющих символов: длину списка и документа
    /// ограничивают <see cref="UserSettings.MaxExplorerFavorites"/> и лимит размера файла.
    /// </summary>
    private static List<string> MapExplorerFavorites(List<string>? favorites, List<string> messages)
    {
        var parsed = new List<string>();

        if (favorites is null || favorites.Count == 0)
        {
            return parsed;
        }

        if (favorites.Count > UserSettings.MaxExplorerFavorites)
        {
            messages.Add($"The settings document contains more than {UserSettings.MaxExplorerFavorites} Explorer favorites.");
            return parsed;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var favorite in favorites)
        {
            if (string.IsNullOrWhiteSpace(favorite) || PersistenceLimits.ContainsControlCharacters(favorite))
            {
                messages.Add($"The Explorer favorite '{favorite}' is not valid.");
                continue;
            }

            var normalized = favorite.Trim().TrimEnd('\\');

            if (normalized.Length > 0 && seen.Add(normalized))
            {
                parsed.Add(normalized);
            }
        }

        return parsed;
    }
}
