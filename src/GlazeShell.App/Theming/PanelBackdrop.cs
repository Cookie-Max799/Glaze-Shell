using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using GlazeShell.Windows.WindowManagement;
using Windows.UI;

namespace GlazeShell.App.Theming;

/// <remarks>
/// Окно панели имеет региональную маску (<see cref="GlazeShell.Windows.WindowManagement.OverlayWindow"/>),
/// и Acrylic рисуется только внутри неё — поэтому backdrop не закрашивает полэкрана под
/// раскрытым popover.
/// </remarks>
public sealed class PanelBackdrop : SystemBackdrop, IDisposable
{
    private nint _hwnd;
    private bool _transparentClient;
    private TransparentPanelClient? _clientGlass;
    private ICompositionSupportsSystemBackdrop? _nativeTarget;
    private global::Windows.UI.Composition.Compositor? _nativeCompositor;
    private global::Windows.UI.Composition.CompositionColorBrush? _nativeBrush;
    private Color _tint;
    private double _tintOpacity;
    private readonly bool _bindClientBrushFirst;
    private readonly Action<SystemBackdropState>? _reportState;
    private SystemBackdropState? _lastState;
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;

    /// <param name="tint">Цвет тонирования — цвет стекла действующей темы.</param>
    /// <param name="tintOpacity">
    /// Непрозрачность тонирования (0–1). 1 — панель плотная, 0 — только размытие.
    /// </param>
    public PanelBackdrop(Color tint, double tintOpacity, Action<SystemBackdropState>? reportState = null,
        bool bindClientBrushFirst = false)
    {
        _tint = tint;
        _tintOpacity = Math.Clamp(tintOpacity, 0, 1);
        _reportState = reportState;
        _bindClientBrushFirst = bindClientBrushFirst;
    }

    internal bool HasGlass => _lastState == SystemBackdropState.Active || _transparentClient || _clientGlass is not null;

    internal bool UsesClientGlass => _clientGlass is not null;

    internal void RefreshClientGlass() => _ = _clientGlass?.Refresh();

    private Color FallbackTint => _transparentClient ? Microsoft.UI.Colors.Transparent : _tint;

    private void SetTransparentClient(bool enabled)
    {
        if (enabled == _transparentClient) return;
        _transparentClient = OverlayWindow.SetTransparentClient(_hwnd, enabled) && enabled;
    }

    internal void UpdateTint(Color tint)
    {
        if (_tint == tint) return;
        _tint = tint;
        if (_controller is not { } controller) return;
        try
        {
            controller.TintColor = tint;
            controller.FallbackColor = FallbackTint;
        }
        catch (System.Runtime.InteropServices.COMException exception)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.PanelBackdrop: could not update the acrylic color: {exception.Message}");
        }
    }

    internal void UpdateMaterial(Color tint, double opacity)
    {
        UpdateTint(tint);
        opacity = Math.Clamp(opacity, 0, 1);
        if (_tintOpacity == opacity) return;
        _tintOpacity = opacity;
        if (_controller is not { } controller) return;
        try { controller.LuminosityOpacity = (float)(opacity * 0.12); }
        catch (System.Runtime.InteropServices.COMException exception)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.PanelBackdrop: could not update the acrylic opacity: {exception.Message}");
        }
    }

    /// <summary>Поддерживает ли система Acrylic за окном.</summary>
    public static bool IsSupported()
    {
        try
        {
            return DesktopAcrylicController.IsSupported();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Освобождает системный контроллер, если окно закрылось без отключения цели.</summary>
    public void Dispose()
    {
        if (_nativeTarget is { } target) target.SystemBackdrop = null;
        _nativeTarget = null;
        _nativeBrush?.Dispose();
        _nativeBrush = null;
        _nativeCompositor?.Dispose();
        _nativeCompositor = null;
        _clientGlass?.Dispose();
        _clientGlass = null;
        var controller = _controller;
        _controller = null;
        _configuration = null;
        _lastState = null;
        SetTransparentClient(false);
        _hwnd = 0;
        if (controller is not null)
        {
            try
            {
                controller.StateChanged -= OnMaterialStateChanged;
                controller.RemoveAllSystemBackdropTargets();
            }
            finally
            {
                controller.Dispose();
            }
        }
    }

    protected override void OnTargetConnected(
        ICompositionSupportsSystemBackdrop connectedTarget,
        XamlRoot xamlRoot)
    {
        try
        {
            if (!_bindClientBrushFirst) base.OnTargetConnected(connectedTarget, xamlRoot);
            var environment = xamlRoot.ContentIslandEnvironment;
            if (environment is not null)
            {
                _hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
                if (Environment.OSVersion.Version.Build == 26300 && TransparencyAllowed() &&
                    (_bindClientBrushFirst || !WindowsCompositionQueue.OwnsCurrentThread) &&
                    TransparentPanelClient.TryAttach(_hwnd) is { } client)
                {
                    try
                    {
                        if (_bindClientBrushFirst) WindowsCompositionQueue.EnsureOnCurrentThread();
                        _nativeCompositor = new global::Windows.UI.Composition.Compositor();
                        _nativeBrush = _nativeCompositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
                        connectedTarget.SystemBackdrop = _nativeBrush;
                        if (_bindClientBrushFirst) base.OnTargetConnected(connectedTarget, xamlRoot);
                        _nativeTarget = connectedTarget;
                        _clientGlass = client;
                        _reportState?.Invoke(SystemBackdropState.Active);
                        return;
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                    {
                        System.Diagnostics.Trace.WriteLine($"Transparent client unavailable: {exception.Message}");
                        connectedTarget.SystemBackdrop = null;
                        _nativeBrush?.Dispose();
                        _nativeBrush = null;
                        _nativeCompositor?.Dispose();
                        _nativeCompositor = null;
                        client.Dispose();
                    }
                }
                OverlayWindow.EnableHostBackdrop(_hwnd);
            }

            if (_bindClientBrushFirst) base.OnTargetConnected(connectedTarget, xamlRoot);
            _configuration = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = ReadRootTheme(xamlRoot)
            };

            _controller = new DesktopAcrylicController
            {
                Kind = DesktopAcrylicKind.Base,
                TintColor = _tint,
                TintOpacity = 0,
                LuminosityOpacity = (float)(_tintOpacity * 0.12),
                FallbackColor = FallbackTint
            };

            _controller.StateChanged += OnMaterialStateChanged;
            _controller.SetSystemBackdropConfiguration(_configuration);
            _controller.AddSystemBackdropTarget(connectedTarget);
            PublishState(_controller);
        }
        catch (Exception exception)
        {
            // Система может отказать в Acrylic (старая сборка Windows, удалённый компонент).
            // Панель тогда остаётся без backdrop: лучше плотный фон, чем падение оболочки.
            System.Diagnostics.Trace.WriteLine($"GlazeShell.PanelBackdrop: acrylic is unavailable. {exception}");
            Dispose();
            _reportState?.Invoke(SystemBackdropState.Fallback);
        }
    }

    private void OnMaterialStateChanged(ISystemBackdropControllerWithTargets sender, object args)
    {
        if (sender is DesktopAcrylicController controller && ReferenceEquals(controller, _controller))
            PublishState(controller);
    }

    private static bool TransparencyAllowed()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) is not 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void PublishState(DesktopAcrylicController controller)
    {
        var state = controller.State;
        if (_lastState == state) return;
        _lastState = state;
        SetTransparentClient(state == SystemBackdropState.Fallback && TransparencyAllowed());
        if (controller.FallbackColor != FallbackTint) controller.FallbackColor = FallbackTint;
        if (_lastState == state) _reportState?.Invoke(state);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        if (_configuration is not null)
        {
            _configuration.Theme = ReadRootTheme(xamlRoot);
        }
    }

    private static SystemBackdropTheme ReadRootTheme(XamlRoot root) => (root.Content as FrameworkElement)?.ActualTheme switch
    {
        ElementTheme.Light => SystemBackdropTheme.Light,
        ElementTheme.Dark => SystemBackdropTheme.Dark,
        _ => SystemBackdropTheme.Default,
    };

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        Dispose();
        base.OnTargetDisconnected(disconnectedTarget);
    }
}
