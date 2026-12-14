using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Services;
using GlazeShell.Windows.SystemAccessibility;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Core.Theming;
using CorePalette = GlazeShell.Core.Theming.GlazePalette;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace GlazeShell.App.Theming;

/// <summary>
/// Применяет тему оформления Glaze Shell к визуальному дереву: переключает
/// <see cref="FrameworkElement.RequestedTheme"/> (светлая/тёмная) и обновляет цвета
/// токенов-кистей в ресурсах приложения. Собственные кисти меняются на месте, поэтому
/// уже открытые элементы перекрашиваются без перезагрузки XAML.
/// </summary>
/// <remarks>
/// Здесь же живёт поддержка доступности (функция I5): в режиме высокой контрастности
/// приглушённые цвета и стекло заменяются системными, а фокус-ринг становится контрастным.
/// </remarks>
public sealed class ThemeApplicator
{
    private const string BackgroundKey = "GlazeBackgroundBrush";
    private const string SurfaceKey = "GlazeSurfaceBrush";
    private const string ElevatedKey = "GlazeElevatedBrush";
    private const string BorderKey = "GlazeBorderBrush";
    private const string GlassKey = "GlazeGlassBrush";
    private const string TopBarGlassKey = "GlazeTopBarGlassBrush";
    private const string DockGlassKey = "GlazeDockGlassBrush";
    private const string StartMenuGlassKey = "GlazeStartMenuGlassBrush";
    private const string PillKey = "GlazeTopBarPillBrush";
    private const string BlackKey = "GlazeBlackBrush";
    private const string WhiteKey = "GlazeWhiteBrush";
    private const string TextPrimaryKey = "GlazeTextPrimaryBrush";
    private const string TextSecondaryKey = "GlazeTextSecondaryBrush";
    private const string TextMutedKey = "GlazeTextMutedBrush";
    private const string AccentKey = "GlazeAccentBrush";
    private const string GlassTextPrimaryKey = "GlazeGlassTextPrimaryBrush";
    private const string GlassTextSecondaryKey = "GlazeGlassTextSecondaryBrush";
    private const string GlassTextMutedKey = "GlazeGlassTextMutedBrush";
    private const string GlassTextAccentKey = "GlazeGlassTextAccentBrush";
    private const string PanelTextPrimaryKey = "GlazePanelTextPrimaryBrush";
    private const string PanelTextSecondaryKey = "GlazePanelTextSecondaryBrush";
    private const string PanelTextMutedKey = "GlazePanelTextMutedBrush";
    private const string PanelTextAccentKey = "GlazePanelTextAccentBrush";
    private const string PanelCardKey = "GlazePanelCardBrush";
    private const string PanelCardTextPrimaryKey = "GlazePanelCardTextPrimaryBrush";
    private const string PanelCardTextSecondaryKey = "GlazePanelCardTextSecondaryBrush";
    private const string SelectionKey = "GlazeSelectionBrush";
    private const string HoverKey = "GlazeHoverBrush";
    private const string PressedKey = "GlazePressedBrush";
    private const string AccentFillKey = "AccentFillColorDefaultBrush";
    private const string TextOnAccentPrimaryKey = "TextOnAccentFillColorPrimaryBrush";
    private const string TextOnAccentSecondaryKey = "TextOnAccentFillColorSecondaryBrush";
    private const string HighlightAccentKey = "SystemControlHighlightAccentBrush";
    private const string BackgroundAccentKey = "SystemControlBackgroundAccentBrush";
    private const string SliderAccentKey = "SliderTrackValueFill";
    private const string ToggleAccentKey = "ToggleSwitchFillOn";
    private const string ListViewItemPointerOverKey = "ListViewItemBackgroundPointerOver";
    private const string ListViewItemPressedKey = "ListViewItemBackgroundPressed";
    private const string ListViewItemSelectedKey = "ListViewItemBackgroundSelected";
    private const string ListViewItemSelectedPointerOverKey = "ListViewItemBackgroundSelectedPointerOver";
    private const string ListViewItemSelectedPressedKey = "ListViewItemBackgroundSelectedPressed";
    private const string FocusPrimaryKey = "FocusVisualPrimaryBrush";
    private const string FocusSecondaryKey = "FocusVisualSecondaryBrush";
    private const string BrandGradientKey = "GlazeBrandGradientBrush";

    private const byte SelectionAlpha = 0x33;

    /// <summary>
    /// Прозрачность подсветки под курсором и нажатия. Полупрозрачная примесь акцента
    /// читается и на тёмной поверхности, и на светлой, и на стекле панелей.
    /// </summary>
    private const byte HoverAlpha = 0x24;
    private const byte PressedAlpha = 0x40;

    /// <summary>
    /// Высота перехода от плотности полосы к плотности всплывающей панели (DIP). Верхний
    /// край панели примыкает к полосе, поэтому первые пиксели совпадают с ней по цвету и
    /// дальше плавно уплотняются: граница перестаёт читаться как отдельный прямоугольник.
    /// </summary>
    private const double OverlayFadeHeight = 48;

    /// <summary>
    /// Прозрачность выделения в контрастном режиме. Выделение остаётся заметным, но текст
    /// поверх него читается: непрозрачный системный <c>Highlight</c> с обычным текстом
    /// нечитаем на светлых схемах.
    /// </summary>
    private const byte ContrastSelectionAlpha = 0x59;

    private readonly ISettingsManager _settings;

    private readonly GlazeShell.Infrastructure.Logging.FileLogger? _materialLog;

    public ThemeApplicator(ISettingsManager settings, GlazeShell.Infrastructure.Logging.FileLogger? materialLog = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _materialLog = materialLog;
    }

    /// <summary>
    /// Режим, выбранный пользователем (не разрешённый во светлую/тёмную).
    /// </summary>
    public ThemeMode Mode { get; private set; } = ThemeMode.System;

    /// <summary>
    /// Идентификатор акцента или <c>null</c>, если используется акцент темы по умолчанию.
    /// </summary>
    public string? AccentId { get; private set; }

    /// <summary>
    /// Идентификатор основного цвета или <c>null</c>, если поверхности берут цвет темы.
    /// Основной цвет тонирует фон, панели и стекло всех окон, акцент — выделение,
    /// фокус-ринг и брендовый градиент.
    /// </summary>
    public string? BaseColorId { get; private set; }

    /// <summary>
    /// Включена ли настраиваемая прозрачность панелей.
    /// </summary>
    public bool TransparencyEnabled { get; private set; } = true;

    /// <summary>
    /// Прозрачность верхней панели в процентах (0–90).
    /// </summary>
    public int TopBarTransparency { get; private set; } = UserSettings.DefaultTopBarTransparency;

    /// <summary>
    /// Прозрачность dock в процентах (0–90).
    /// </summary>
    public int DockTransparency { get; private set; } = UserSettings.DefaultDockTransparency;

    /// <summary>
    /// Прозрачность меню «Пуск» в процентах (0–90).
    /// </summary>
    public int StartMenuTransparency { get; private set; } = UserSettings.DefaultStartMenuTransparency;

    internal byte TopBarGlassOpacity { get; private set; } = CorePalette.PanelGlassAlphaFor(UserSettings.DefaultTopBarTransparency, true);

    internal byte DockGlassOpacity { get; private set; } = CorePalette.PanelGlassAlphaFor(UserSettings.DefaultDockTransparency, true);

    /// <summary>
    /// Действует ли режим высокой контрастности: стекло отключено, цвета системные.
    /// </summary>
    public bool HighContrast { get; private set; }

    /// <summary>
    /// Требуется ли сократить или отключить анимации (доступность, I5).
    /// </summary>
    public bool ReduceMotion { get; private set; }

    public void ApplyFromSettings(FrameworkElement root) => ApplyFromSettings(root, panel: null);

    /// <summary>
    /// Применяет тему к окну и отдельно к раскрытой панели, если она есть.
    /// </summary>
    /// <param name="root">Корень визуального дерева окна.</param>
    /// <param name="panel">
    /// Элемент раскрытой панели («Центр управления», календарь, результаты поиска) или
    /// <see langword="null"/>, если панель закрыта. По его области читается фон под панелью:
    /// он бывает противоположен фону под полосой, и подписи панели выбираются отдельно.
    /// </param>
    public void ApplyFromSettings(FrameworkElement root, FrameworkElement? panel, PanelSurface surface = PanelSurface.TopBar,
        GlassBackdrop? backdropSample = null, bool? popupGlassAvailable = null,
        GlassBackdrop? barUnderlay = null, bool? barLightTone = null)
    {
        var settings = _settings.GetSettings();
        var system = SystemAccessibilityProvider.GetInfo();
        var accessibility = AccessibilityResolver.Resolve(
            settings,
            system.HighContrast,
            system.AnimationsEnabled);

        Apply(root, panel, settings.ThemeMode, settings.AccentId, settings.BaseColorId, settings.TransparencyEnabled, settings.TopBarTransparency, settings.DockTransparency, settings.StartMenuTransparency,
            settings.TopBarMatte, settings.DockMatte, settings.StartMenuMatte, accessibility, system.Palette,
            surface, backdropSample, popupGlassAvailable, barUnderlay, barLightTone);
    }

    /// <summary>
    /// Красит системный заголовок окна в цвета действующей темы. Заголовок рисует DWM,
    /// а не XAML, поэтому <see cref="FrameworkElement.RequestedTheme"/> на него не влияет:
    /// без этого вызова тёмное окно оставалось со светлой полосой сверху.
    /// </summary>
    public void ApplyTitleBar(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var light = ThemeModeResolver.Resolve(Mode, SystemUsesLightTheme()) == ThemeMode.Light;

        // Заголовок обычного окна не участвует в прозрачности панелей: он всегда плотный,
        // иначе под ним просвечивал бы рабочий стол и текст кнопок терял читаемость.
        var theme = GlazePalette.Create(light, BaseColorId, AccentId, 0);
        var titleBar = window.AppWindow.TitleBar;

        titleBar.BackgroundColor = theme.Background;
        titleBar.ForegroundColor = theme.TextPrimary;
        titleBar.InactiveBackgroundColor = theme.Background;
        titleBar.InactiveForegroundColor = theme.TextSecondary;
        titleBar.ButtonBackgroundColor = theme.Background;
        titleBar.ButtonForegroundColor = theme.TextPrimary;
        titleBar.ButtonInactiveBackgroundColor = theme.Background;
        titleBar.ButtonInactiveForegroundColor = theme.TextSecondary;
        titleBar.ButtonHoverBackgroundColor = theme.Elevated;
        titleBar.ButtonHoverForegroundColor = theme.TextPrimary;
        titleBar.ButtonPressedBackgroundColor = theme.DefaultAccent;
        titleBar.ButtonPressedForegroundColor = GlazePalette.OnAccent(theme.DefaultAccent);
    }

    public void Apply(FrameworkElement root, ThemeMode mode, string? accentId)
    {
        ArgumentNullException.ThrowIfNull(root);

        var settings = _settings.GetSettings();
        var system = SystemAccessibilityProvider.GetInfo();
        var accessibility = AccessibilityResolver.Resolve(
            settings,
            system.HighContrast,
            system.AnimationsEnabled);

        Apply(root, panel: null, mode, accentId, settings.BaseColorId, settings.TransparencyEnabled, settings.TopBarTransparency, settings.DockTransparency, settings.StartMenuTransparency,
            settings.TopBarMatte, settings.DockMatte, settings.StartMenuMatte, accessibility, system.Palette);
    }

    /// <summary>
    /// Красит токены по теме и по правилам доступности. В контрастном режиме системная палитра
    /// пользователя заменяет приглушённые оттенки, а фон стекла становится непрозрачным.
    /// </summary>
    private void Apply(
        FrameworkElement root,
        FrameworkElement? panel,
        ThemeMode mode,
        string? accentId,
        string? baseColorId,
        bool transparencyEnabled,
        int topBarTransparency,
        int dockTransparency,
        int startMenuTransparency,
        bool topBarMatte,
        bool dockMatte,
        bool startMenuMatte,
        AccessibilityState accessibility,
        SystemAccessibilityPalette palette,
        PanelSurface surface = PanelSurface.TopBar,
        GlassBackdrop? backdropSample = null,
        bool? popupGlassAvailable = null, GlassBackdrop? barUnderlay = null, bool? barLightTone = null)
    {
        var light = ThemeModeResolver.Resolve(mode, SystemUsesLightTheme()) == ThemeMode.Light;

        // Основной цвет перекрашивает поверхности, поэтому палитра собирается до акцента:
        // акцент должен читаться на тонированном фоне.
        // При сборке темы используем TopBarTransparency для универсальных токенов.
        var coreTheme = CorePalette.Create(light, baseColorId, accentId, topBarTransparency);
        var theme = GlazePalette.FromCore(coreTheme);
        var pillBrush = root.Resources.TryGetValue(PillKey, out var resource) ? resource as SolidColorBrush : null;
        var accent = theme.DefaultAccent;
        ReadingMaterials.Remove(root);

        // В контрастном режиме решение о светлой или тёмной теме принимает система:
        // собственная тема высокой контрастности Windows уже содержит свои цвета.
        if (accessibility.HighContrast) root.RequestedTheme = ElementTheme.Default;

        if (accessibility.HighContrast)
        {
            ApplyHighContrast(palette);
            if (pillBrush is not null)
            {
                SetLocalBrush(root, TopBarGlassKey, ToColor(palette.Background));
                pillBrush.Color = ToColor(palette.Background);
                SetBarText(root, ToColor(palette.Foreground), ToColor(palette.Foreground));
                SetLocalBrush(root, "GlazeBarAppIconBrush", ToColor(palette.Foreground));
                SetBarTooltip(root, ToColor(palette.Background), ToColor(palette.Foreground));
                SetLocalBrush(root, "GlazeBarCardFillBrush", ToColor(palette.Surface));
                ApplyBarCardStates(root, ToCore(ToColor(palette.Surface)), ToCore(ToColor(palette.Foreground)),
                    ToCore(ToColor(palette.Highlight)), highContrast: true, pillSurface: ToCore(ToColor(palette.Background)));
            }
            if (surface == PanelSurface.Popup) SetPopupBackground(root, ToColor(palette.Background), 255);
            ApplyLocalTheme(root, theme, ToColor(palette.Surface), panel == root,
                ToColor(palette.Foreground), ToColor(palette.SurfaceText));
            if (panel is not null && panel != root)
            {
                panel.RequestedTheme = ElementTheme.Default;
                SetPopupBackground(panel, ToColor(palette.Background), 255);
                ApplyLocalTheme(panel, theme, ToColor(palette.Surface), true,
                    ToColor(palette.Foreground), ToColor(palette.SurfaceText));
            }
        }
        else
        {
            // Без backdrop полупрозрачная кисть показывала бы чёрное окно: если прозрачность
            // выключена или система не умеет Acrylic, панели остаются плотными.
            var backdropAvailable = transparencyEnabled && PanelBackdrop.IsSupported();
            var topBarAlpha = backdropAvailable
                ? CorePalette.PanelGlassAlphaFor(topBarTransparency, topBarMatte)
                : (byte)0xFF;
            var dockAlpha = backdropAvailable
                ? CorePalette.PanelGlassAlphaFor(dockTransparency, dockMatte)
                : (byte)0xFF;
            var startMenuAlpha = backdropAvailable
                ? CorePalette.PanelGlassAlphaFor(startMenuTransparency, startMenuMatte)
                : (byte)0xFF;

            // Фон читается по области той поверхности, для которой собираются подписи:
            // под полосой и под раскрытым popover он разный, и общая схема на окно
            // делала часть подписей нечитаемой.
            var barSample = backdropAvailable && pillBrush is not null ? barUnderlay : null;
            var sample = !backdropAvailable || panel is null ? null : backdropSample ??
                (panel != root ? ReadSurface(panel, SurfaceProbe.Panel) : null);
            var panelLuminance = !backdropAvailable || panel is null ? null :
                sample?.Average.RelativeLuminance ?? DesktopWallpaper.Luminance;
            var surfaceInset = CorePalette.ResolveInsetTheme(coreTheme, baseColorId, accentId, panelLuminance);
            var surfaceText = theme;

            ApplyBrushes(theme, theme, GlazePalette.InsetSurface(coreTheme), topBarTransparency, topBarAlpha, dockAlpha, startMenuAlpha);
            ApplyPanelGlassText(theme);

            // Локальные кисти вешаются на элементы каждого окна: общие токены лежат
            // в Application.Resources, а они одни на процесс. Любое другое окно
            // перекрашивает их под свой фон, и без собственных кистей подписи полосы
            // зависели бы от того, какое окно применило тему последним.
            //
            // Когда корень окна сам является панелью (Wi-Fi, Bluetooth, dock, плашки),
            // подписи лежат на поверхности панели: им нужна схема панели, а не полосы.
            if (panel == root && surface is PanelSurface.StartMenu or PanelSurface.Popup)
            {
                var popup = surface == PanelSurface.Popup;
                var alpha = popup ? (popupGlassAvailable == false ? byte.MaxValue : topBarAlpha) : startMenuAlpha;
                var material = ResolvePanelPaint(surfaceInset, alpha, panelLuminance, sample);
                surfaceInset = material.Theme;
                surfaceText = GlazePalette.FromCore(material.Theme);
                if (popup) SetPopupBackground(root, surfaceText.Glass, material.Opacity);
                else ReadingMaterials.AddOrUpdate(root, new ReadingMaterial(surfaceText, material.Opacity));
            }
            if (pillBrush is not null)
            {
                var barGlassAvailable = backdropAvailable && popupGlassAvailable != false;
                if (!barGlassAvailable) barSample = null;
                var barLuminance = barGlassAvailable
                    ? barSample?.Average.RelativeLuminance ?? DesktopWallpaper.Luminance : null;
                var lightBar = barGlassAvailable
                    ? barLightTone ?? TopBarMaterial.PickLight(coreTheme.IsLight, null, barLuminance)
                    : coreTheme.IsLight;
                var barTheme = lightBar == coreTheme.IsLight ? coreTheme : CorePalette.Create(lightBar, baseColorId, accentId, 0);
                var barColor = TopBarMaterial.Backing(barTheme, topBarTransparency, topBarMatte, barGlassAvailable);
                SetLocalBrush(root, TopBarGlassKey, ToColor(barColor));
                var behindPills = barSample?.Under(barColor);
                var luminance = barGlassAvailable ? behindPills?.Average.RelativeLuminance ?? barLuminance : null;
                var pillTheme = barTheme;
                var clearPillAlpha = GlazePalette.SurfaceAlphaFor(topBarTransparency);
                var pillAlpha = !barGlassAvailable ? byte.MaxValue :
                    topBarMatte ? (byte)(clearPillAlpha + (255 - clearPillAlpha) / 7) : clearPillAlpha;
                var pillBase = pillTheme with { Glass = CorePalette.InsetSurface(pillTheme) };
                var pillPaint = behindPills?.Resolve(pillBase, pillAlpha) ??
                    CorePalette.ResolveReadingSurface(pillBase, pillAlpha, luminance, compactPopup: false);
                pillBrush.Color = ToColor(pillPaint.Theme.Glass.WithAlpha(pillPaint.Opacity));
                var pillText = GlazePalette.FromCore(pillPaint.Theme);
                SetBarText(root, pillText.TextPrimary, pillText.TextSecondary);
                SetLocalBrush(root, "GlazeBarAppIconBrush", ToColor(TopBarIconContrast.Resolve(
                    pillPaint.Theme.TextPrimary, pillPaint.Theme.Glass.WithAlpha(pillPaint.Opacity), behindPills)));
                var tooltip = CorePalette.ResolveReadingSurface(pillBase, byte.MaxValue, luminance, compactPopup: true).Theme;
                SetBarTooltip(root, ToColor(tooltip.Glass), ToColor(tooltip.TextPrimary));
                SetLocalBrush(root, "GlazeBarCardFillBrush", pillText.Glass);
                ApplyBarCardStates(root, pillPaint.Theme.Glass, ToCore(pillText.TextSecondary),
                    ToCore(pillText.AccentForeground), highContrast: false,
                    pillSurface: behindPills?.Under(ToCore(pillBrush.Color)).Average ?? pillPaint.Theme.Glass);
                surfaceText = pillText with { TextMuted = pillText.TextSecondary };
            }

            root.RequestedTheme = panel == root || pillBrush is not null
                ? ResolveElementTheme(surfaceText) : (light ? ElementTheme.Light : ElementTheme.Dark);
            if (panel is not null || pillBrush is not null)
            {
                ApplyLocalTheme(root, surfaceText, GlazePalette.InsetSurface(surfaceInset), panel == root,
                    insetTheme: GlazePalette.FromCore(surfaceInset));
            }
            if (panel is not null && panel != root)
            {
                var material = ResolvePanelPaint(surfaceInset, topBarAlpha, panelLuminance, sample);
                surfaceInset = material.Theme;
                var popupTheme = GlazePalette.FromCore(material.Theme);
                panel.RequestedTheme = ResolveElementTheme(popupTheme);
                SetPopupBackground(panel, popupTheme.Glass, material.Opacity);
                ApplyLocalTheme(panel, popupTheme, GlazePalette.InsetSurface(surfaceInset), true,
                    insetTheme: GlazePalette.FromCore(surfaceInset));
            }
        }

        ApplyFocusVisual(accessibility.HighContrast ? ToColor(palette.Highlight) : theme.AccentForeground);

        // Брендовый градиент — акцентный: он единственный элемент, где акцент виден
        // сплошной заливкой, поэтому смена акцента заметна и на плитках приложений.
        var brand = accessibility.HighContrast ? ToColor(palette.Highlight) : accent;
        ApplyBrandGradient(brand, accessibility.HighContrast ? brand : GlazePalette.Lighten(accent, 0.4));

        Mode = mode;
        AccentId = accentId;
        BaseColorId = baseColorId;
        TransparencyEnabled = transparencyEnabled;
        TopBarTransparency = topBarTransparency;
        DockTransparency = dockTransparency;
        StartMenuTransparency = startMenuTransparency;
        TopBarGlassOpacity = CorePalette.PanelGlassAlphaFor(topBarTransparency, topBarMatte);
        DockGlassOpacity = CorePalette.PanelGlassAlphaFor(dockTransparency, dockMatte);
        HighContrast = accessibility.HighContrast;
        ReduceMotion = accessibility.ReduceMotion;
    }

    /// <summary>
    /// Создаёт Acrylic-backdrop для панели под текущую тему и её ползунок прозрачности.
    /// Возвращает <c>null</c>, когда прозрачность выключена, включён режим высокой
    /// контрастности или система не поддерживает Acrylic: тогда панель остаётся плотной.
    /// </summary>
    /// <param name="surface">Панель: верхняя, dock или меню «Пуск».</param>
    internal void ApplyToast(Window window, FrameworkElement root, global::Windows.Graphics.RectInt32 bounds, bool visible)
    {
        if (!visible)
        {
            var sample = TransparencyEnabled && !HighContrast
                ? ScreenLuminance.Sample(bounds.X, bounds.Y, bounds.Width, bounds.Height) : null;
            ApplyFromSettings(root, root, PanelSurface.Popup, sample);
            if ((window.SystemBackdrop is null) != (GetTopBarMaterialKey().Transparency < 0))
                window.SystemBackdrop = CreatePanelBackdrop(PanelSurface.TopBar);
        }
        else RefreshLocalText(root);
    }

    internal (int Transparency, Color Tint) GetTopBarMaterialKey()
    {
        if (HighContrast || !TransparencyEnabled || !PanelBackdrop.IsSupported()) return (-1, default);
        var light = ThemeModeResolver.Resolve(Mode, SystemUsesLightTheme()) == ThemeMode.Light;
        return (TopBarTransparency, GlazePalette.Create(light, BaseColorId, AccentId, 0).Glass);
    }

    public SystemBackdrop? CreatePanelBackdrop(PanelSurface surface, Color? tintOverride = null, Action? materialChanged = null,
        bool bindClientBrushFirst = false)
    {
        if (HighContrast || !TransparencyEnabled || !PanelBackdrop.IsSupported())
        {
            return null;
        }

        var (tint, transparency) = PanelMaterial(surface, tintOverride);
        return new PanelBackdrop(tint, 1 - transparency / 100.0, state =>
        {
            _materialLog?.Write(GlazeShell.Infrastructure.Logging.GlazeLogLevel.Information,
                "Acrylic", $"{surface}: {state} (transparency {transparency}%).");
            materialChanged?.Invoke();
        }, bindClientBrushFirst);
    }

    internal PanelBackdrop? ReconcilePanelBackdrop(Window window, PanelSurface surface, Color? tintOverride = null,
        Action? materialChanged = null, bool bindClientBrushFirst = false)
    {
        if (window.SystemBackdrop is PanelBackdrop current)
        {
            if (!HighContrast && TransparencyEnabled)
            {
                var (tint, transparency) = PanelMaterial(surface, tintOverride);
                current.UpdateMaterial(tint, 1 - transparency / 100.0);
                return current;
            }
            window.SystemBackdrop = null;
            current.Dispose();
            return null;
        }
        var next = CreatePanelBackdrop(surface, tintOverride, materialChanged, bindClientBrushFirst) as PanelBackdrop;
        if (next is not null) window.SystemBackdrop = next;
        return next;
    }

    private (Color Tint, int Transparency) PanelMaterial(PanelSurface surface, Color? tintOverride)
    {
        var light = ThemeModeResolver.Resolve(Mode, SystemUsesLightTheme()) == ThemeMode.Light;
        var transparency = Math.Clamp(
            surface switch
            {
                PanelSurface.Dock => DockTransparency,
                PanelSurface.StartMenu => StartMenuTransparency,
                _ => TopBarTransparency,
            },
            0,
            UserSettings.MaxTransparency);

        // Плотность тонирования обратна ползунку: 0 % — плотная панель, 90 % — почти
        // только размытие. Цвет берём непрозрачным: прозрачность задаёт контроллер,
        // а не альфа-канал краски.
        var theme = GlazePalette.Create(light, BaseColorId, AccentId, 0);
        var tint = tintOverride ?? theme.Glass;
        return (Color.FromArgb(0xFF, tint.R, tint.G, tint.B), transparency);
    }

    private static GlassBackdrop? ReadSurface(FrameworkElement root, SurfaceProbe surface)
    {
        try
        {
            if (root.ActualWidth < 1 || root.ActualHeight < 1)
            {
                return null;
            }

            var scale = root.XamlRoot?.RasterizationScale ?? 1;

            if (scale <= 0)
            {
                scale = 1;
            }

            // Область отсчёта берётся из указанного элемента, а не из всего окна: у окна
            // верхней панели высота включает раскрытый popover, и средняя яркость по нему
            // относилась бы сразу к двум разным фонам.
            var area = surface != SurfaceProbe.Panel
                ? new global::Windows.Foundation.Rect(0, 0, root.ActualWidth, BarProbeHeight)
                : new global::Windows.Foundation.Rect(0, 0, root.ActualWidth, root.ActualHeight);

            var bounds = root.TransformToVisual(null).TransformBounds(area);

            var position = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(root.XamlRoot!.ContentIslandEnvironment.AppWindowId).Position;
            var x = position.X + (int)Math.Round(bounds.X * scale);
            var y = position.Y + (int)Math.Round((bounds.Y + (surface == SurfaceProbe.BelowTopBar ? BarProbeHeight + 6 : 0)) * scale);
            var width = (int)Math.Round(bounds.Width * scale);
            var height = (int)Math.Round(bounds.Height * scale);

            return ScreenLuminance.Sample(x, y, width, height);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // Окно могло закрыться между вызовами: тогда фон неизвестен, и схема подписей
            // остаётся темой.
            return null;
        }
    }

    /// <summary>
    /// Высота полосы верхней панели (DIP): по ней читается фон под ней. Совпадает с
    /// высотой панели в разметке окна.
    /// </summary>
    private const double BarProbeHeight = 30;

    /// <summary>Какая поверхность окна измеряется для выбора схемы подписей.</summary>
    private enum SurfaceProbe
    {
        BelowTopBar,

        /// <summary>Раскрытые панели: результаты поиска, «Центр управления», календарь.</summary>
        Panel,
    }

    /// <summary>
    /// Читает системную настройку «светлая/тёмная тема приложений». Если значение
    /// отсутствует или недоступно, считается тема светлая (как в Windows по умолчанию).
    /// </summary>
    public static bool SystemUsesLightTheme()
    {
        try
        {
            var value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);

            return value is int intValue && intValue != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static void ApplyBrushes(GlazeTheme theme, GlazeTheme glassText, Color insetSurface, int topBarTransparency, byte topBarAlpha, byte dockAlpha, byte startMenuAlpha)
    {
        var accent = theme.DefaultAccent;
        var accentForeground = theme.AccentForeground;
        var selection = GlazePalette.WithAlpha(accent, SelectionAlpha);

        SetBrush(BackgroundKey, theme.Background);
        SetBrush(SurfaceKey, theme.Surface);
        SetBrush(ElevatedKey, theme.Elevated);
        SetBrush(BorderKey, theme.Border);
        SetOverlayGlass(
            GlazePalette.WithAlpha(theme.Glass, topBarAlpha),
            GlazePalette.WithAlpha(theme.Glass, topBarAlpha));
        SetBrush(TopBarGlassKey, GlazePalette.WithAlpha(theme.Glass, topBarAlpha));
        SetBrush(DockGlassKey, GlazePalette.WithAlpha(theme.Glass, dockAlpha));
        SetBrush(StartMenuGlassKey, GlazePalette.WithAlpha(theme.Glass, startMenuAlpha));
        var pillAlpha = Math.Max(topBarAlpha, GlazePalette.SurfaceAlphaFor(topBarTransparency));
        SetBrush(PillKey, GlazePalette.WithAlpha(insetSurface, pillAlpha));

        // Карточки раскрытых панелей (сети Wi-Fi, устройства Bluetooth) лежат на
        // непрозрачной поверхности, поэтому их текст берётся из темы, а не из схемы
        // стекла: схема выбирается по обоям, и на светлом рабочем столе тёмная тема
        // давала тёмный текст на тёмной карточке. Сама карточка слегка светлее
        // поверхности темы, чтобы читалась как карточка, а не как провал.
        SetBrush(PanelCardKey, insetSurface);
        SetBrush(PanelCardTextPrimaryKey, theme.TextPrimary);
        SetBrush(PanelCardTextSecondaryKey, theme.TextSecondary);
        SetBrush(BlackKey, Color.FromArgb(0xFF, 0x00, 0x00, 0x00));
        SetBrush(WhiteKey, Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        SetBrush(TextPrimaryKey, theme.TextPrimary);
        SetBrush(TextSecondaryKey, theme.TextSecondary);
        SetBrush(TextMutedKey, theme.TextMuted);
        SetBrush(AccentKey, accentForeground);

        // Подписи на стекле выбираются по светлоте рабочего стола: панель прозрачная,
        // и на светлых обоях тёмный текст читается лучше светлого.
        SetBrush(GlassTextPrimaryKey, glassText.TextPrimary);
        SetBrush(GlassTextSecondaryKey, glassText.TextSecondary);
        SetBrush(GlassTextMutedKey, glassText.TextMuted);
        SetBrush(GlassTextAccentKey, glassText.AccentForeground);

        SetBrush(SelectionKey, selection);
        SetBrush(HoverKey, GlazePalette.WithAlpha(accent, HoverAlpha));
        SetBrush(PressedKey, GlazePalette.WithAlpha(accent, PressedAlpha));

        // Стандартные элементы (ползунок, переключатель, флажок, подсветка списков)
        // берут цвет из системных акцентных кистей: без них акцент менял слишком мало.
        // Заливки остаются насыщенными, а текст на них выбирается чёрным или белым.
        SetBrush(AccentFillKey, accent);
        SetBrush(HighlightAccentKey, accentForeground);
        SetBrush(BackgroundAccentKey, accent);
        SetBrush(SliderAccentKey, accent);
        SetBrush(ToggleAccentKey, accent);
        SetBrush(TextOnAccentPrimaryKey, GlazePalette.OnAccent(accent));
        SetBrush(TextOnAccentSecondaryKey, GlazePalette.WithAlpha(GlazePalette.OnAccent(accent), 0xE6));

        SetBrush(ListViewItemPointerOverKey, GlazePalette.WithAlpha(accent, 0x1F));
        SetBrush(ListViewItemPressedKey, GlazePalette.WithAlpha(accent, 0x33));
        SetBrush(ListViewItemSelectedKey, selection);
        SetBrush(ListViewItemSelectedPointerOverKey, selection);
        SetBrush(ListViewItemSelectedPressedKey, selection);
    }

    /// <summary>
    /// Подписи раскрытых панелей. Схема может отличаться от полосы: popover занимает
    /// другую часть экрана, и фон под ним бывает противоположным. Отдельные токены нужны,
    /// чтобы поправить читаемость панели, не трогая полосу и остальные окна.
    /// </summary>
    private static void SetBarText(FrameworkElement root, Color primary, Color secondary)
    {
        SetLocalBrush(root, "GlazeBarTextPrimaryBrush", primary);
        SetLocalBrush(root, "GlazeBarTextSecondaryBrush", secondary);
    }

    internal (Color Fill, Color Text, Color Border) GetTooltipColors(GlassBackdrop? screen)
    {
        var settings = _settings.GetSettings();
        var system = SystemAccessibilityProvider.GetInfo();
        if (AccessibilityResolver.Resolve(settings, system.HighContrast, system.AnimationsEnabled).HighContrast)
        {
            var background = ToColor(system.Palette.Background);
            var foreground = ToColor(system.Palette.Foreground);
            return (background, foreground, foreground);
        }

        var light = ThemeModeResolver.Resolve(settings.ThemeMode, SystemUsesLightTheme()) == ThemeMode.Light;
        var theme = CorePalette.Create(light, settings.BaseColorId, settings.AccentId, 0);
        var backdrop = settings.TransparencyEnabled ? screen : null;
        var opacity = !settings.TransparencyEnabled ? byte.MaxValue :
            Math.Max((byte)64, CorePalette.PanelGlassAlphaFor(settings.TopBarTransparency, settings.TopBarMatte));
        var (colors, alpha) = TooltipContrast.Resolve(theme, settings.BaseColorId, settings.AccentId, backdrop, opacity);
        return (ToColor(colors.Glass.WithAlpha(alpha)), ToColor(colors.TextPrimary),
            ToColor(OverviewContrast.Separator(colors.Glass, colors.TextPrimary)));
    }

    private static void SetBarTooltip(FrameworkElement root, Color fill, Color text)
    {
        SetLocalBrush(root, "GlazeBarTooltipFillBrush", fill);
        SetLocalBrush(root, "GlazeBarTooltipTextBrush", text);
        SetLocalBrush(root, "GlazeBarTooltipBorderBrush", ToColor(OverviewContrast.Separator(ToCore(fill), ToCore(text))));
    }

    internal sealed record ReadingMaterial(GlazeTheme Colors, byte Opacity);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, ReadingMaterial> ReadingMaterials = new();
    internal static ReadingMaterial? GetReadingMaterial(FrameworkElement root) => ReadingMaterials.TryGetValue(root, out var material) ? material : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, SolidColorBrush> PopupBackgrounds = new();

    private static (GlazeShell.Core.Theming.GlazeTheme Theme, byte Opacity) ResolvePanelPaint(
        GlazeShell.Core.Theming.GlazeTheme theme, byte alpha, double? luminance, GlassBackdrop? sample) =>
        sample?.Resolve(theme, alpha) ?? CorePalette.ResolveReadingSurface(theme, alpha, luminance, compactPopup: false);

    private static void SetPopupBackground(FrameworkElement panel, Color tint, byte alpha)
    {
        var brush = PopupBackgrounds.GetValue(panel, _ => new SolidColorBrush());
        brush.Color = GlazePalette.WithAlpha(tint, alpha);
        switch (panel)
        {
            case Microsoft.UI.Xaml.Controls.Border border when !ReferenceEquals(border.Background, brush): border.Background = brush; break;
            case Microsoft.UI.Xaml.Controls.Panel container when !ReferenceEquals(container.Background, brush): container.Background = brush; break;
        }
    }

    private static void SetLocalBrush(FrameworkElement root, string key, Color color)
    {
        if (root.Resources.TryGetValue(key, out var resource) && resource is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    // В отдельном окне Alt+Tab фон рисуется из обоев. Не берём цвета карточек
    // из общих ресурсов приложения: другое окно могло применить к ним тёмную тему.
    internal (Color Fill, Color Primary, Color Secondary, Color Border, Color Accent) GetDesktopStripColors(double? backgroundLuminance = null)
    {
        var settings = _settings.GetSettings();
        var system = SystemAccessibilityProvider.GetInfo();
        if (AccessibilityResolver.Resolve(settings, system.HighContrast, system.AnimationsEnabled).HighContrast)
        {
            var background = ToColor(system.Palette.Background);
            var foreground = ToColor(system.Palette.Foreground);
            return (background, foreground, foreground, foreground, ToColor(system.Palette.Highlight));
        }

        var light = ThemeModeResolver.Resolve(settings.ThemeMode, SystemUsesLightTheme()) == ThemeMode.Light;
        var coreTheme = CorePalette.Create(light, settings.BaseColorId, settings.AccentId, 0);
        var inset = CorePalette.ResolveInsetTheme(coreTheme, settings.BaseColorId, settings.AccentId, backgroundLuminance ?? DesktopWallpaper.Luminance);
        var colors = GlazePalette.FromCore(inset);
        return (GlazePalette.InsetSurface(inset), colors.TextPrimary, colors.TextSecondary, colors.Border, colors.AccentForeground);
    }

    internal Color ApplyDockContrast(FrameworkElement root, bool? lightBackdrop, GlassBackdrop? sample)
    {
        var settings = _settings.GetSettings();
        var system = SystemAccessibilityProvider.GetInfo();
        if (AccessibilityResolver.Resolve(settings, system.HighContrast, system.AnimationsEnabled).HighContrast)
        {
            var background = ToColor(system.Palette.Background);
            var foreground = ToColor(system.Palette.Foreground);
            var accent = ToColor(system.Palette.Highlight);
            var theme = GlazePalette.FromCore(CorePalette.Create(false, settings.BaseColorId, settings.AccentId, 0));
            root.RequestedTheme = ElementTheme.Default;
            SetDockResources(background, foreground, foreground, accent);
            ApplyLocalTheme(root, theme, background, true, foreground, foreground);
            return background;
        }

        var light = lightBackdrop ?? (ThemeModeResolver.Resolve(settings.ThemeMode, SystemUsesLightTheme()) == ThemeMode.Light);
        var core = CorePalette.Create(light, settings.BaseColorId, settings.AccentId, 0);
        var opacity = CorePalette.PanelGlassAlphaFor(settings.DockTransparency, settings.DockMatte);
        if (sample is { } behind && settings.TransparencyEnabled)
            core = behind.Resolve(core, opacity).Theme;
        var colors = DockContrast.Resolve(core);
        root.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
        var focus = colors.Focus;
        if (sample is { } dockBackdrop && settings.TransparencyEnabled)
        {
            var actual = dockBackdrop.Under(core.Glass.WithAlpha(opacity));
            focus = focus.EnsureContrastAgainst([actual.Average, actual.Dark, actual.Bright], 3, towardWhite: !light);
        }
        SetDockResources(ToColor(colors.TipFill), ToColor(colors.TipText), ToColor(colors.Separator), ToColor(focus));
        ApplyLocalTheme(root, GlazePalette.FromCore(core), ToColor(colors.TipFill), true);
        return ToColor(colors.Tint);

        void SetDockResources(Color fill, Color text, Color separator, Color focus)
        {
            SetLocalBrush(root, "GlazeDockTipFill", fill);
            SetLocalBrush(root, "GlazeDockTipText", text);
            SetLocalBrush(root, "GlazeDockSeparator", separator);
            SetLocalBrush(root, "GlazeDockIndicator", focus);
        }
    }

    private static GlazeColor ToCore(Color color) => new(color.R, color.G, color.B, color.A);

    private static Color ToColor(GlazeColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static void ApplyBarCardStates(FrameworkElement root, GlazeColor fill, GlazeColor text, GlazeColor accent,
        bool highContrast, GlazeColor pillSurface)
    {
        var selected = highContrast ? fill : OverviewContrast.ButtonState(fill, text, accent, 0.26);
        SetLocalBrush(root, "GlazeBarCardSelectedBrush", ToColor(selected));
        SetLocalBrush(root, "GlazeBarCardAccentBrush", ToColor(OverviewContrast.SelectionMarker(accent, fill, selected)));
        ApplyAction("Hover", 0.20);
        ApplyAction("Pressed", 0.32);

        void ApplyAction(string state, double strength)
        {
            var surface = highContrast ? pillSurface : OverviewContrast.ButtonState(pillSurface, text, accent, strength);
            var outline = OverviewContrast.SelectionMarker(highContrast ? text : accent, pillSurface, surface);
            SetLocalBrush(root, $"GlazeBarAction{state}Brush", ToColor(surface));
            SetLocalBrush(root, $"GlazeBarAction{state}OutlineBrush", ToColor(outline));
        }
    }

    private static void ApplyPanelGlassText(GlazeTheme glassText)
    {
        SetBrush(PanelTextPrimaryKey, glassText.TextPrimary);
        SetBrush(PanelTextSecondaryKey, glassText.TextSecondary);
        SetBrush(PanelTextMutedKey, glassText.TextMuted);
        SetBrush(PanelTextAccentKey, glassText.AccentForeground);
    }

    private sealed record LocalGlassText(SolidColorBrush Brush, int Role);
    private sealed record LocalBackground(SolidColorBrush Brush, int Role);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, LocalBackground> LocalCardBrushes = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, LocalGlassText> LocalGlassBrushes = new();

    private sealed record LocalTextState(GlazeTheme Theme, GlazeTheme Inset, Color Fill,
        bool IncludeStandardText, Color? OverrideColor, Color? OverrideSecondary);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, LocalTextState> LocalTextStates = new();

    /// <summary>
    /// Перекрашивает элементы окна в схему подписей, вычисленную при последнем
    /// <see cref="Apply"/>. Нужно спискам с шаблонами: их контейнеры создаются во время
    /// раскладки, уже после применения темы, и берут общие кисти. К этому моменту общие
    /// кисти могло перекрасить соседнее окно под свой фон, поэтому список получал цвет
    /// чужой поверхности. Повторный проход возвращает подписям схему своего окна.
    /// </summary>
    public static void RefreshLocalText(FrameworkElement root)
    {
        for (DependencyObject? element = root; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement ancestor && LocalTextStates.TryGetValue(ancestor, out var state))
            {
                ApplyLocalGlassText(root, state);
                return;
            }
        }
    }

    internal static void PrepareGlazeDialog(ContentDialog dialog, FrameworkElement anchor)
    {
        for (DependencyObject? element = anchor; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is not FrameworkElement parent || !LocalTextStates.TryGetValue(parent, out var state)) continue;

            var palette = state.Inset;
            var highContrast = state.OverrideColor.HasValue;
            var fill = highContrast ? state.Fill : palette.Surface;
            var ink = state.OverrideColor ?? GlazePalette.EnsureContrast(palette.TextPrimary, fill, fill, fill);
            var border = state.OverrideColor ?? ToColor(OverviewContrast.Separator(ToCore(fill), ToCore(ink)));
            var accent = palette.DefaultAccent;

            dialog.RequestedTheme = highContrast ? ElementTheme.Default : ResolveElementTheme(palette);
            dialog.CornerRadius = new CornerRadius(14);
            dialog.Resources["OverlayCornerRadius"] = dialog.CornerRadius;
            dialog.Resources["ContentDialogBorderBrush"] = new SolidColorBrush(border);
            dialog.Resources["ContentDialogForeground"] = new SolidColorBrush(ink);
            dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(highContrast ? fill : palette.Elevated);
            if (!highContrast)
            {
                dialog.Resources["ContentDialogSmokeFill"] = new SolidColorBrush(Color.FromArgb(0x38, 0x10, 0x13, 0x20));
                var hover = GlazePalette.Mix(accent, ink, 0.10);
                var pressed = GlazePalette.Mix(accent, ink, 0.18);
                foreach (var (suffix, color) in new[] { ("", accent), ("PointerOver", hover), ("Pressed", pressed) })
                {
                    dialog.Resources["AccentButtonBackground" + suffix] = new SolidColorBrush(color);
                    dialog.Resources["AccentButtonForeground" + suffix] = new SolidColorBrush(GlazePalette.OnAccent(color));
                }
            }

            var dialogState = state with { Theme = palette, Fill = fill, IncludeStandardText = true };
            SurfaceControlPalette.Apply(dialog, palette, palette, fill, state.OverrideColor, state.OverrideSecondary);
            dialog.BorderBrush = (SolidColorBrush)dialog.Resources["ContentDialogBorderBrush"];
            if (dialog.Content is FrameworkElement content) ApplyLocalGlassText(content, dialogState);
            dialog.Opened += (_, _) => ApplyLocalGlassText(dialog, dialogState);
            return;
        }
    }

    internal static void ApplyTransientTheme(FrameworkElement anchor)
    {
        if (anchor.XamlRoot is not { } xamlRoot) return;
        for (DependencyObject? element = anchor; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is not FrameworkElement parent || !LocalTextStates.TryGetValue(parent, out var state)) continue;
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (popup.Child is not FrameworkElement child) continue;
                child.RequestedTheme = state.OverrideColor.HasValue ? ElementTheme.Default : ResolveElementTheme(state.Inset);
                SurfaceControlPalette.Apply(child, state.Inset, state.Inset, state.Fill, state.OverrideColor, state.OverrideSecondary);
                ApplyLocalGlassText(child, state with { Theme = state.Inset, IncludeStandardText = true });
            }
            return;
        }
    }

    private static ElementTheme ResolveElementTheme(GlazeTheme theme) =>
        GlazePalette.OnAccent(theme.Glass) == Microsoft.UI.Colors.Black ? ElementTheme.Light : ElementTheme.Dark;

    private static void ApplyLocalTheme(FrameworkElement root, GlazeTheme theme, Color fill,
        bool includeStandardText, Color? overrideColor = null, Color? overrideSecondary = null,
        GlazeTheme? insetTheme = null)
    {
        var state = new LocalTextState(theme, insetTheme ?? theme, fill, includeStandardText, overrideColor, overrideSecondary);
        LocalTextStates.AddOrUpdate(root, state);
        if (includeStandardText)
        {
            SurfaceControlPalette.Apply(root, state.Theme, state.Inset, fill, overrideColor, overrideSecondary);
            ApplyPopoverResources(root, state);
        }
        ApplyLocalGlassText(root, state);
    }

    private static readonly string[] LocalForegroundKeys =
    [
        GlassTextPrimaryKey, GlassTextSecondaryKey, GlassTextMutedKey, GlassTextAccentKey,
        PanelTextPrimaryKey, PanelTextSecondaryKey, PanelTextMutedKey, PanelTextAccentKey,
        PanelCardTextPrimaryKey, PanelCardTextSecondaryKey, PanelCardTextPrimaryKey, PanelCardTextSecondaryKey,
        TextPrimaryKey, TextSecondaryKey, TextMutedKey, AccentKey
    ];

    private static void ApplyLocalGlassText(DependencyObject element, LocalTextState state)
    {
        var foreground = element switch
        {
            Microsoft.UI.Xaml.Controls.Control control => control.Foreground,
            Microsoft.UI.Xaml.Controls.TextBlock text => text.Foreground,
            Microsoft.UI.Xaml.Controls.IconElement icon => icon.Foreground,
            // Лампочка громкости и другие значки-контуры рисуются Path: у фигур цвет
            // задаёт обводка, и без неё они оставались бы цветом чужого окна.
            Microsoft.UI.Xaml.Shapes.Shape shape => shape.Stroke,
            _ => null
        };
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var index = foreground is null ? -1 : Array.FindIndex(LocalForegroundKeys, 0,
            state.IncludeStandardText ? LocalForegroundKeys.Length : 12, key => ReferenceEquals(foreground, resources[key]));
        if (index < 0 && state.IncludeStandardText && element is Microsoft.UI.Xaml.Controls.TextBlock or Microsoft.UI.Xaml.Controls.IconElement)
        {
            var property = element is Microsoft.UI.Xaml.Controls.TextBlock
                ? Microsoft.UI.Xaml.Controls.TextBlock.ForegroundProperty : Microsoft.UI.Xaml.Controls.IconElement.ForegroundProperty;
            if (element.ReadLocalValue(property) == DependencyProperty.UnsetValue && foreground is not null) index = 0;
        }
        if (state.IncludeStandardText)
        {
            ApplyLocalBackground(element, state, resources);
            if (element is Microsoft.UI.Xaml.Controls.Control nativeControl)
                SurfaceControlPalette.Apply(nativeControl, state.Theme, state.Inset, state.Fill, state.OverrideColor, state.OverrideSecondary);
        }
        if (index >= 0 || LocalGlassBrushes.TryGetValue(element, out _))
        {
            var local = LocalGlassBrushes.GetValue(element, _ => new LocalGlassText(new SolidColorBrush(), index));
            var brush = local.Brush;
            var theme = local.Role is >= 8 and < 12 ? state.Inset : state.Theme;
            brush.Color = (local.Role % 4 is 1 or 2 ? state.OverrideSecondary ?? state.OverrideColor : state.OverrideColor) ?? ((local.Role % 4) switch
            {
                1 => theme.TextSecondary,
                2 => theme.TextMuted,
                3 => theme.AccentForeground,
                _ => theme.TextPrimary
            });
            switch (element)
            {
                case Microsoft.UI.Xaml.Controls.Control control when !ReferenceEquals(control.Foreground, brush): control.Foreground = brush; break;
                case Microsoft.UI.Xaml.Controls.TextBlock text when !ReferenceEquals(text.Foreground, brush): text.Foreground = brush; break;
                case Microsoft.UI.Xaml.Controls.IconElement icon when !ReferenceEquals(icon.Foreground, brush): icon.Foreground = brush; break;
                case Microsoft.UI.Xaml.Shapes.Shape shape when !ReferenceEquals(shape.Stroke, brush): shape.Stroke = brush; break;
            }
        }
        if (element is IconElement) return;
        if (element is Microsoft.UI.Xaml.Controls.TextBox textBox)
        {
            var theme = LocalGlassBrushes.TryGetValue(element, out var local) && local.Role is >= 8 and < 12
                ? state.Inset : state.Theme;
            var primary = GetTextBoxBrush(textBox, "TextControlForeground", state.OverrideColor ?? theme.TextPrimary);
            var secondary = GetTextBoxBrush(textBox, "TextControlPlaceholderForeground", state.OverrideSecondary ?? state.OverrideColor ?? theme.TextSecondary);
            textBox.Foreground = primary;
            textBox.PlaceholderForeground = secondary;
            SurfaceControlPalette.ApplyTextInputForeground(textBox, primary, secondary);
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is FrameworkElement nested && LocalTextStates.TryGetValue(nested, out var nestedState))
                ApplyLocalGlassText(nested, nestedState);
            else
                ApplyLocalGlassText(child, state);
        }
    }

    internal static void ApplyPopoverChildPalette(FrameworkElement panel, FrameworkElement child)
    {
        if (LocalTextStates.TryGetValue(panel, out var state)) ApplyPopoverResources(child, state);
    }

    private static void ApplyPopoverResources(FrameworkElement scope, LocalTextState state)
    {
        if (!scope.Resources.ContainsKey("GlazePopoverPrimary")) return;
        var primary = state.OverrideColor ?? state.Theme.TextPrimary;
        var secondary = state.OverrideSecondary ?? state.OverrideColor ?? state.Theme.TextSecondary;
        var accent = state.OverrideColor ?? state.Theme.AccentForeground;
        SetLocalBrush(scope, "GlazePopoverPrimary", primary);
        SetLocalBrush(scope, "GlazePopoverSecondary", secondary);
        SetLocalBrush(scope, "GlazePopoverAccent", accent);
        SetLocalBrush(scope, "GlazePopoverCard", state.Fill);
        SetLocalBrush(scope, "GlazePopoverElevated", state.OverrideColor.HasValue ? state.Fill : state.Inset.Elevated);
        SetLocalBrush(scope, "GlazePopoverBorder", state.OverrideColor ??
            ToColor(OverviewContrast.Separator(ToCore(state.Fill), ToCore(secondary))));
        SetLocalBrush(scope, "GlazePopoverSelected", state.OverrideColor.HasValue
            ? state.Fill : ToColor(OverviewContrast.ButtonState(ToCore(state.Fill), ToCore(secondary), ToCore(accent), 0.22)));
        SetLocalBrush(scope, "GlazePopoverTrack", state.OverrideColor ?? GlazePalette.WithAlpha(secondary, 0xB0));

        if (scope.Resources.ContainsKey("GlazePopoverActionHover"))
        {
            var fill = ToCore(state.Fill);
            var ink = ToCore(primary);
            var accentColor = ToCore(accent);
            var highContrast = state.OverrideColor.HasValue;
            Color ActionColor(GlazeColor surface, double amount) => highContrast
                ? state.Fill : ToColor(OverviewContrast.ButtonState(surface, ink, accentColor, amount));
            SetLocalBrush(scope, "GlazePopoverElevated", ActionColor(ToCore(state.Inset.Elevated), 0));
            SetLocalBrush(scope, "GlazePopoverSelected", ActionColor(fill, 0.26));
            SetLocalBrush(scope, "GlazePopoverActionHover", ActionColor(fill, 0.16));
            SetLocalBrush(scope, "GlazePopoverActionPressed", ActionColor(fill, 0.32));
            var toggleFill = highContrast ? primary : ToColor(OverviewContrast.Outline(accentColor, fill));
            var toggleKnob = highContrast ? state.Fill : GlazePalette.OnAccent(toggleFill);
            foreach (var suffix in new[] { "", "PointerOver", "Pressed" })
            {
                SetLocalBrush(scope, "ToggleSwitchFillOn" + suffix, toggleFill);
                SetLocalBrush(scope, "ToggleSwitchKnobFillOn" + suffix, toggleKnob);
            }
        }
    }

    private static readonly string[] LocalBackgroundKeys = [PanelCardKey, ElevatedKey, SurfaceKey, SelectionKey];

    private static void ApplyLocalBackground(DependencyObject element, LocalTextState state, ResourceDictionary resources)
    {
        var current = element switch
        {
            Microsoft.UI.Xaml.Controls.Border border => border.Background,
            Microsoft.UI.Xaml.Controls.Panel panel => panel.Background,
            Microsoft.UI.Xaml.Controls.Control control => control.Background,
            _ => null
        };
        if (!LocalCardBrushes.TryGetValue(element, out var local))
        {
            var role = current is null ? -1 : Array.FindIndex(LocalBackgroundKeys, key => ReferenceEquals(current, resources[key]));
            if (role < 0) return;
            local = LocalCardBrushes.GetValue(element, _ => new LocalBackground(new SolidColorBrush(), role));
        }
        local.Brush.Color = state.OverrideColor.HasValue ? state.Fill : local.Role switch
        {
            1 => state.Inset.Elevated,
            2 => state.Inset.Surface,
            3 => GlazePalette.Mix(state.Fill, state.Inset.DefaultAccent, 0.15),
            _ => state.Fill,
        };
        if (ReferenceEquals(current, local.Brush)) return;
        switch (element)
        {
            case Microsoft.UI.Xaml.Controls.Border border: border.Background = local.Brush; break;
            case Microsoft.UI.Xaml.Controls.Panel panel: panel.Background = local.Brush; break;
            case Microsoft.UI.Xaml.Controls.Control control: control.Background = local.Brush; break;
        }
    }

    private static SolidColorBrush GetTextBoxBrush(Microsoft.UI.Xaml.Controls.TextBox box, string key, Color color)
    {
        var brush = box.Resources.TryGetValue(key, out var value) && value is SolidColorBrush existing
            ? existing : new SolidColorBrush();
        brush.Color = color;
        return brush;
    }

    /// <summary>
    /// Перекрашивает токены в системные цвета темы высокой контрастности. Стекло становится
    /// непрозрачным фоном, приглушённый текст — системным «серым», а акцент — системным
    /// выделением.
    /// </summary>
    private static void ApplyHighContrast(SystemAccessibilityPalette palette)
    {
        var background = ToColor(palette.Background);
        var foreground = ToColor(palette.Foreground);
        var highlight = ToColor(palette.Highlight);
        var surface = ToColor(palette.Surface);
        var surfaceText = ToColor(palette.SurfaceText);
        var muted = ToColor(palette.Muted);
        var selection = GlazePalette.WithAlpha(highlight, ContrastSelectionAlpha);

        SetBrush(BackgroundKey, background);
        SetBrush(SurfaceKey, surface);
        SetBrush(ElevatedKey, surface);
        SetBrush(BorderKey, foreground);
        SetOverlayGlass(background, background);
        SetBrush(TopBarGlassKey, background);
        SetBrush(DockGlassKey, background);
        SetBrush(StartMenuGlassKey, background);
        SetBrush(PillKey, surface);
        SetBrush(BlackKey, Color.FromArgb(0xFF, 0x00, 0x00, 0x00));
        SetBrush(WhiteKey, Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        SetBrush(TextPrimaryKey, foreground);
        SetBrush(TextSecondaryKey, surfaceText);
        SetBrush(TextMutedKey, muted);
        SetBrush(AccentKey, highlight);

        // В высокой контрастности стекло непрозрачное, поэтому подписи на нём совпадают
        // с системными цветами обычных поверхностей.
        SetBrush(GlassTextPrimaryKey, foreground);
        SetBrush(GlassTextSecondaryKey, surfaceText);
        SetBrush(GlassTextMutedKey, muted);
        SetBrush(GlassTextAccentKey, highlight);
        SetBrush(PanelTextPrimaryKey, foreground);
        SetBrush(PanelTextSecondaryKey, surfaceText);
        SetBrush(PanelTextMutedKey, muted);
        SetBrush(PanelTextAccentKey, highlight);
        SetBrush(PanelCardKey, surface);
        SetBrush(PanelCardTextPrimaryKey, foreground);
        SetBrush(PanelCardTextSecondaryKey, surfaceText);
        SetBrush(SelectionKey, selection);
        SetBrush(HoverKey, selection);
        SetBrush(PressedKey, GlazePalette.WithAlpha(highlight, ContrastSelectionAlpha));
        SetBrush(TextOnAccentPrimaryKey, ToColor(palette.HighlightText));
        SetBrush(TextOnAccentSecondaryKey, ToColor(palette.HighlightText));

        SetBrush(ListViewItemPointerOverKey, surface);
        SetBrush(ListViewItemPressedKey, surface);
        SetBrush(ListViewItemSelectedKey, selection);
        SetBrush(ListViewItemSelectedPointerOverKey, selection);
        SetBrush(ListViewItemSelectedPressedKey, selection);
    }

    /// <summary>
    /// Настраивает встроенный фокус-ринг WinUI: прозрачная заливка и акцентная обводка.
    /// Это и есть требуемый DESIGN §7 ринг — 2 px акцентом с отступом.
    /// </summary>
    private static void ApplyFocusVisual(Color accent)
    {
        SetBrush(FocusPrimaryKey, Color.FromArgb(0, 0, 0, 0));
        SetBrush(FocusSecondaryKey, accent);
    }

    /// <summary>
    /// Брендовый градиент собирается из акцента: первый стоп — сам акцент, второй — его
    /// осветлённый оттенок. В контрастном режиме оба стопа равны системному выделению:
    /// плавные переходы между оттенками читаются плохо.
    /// </summary>
    private static void ApplyBrandGradient(Color start, Color end)
    {
        if (Microsoft.UI.Xaml.Application.Current is not { } app
            || !app.Resources.TryGetValue(BrandGradientKey, out var resource)
            || resource is not LinearGradientBrush gradient)
        {
            return;
        }

        var index = 0;

        foreach (var stop in gradient.GradientStops)
        {
            stop.Color = index++ == 0 ? start : end;
        }
    }

    private static Color ToColor(SystemColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static void SetBrush(string key, Color color)
    {
        if (Microsoft.UI.Xaml.Application.Current is { } app
            && app.Resources.TryGetValue(key, out var resource)
            && resource is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    /// <summary>
    /// Перекрашивает оба стопа градиента всплывающих панелей: верхний совпадает с полосой,
    /// нижний задаёт плотность самой панели. Фиксированная высота перехода делает стык
    /// мягким при любой разнице прозрачностей.
    /// </summary>
    private static void SetOverlayGlass(Color top, Color bottom)
    {
        if (Microsoft.UI.Xaml.Application.Current is not { } app
            || !app.Resources.TryGetValue(GlassKey, out var resource)
            || resource is not LinearGradientBrush brush
            || brush.GradientStops.Count < 2)
        {
            return;
        }

        brush.StartPoint = new global::Windows.Foundation.Point(0.5, 0);
        brush.EndPoint = new global::Windows.Foundation.Point(0.5, OverlayFadeHeight);
        brush.GradientStops[0].Color = top;
        brush.GradientStops[1].Color = bottom;
    }
}
