using System.Numerics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Shell;

using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow : Window
{
    private const int WidthDips = 370;
    private const int RunningWidthDips = 300;
    private const int HeightDips = 380;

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
    private readonly ShelfResizeSurface _resizeSurface;
    private CompositionRoundedRectangleGeometry? _previewClip;
    private CompositionRoundedRectangleGeometry? _windowSurfaceClip;
    private bool _closed;
    private bool _presented;
    private GlazeShell.Core.Theming.GlassBackdrop? _backdropSample;
    private int _preparedWidth = 1;
    private int _preparedHeight = 1;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private long _shownAtTick;
    private bool _receivedInputFocus;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dismissTimer;
    private PanelBackdrop? _backdrop;
    private (int Transparency, global::Windows.UI.Color Tint) _backdropKey;
    private readonly AnchoredPanelState _anchor = new();
    private SwitcherExcludedWindow? _switcherExclusion;
    private bool _hiddenForSwitcher;
    private Task? _preparation;
    private nint _returnFocus;

    /// <summary>Панель сейчас на экране: по этому признаку плашки встают ниже неё.</summary>
    public bool IsPresented => _presented;

    internal bool IsOpenOrOpening => _anchor.WantsOpen;

    private QuickAccessWindow(ThemeApplicator themes)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        InitializeComponent();
        InitializeShelfZoom();
        Root.SizeChanged += (_, _) => UpdateWindowSurfaceClip();
        _resizeSurface = new ShelfResizeSurface(this, Root, keepWindowShape: true, settled: RefreshShelfClientGlass);
        _adaptiveHeight = new AdaptivePopupHeight(this, AdaptiveContent, Root.Padding, () => _themes.ReduceMotion,
            resize: ResizeShelfWindow);
        Feedback.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => UpdateShelfFeedback());
        AppWindow.IsShownInSwitchers = false;
        Activated += (_, args) =>
        {
            KeepShelfOutOfSwitchers();
            if (_presented && !_hiddenForSwitcher && args.WindowActivationState != WindowActivationState.Deactivated)
            {
                _receivedInputFocus = true;
                RefreshShelfClientGlass();
            }
        };
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange && IsDetached && !_previewOnly && !IsResizingPreview) RepositionFloatingShelf();
        };

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _backdrop = CreateShelfBackdrop();
        SystemBackdrop = _backdrop;
        _backdropKey = _themes.GetTopBarMaterialKey();

        // Схема подписей читается по фону под панелью, а он известен только после показа
        // и раскладки: до этого ActualWidth ещё нулевой.
        Root.Loaded += (_, _) => ApplyShelfPalette();

        // Панель забирает фокус при показе, поэтому любой клик вне её — по рабочему столу,
        // верхней панели или приложению — уводит фокус. Таймер замечает это и закрывает
        // панель: надёжнее, чем событие Deactivated, которое не всегда доставляется.
        _dismissTimer = DispatcherQueue.CreateTimer();
        _dismissTimer.Interval = TimeSpan.FromMilliseconds(120);
        _dismissTimer.Tick += (_, _) => DismissIfDeactivated();

        Closed += (_, _) =>
        {
            StopShelfPreview();
            ReleaseAllWebsiteTabs();
            _closed = true;
            _dismissTimer?.Stop();
            _switcherExclusion?.Dispose();
            _resizeSurface.Dispose();
            _backdrop?.Dispose();
        };
    }

    internal void SetSwitcherOverlayVisible(bool visible)
    {
        if (_closed || visible == _hiddenForSwitcher) return;
        _hiddenForSwitcher = visible;
        if (!_presented) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (visible)
        {
            EndShelfDrag(commitResize: false);
            ShelfAudioFlyout.Hide();
            OverlayWindow.HideWithoutActivation(hwnd);
            SetFullScreen(false, returnFocus: false);
        }
        else if (IsOpenOrOpening)
        {
            KeepShelfOutOfSwitchers();
            ShowShelfSurface(hwnd);
            _receivedInputFocus = OverlayWindow.IsActiveWindow(hwnd);
            _shownAtTick = Environment.TickCount64;
        }
    }

    private void ShowShelfSurface(nint hwnd)
    {
        AppWindow.Show(false);
        OverlayWindow.ShowWithoutActivation(hwnd);
        RefreshShelfClientGlass();
    }

    private void KeepShelfOutOfSwitchers()
    {
        if (_closed) return;
        if (AppWindow.IsShownInSwitchers) AppWindow.IsShownInSwitchers = false;
        OverlayWindow.EnsureToolWindowIsHiddenFromSwitchers(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void UpdateWindowSurfaceClip()
    {
        if (Root.ActualWidth <= 0 || Root.ActualHeight <= 0) return;
        if (_windowSurfaceClip is null)
        {
            var visual = ElementCompositionPreview.GetElementVisual(Root);
            _windowSurfaceClip = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(_windowSurfaceClip);
        }

        var width = (float)Root.ActualWidth;
        var height = (float)Root.ActualHeight;
        _windowSurfaceClip.Size = new Vector2(width, height);
        _windowSurfaceClip.CornerRadius = new Vector2(Math.Min(IsFullScreen ? 0 : _previewOnly ? 22 : 18, Math.Min(width, height) / 2));
    }

    private void OnPreviewHostSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid viewport || args.NewSize.Width <= 0 || args.NewSize.Height <= 0)
            return;

        if (_previewClip is null)
        {
            // Clip the composed content, including WebView2, not just the border background.
            var visual = ElementCompositionPreview.GetElementVisual(viewport);
            _previewClip = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(_previewClip);
        }

        var width = (float)args.NewSize.Width;
        var height = (float)args.NewSize.Height;
        if (IsWebsitePreview && !IsFullScreen && !IsResizingPreview && args.PreviousSize.Width != args.NewSize.Width)
        {
            var fittedHeight = ShelfPreviewSize.WebHeight(width);
            if (Math.Abs(viewport.Height - fittedHeight) > 0.25)
            {
                viewport.Height = fittedHeight;
                _adaptiveHeight.RequestMeasure();
            }
        }
        var inner = (float)(PreviewFrame.CornerRadius.TopLeft - PreviewFrame.BorderThickness.Left - PreviewFrame.Padding.Left);
        var radius = Math.Clamp(inner, 0, MathF.Min(width, height) * 0.5f);
        _previewClip.Size = new Vector2(width, height);
        _previewClip.CornerRadius = new Vector2(radius);
        UpdateSnapshotZoom();
    }

    /// <summary>Пересоздаёт Acrylic-фон при смене прозрачности или темы.</summary>
    public void RefreshBackdrop()
    {
        if (_closed)
        {
            return;
        }

        var key = _themes.GetTopBarMaterialKey();
        if (_backdropKey == key)
        {
            ApplyShelfPalette();
            return;
        }
        _backdropKey = key;

        if (key.Transparency < 0) ApplyShelfPalette();
        _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.TopBar, materialChanged: () =>
        {
            _ = DispatcherQueue.TryEnqueue(ApplyShelfPalette);
        }, bindClientBrushFirst: true);
        ApplyShelfPalette();
    }

    private void ReplaceShelfBackdrop(nint refreshFrame = 0)
    {
        var previous = _backdrop;
        SystemBackdrop = null;
        previous?.Dispose();
        if (refreshFrame != 0)
        {
            OverlayWindow.MakeTopMostToolWindow(refreshFrame, useRedirectionBitmap: true);
            KeepShelfOutOfSwitchers();
        }
        _backdrop = CreateShelfBackdrop();
        SystemBackdrop = _backdrop;
    }

    private PanelBackdrop? CreateShelfBackdrop() =>
        _themes.CreatePanelBackdrop(PanelSurface.TopBar, materialChanged: () =>
        {
            _ = DispatcherQueue.TryEnqueue(ApplyShelfPalette);
        }, bindClientBrushFirst: true) as PanelBackdrop;

    private void ApplyShelfPalette()
    {
        if (!_closed)
            _themes.ApplyFromSettings(Root, Root, PanelSurface.Popup, _backdropSample,
                popupGlassAvailable: _backdrop is { HasGlass: true });
    }

    private void RefreshShelfClientGlass()
    {
        if (!_closed && _presented && !_hiddenForSwitcher) _backdrop?.RefreshClientGlass();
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
        _switcherExclusion = SwitcherExcludedWindow.TryAttach(hwnd);
        KeepShelfOutOfSwitchers();
        OverlayWindow.UseSquareCorners(hwnd);
        OverlayWindow.SetNonActivating(hwnd, true);

        _preparedWidth = Math.Max(1, (int)Math.Round(WidthDips * scale));
        _preparedHeight = Math.Max(1, (int)Math.Round(HeightDips * scale));

        AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, _preparedWidth, _preparedHeight));
        AppWindow.Show(false);
        OverlayWindow.ShowWithoutActivation(hwnd);

        // Пауза нужна, чтобы контроллер Acrylic успел подключиться к цели: подключение
        // асинхронное, и без ожидания первый кадр на экране будет уже без стекла.
        await Task.Delay(PreloadMilliseconds);
        if (_closed || _backdrop is not { UsesClientGlass: true }) return;

        // The first WinUI surface can retain an opaque redirection buffer even when DWM reports
        // success. Reconnect once after the HWND has rendered, before moving it onto the screen.
        ReplaceShelfBackdrop(hwnd);
        await Task.Delay(150);
    }

    /// <summary>Закрывает панель: окно уезжает за экран и остаётся готовым к следующему показу.</summary>
    public void ClosePanel(bool immediate = false, bool restorePreviousFocus = true)
    {
        if (_closed) return;
        EndShelfDrag(commitResize: false);
        StopShelfPreview();
        _viewVersion++;
        _adaptiveHeight.Stop();
        var version = _anchor.BeginClose();
        if (version is null && (!immediate || !_presented)) return;

        _dismissTimer?.Stop();
        if (!_presented)
        {
            return;
        }

        Root.IsHitTestVisible = false;
        TopBarPopupMotion.Hide(Root, immediate || IsFullScreen || _hiddenForSwitcher || _themes.ReduceMotion, () =>
        {
            if (_closed || _anchor.WantsOpen ||
                (version is { } stamp && !_anchor.IsCurrent(stamp))) return;

            _presented = false;
            SetFullScreen(false, returnFocus: false);
            _resizeSurface.Reset();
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
        if (_closed || IsFullScreen || IsDetached || (deltaPx == 0 && deltaX == 0) || !_presented)
        {
            return;
        }

        var bounds = AppWindow.Position;
        if (IsResizingPreview)
            _dragWindowOrigin = new PointInt32(_dragWindowOrigin.X + deltaX, _dragWindowOrigin.Y + deltaPx);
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
        if (_hiddenForSwitcher || (IsPinned && !IsFullScreen) || OverlayWindow.IsLeftButtonDown() || OverlayWindow.IsRightButtonDown() ||
            Environment.TickCount64 - _shownAtTick <= 800)
        {
            return;
        }

        // Фокус у самой панели или в своём процессе — панель остаётся открытой.
        if (!OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId))
        {
            return;
        }

        var panelHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == panelHwnd)
        {
            _receivedInputFocus = true;
            return;
        }
        if (processId == _ownProcessId) return;

        if (IsFullScreen) SetFullScreen(false, returnFocus: false);
        else if (_receivedInputFocus) ClosePanel();
    }

    /// <summary>Показывает панель под индикатором Bluetooth.</summary>
    public async Task ShowNearIconAsync(int iconX, int popupTop, int screenLeft, int screenWidth, double scale)
    {
        if (screenWidth <= 0 || _closed || _anchor.BeginOpen() is not { } version)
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

        var width = Math.Clamp((int)Math.Round(ShelfWidthDips * scale), 1, screenWidth);
        var margin = Math.Min((int)Math.Round(8 * scale), (screenWidth - width) / 2);
        var x = Math.Clamp(iconX - (width / 2), screenLeft + margin, screenLeft + screenWidth - width - margin);
        _previewScale = scale;

        var height = _adaptiveHeight.InitialHeight(width, x, popupTop, scale);
        var position = ResolveShelfPosition(x, popupTop, width, height);
        if (!_presented && _themes.TransparencyEnabled && !_themes.HighContrast)
            _backdropSample = GlazeShell.Windows.SystemStatus.ScreenLuminance.Sample(position.X, position.Y, width, height);
        PopupAnchorX = x;
        ResizeShelfWindow(new RectInt32(position.X, position.Y, width, height));
        _preparedWidth = Math.Max(1, width);
        _preparedHeight = Math.Max(1, height);
        Root.IsHitTestVisible = true;
        _presented = true;
        _adaptiveHeight.Start();
        ShelfPlacementChanged?.Invoke();
        _shownAtTick = Environment.TickCount64;
        _receivedInputFocus = false;
        if (_hiddenForSwitcher) OverlayWindow.HideWithoutActivation(hwnd);
        else
        {
            OverlayWindow.SetNonActivating(hwnd, false);
            ShowShelfSurface(hwnd);
            Activate();
            _ = OverlayWindow.ActivateForInput(hwnd);
            _receivedInputFocus |= OverlayWindow.IsActiveWindow(hwnd);
        }
        TopBarPopupMotion.Show(Root, _themes.ReduceMotion);
        _dismissTimer?.Start();
        ApplyShelfPalette();

    }
}
