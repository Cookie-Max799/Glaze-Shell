using System.Numerics;
using GlazeShell.Core.Display;
using Microsoft.UI.Composition;
using GlazeShell.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;
using Microsoft.Web.WebView2.Core;

namespace GlazeShell.App;

internal sealed partial class ShelfWebsitePreview(Grid host, Action<string> status, Action<string> origin)
{
    private WebView2? _view;
    private Uri? _uri;
    private string? _profileName;
    private bool _visible;
    private bool _remember;
    private string? _lastSavedPage;
    private int _saveVersion;
    private Uri? _startPage;
    public bool IsTemporary => _view is not null && !_remember;
    private bool _ready;
    private bool _started;
    private string _message = "";
    private const double BrowserWidth = 1280;
    private const double BrowserHeight = 720;
    private Canvas? _surface;
    private CompositeTransform? _transform;
    private Visual? _browserClipTarget;
    private CompositionPropertySet? _browserClipInputs;
    private ShelfPreviewZoom _zoom = ShelfPreviewZoom.Fit;

    public async Task ShowAsync(Uri uri, string profileName, bool remember, string? navigationName = null)
    {
        if (!IsWebAddress(uri))
        {
            Reset();
            status("Встроенный просмотр доступен только для HTTPS. Откройте этот сайт в браузере.");
            return;
        }

        if (_view is { } existing && _uri == uri && _profileName == profileName && _remember == remember)
        {
            _visible = true;
            if (_surface is { } currentSurface) currentSurface.Visibility = Visibility.Visible;
            UpdateViewport();
            if (_ready && existing.CoreWebView2 is { } active)
            {
                active.Resume();
                StartNavigation(active, _startPage ?? uri);
                QueueWebsiteGain();
                RefreshWebsiteMute();
            }
            UpdateOrigin(existing.CoreWebView2?.Source, uri);
            status(_message);
            return;
        }

        Reset();
        _visible = true;
        _uri = uri;
        _profileName = profileName;
        _remember = remember;
        UpdateOrigin(null, uri);
        var view = new WebView2 { Width = BrowserWidth, Height = BrowserHeight };
        _transform = new CompositeTransform();
        view.RenderTransform = _transform;
        view.Loaded += OnBrowserViewportLoaded;
        var surface = new Canvas { Clip = new RectangleGeometry() };
        surface.Children.Add(view);
        _view = view;
        _surface = surface;
        surface.SizeChanged += OnViewportSizeChanged;
        host.Children.Add(surface);
        UpdateViewport();
        SetMessage(view, "Загрузка сайта…");

        try
        {
            var folder = ShelfWebStorage.Prepare();
            var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = false };
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, options);
            if (!ReferenceEquals(_view, view))
                return;
            if (!ShelfWebStorage.MatchesFolder(folder, environment.UserDataFolder))
                throw new InvalidOperationException("The WebView environment did not use private shelf storage.");

            var profile = environment.CreateCoreWebView2ControllerOptions();
            profile.ProfileName = profileName;
            profile.IsInPrivateModeEnabled = !remember;
            await view.EnsureCoreWebView2Async(environment, profile);
            if (!ReferenceEquals(_view, view))
                return;

            var core = view.CoreWebView2;
            if (core is null || core.Profile.IsInPrivateModeEnabled == remember ||
                !string.Equals(core.Profile.ProfileName, profileName, StringComparison.OrdinalIgnoreCase))
            {
                Fail(view);
                return;
            }

            UpdateViewport();
            var navigation = remember ? new ShelfNavigationStore(folder, navigationName ?? profileName) : null;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            await EnableWebsiteAudioAsync(view, core);
            if (!ReferenceEquals(_view, view)) return;
            core.ServerCertificateErrorDetected += (_, args) =>
                args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            core.SourceChanged += (_, _) =>
            {
                if (ReferenceEquals(_view, view) && _visible)
                    UpdateOrigin(core.Source, uri);
            };

            core.NavigationStarting += (_, args) =>
            {
                args.Cancel = !_visible || !IsWebAddress(args.Uri);
                if (!args.Cancel) PauseWebsiteAudioForNavigation();
            };
            core.FrameNavigationStarting += (_, args) =>
            {
                // Nested pages may use about:blank as an empty frame.
                args.Cancel = !_visible
                    || (!IsWebAddress(args.Uri) && !string.Equals(args.Uri, "about:blank", StringComparison.OrdinalIgnoreCase));
            };
            core.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.PermissionRequested += (_, args) =>
            {
                args.State = CoreWebView2PermissionState.Deny;
                args.SavesInProfile = false;
            };
            core.DownloadStarting += (_, args) =>
            {
                args.Cancel = true;
                args.Handled = true;
            };
            core.NavigationCompleted += (sender, args) =>
            {
                if (args.IsSuccess)
                {
                    if (ReferenceEquals(_view, view))
                    {
                        UpdateViewport();
                        QueueWebsiteGain();
                    }
                    SetMessage(view, "");
                    if (navigation is not null && ReferenceEquals(_view, view) &&
                        QuickAccessSlot.GetRestorableWebsitePage(uri, core.Source) is { } page)
                        _ = SavePageAsync(view, navigation, page);
                }
                else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    SetMessage(view, "Не удалось показать сайт. Откройте его в браузере.");
            };

            _startPage = navigation is null ? uri : await navigation.RestoreAsync(uri);
            if (!ReferenceEquals(_view, view)) return;
            _ready = true;
            if (_visible)
                StartNavigation(core, _startPage);
            else
                await SuspendAsync(view);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
            or InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            Fail(view);
        }
    }

    public void Hide()
    {
        _visible = false;
        RefreshWebsiteMute();
        if (_view is not { } view)
            return;

        if (_surface is { } surface) surface.Visibility = Visibility.Collapsed;
        if (_ready)
            _ = SuspendAsync(view);
    }

    public void Reset()
    {
        _visible = false;
        ResetWebsiteAudio();
        _ready = false;
        _started = false;
        _uri = null;
        _profileName = null;
        _startPage = null;
        _lastSavedPage = null;
        _saveVersion++;
        _remember = false;
        _zoom = ShelfPreviewZoom.Fit;
        origin("");
        _message = "";
        if (_view is not { } view)
            return;

        _view = null;
        _transform = null;
        _browserClipTarget = null;
        _browserClipInputs?.Dispose();
        _browserClipInputs = null;
        view.Loaded -= OnBrowserViewportLoaded;
        if (_surface is { } surface)
        {
            _surface = null;
            surface.SizeChanged -= OnViewportSizeChanged;
            host.Children.Remove(surface);
            surface.Children.Remove(view);
        }
        view.Close();
    }

    internal void FitPage()
    {
        _zoom = ShelfPreviewZoom.Fit;
        UpdateViewport();
    }

    internal void ZoomPage(double magnification, double focusX, double focusY)
    {
        _zoom = _zoom.ZoomBy(magnification, focusX, focusY);
        UpdateViewport();
    }

    internal bool PanPage(double dx, double dy)
    {
        if (_zoom.Scale <= 1) return false;
        _zoom = _zoom.Pan(dx, dy);
        UpdateViewport();
        return true;
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs args) => UpdateViewport();
    private void OnBrowserViewportLoaded(object sender, RoutedEventArgs args) => UpdateViewport();

    private void UpdateViewport()
    {
        if (!_visible || _surface is not { ActualWidth: > 0, ActualHeight: > 0 } surface || _transform is not { } transform)
            return;

        var width = surface.ActualWidth;
        var height = surface.ActualHeight;
        var fit = ShelfPreviewFrame.Fit(BrowserWidth, BrowserHeight, width, height);
        _zoom = _zoom.Clamp(fit.Width, fit.Height, width, height);
        var scale = fit.Scale * _zoom.Scale;
        transform.ScaleX = transform.ScaleY = scale;
        transform.TranslateX = (width - BrowserWidth * scale) / 2 + _zoom.OffsetX * width;
        transform.TranslateY = (height - BrowserHeight * scale) / 2 + _zoom.OffsetY * height;
        ((RectangleGeometry)surface.Clip).Rect = new Rect(0, 0, width, height);
        var corner = host.Parent is Border frame
            ? frame.CornerRadius.TopLeft - frame.BorderThickness.Left - frame.Padding.Left : 15;
        SetBrowserCornerClip(ShelfViewportClip.Resolve(BrowserWidth, BrowserHeight, width, height, scale,
            transform.TranslateX, transform.TranslateY, Math.Max(0, corner)));
    }

    private void SetBrowserCornerClip(ShelfViewportClip clip)
    {
        if (_view is not { } view ||
            ElementCompositionPreview.GetElementChildVisual(view) is not { } surface) return;

        if (!ReferenceEquals(_browserClipTarget, surface) || _browserClipInputs is null)
        {
            _browserClipTarget = surface;
            _browserClipInputs?.Dispose();
            _browserClipInputs = surface.Compositor.CreatePropertySet();
            _browserClipInputs.InsertVector2("Origin", Vector2.Zero);
            _browserClipInputs.InsertVector2("Extent", Vector2.One);
            _browserClipInputs.InsertVector2("Radius", Vector2.Zero);
            var geometry = surface.Compositor.CreateRoundedRectangleGeometry();
            for (var index = 0; index < 3; index++)
            {
                var (target, key) = index switch
                {
                    0 => ("Offset", "Origin"),
                    1 => ("Size", "Extent"),
                    _ => ("CornerRadius", "Radius")
                };
                using var animation = surface.Compositor.CreateExpressionAnimation(
                    $"Vector2(bounds.{key}.X * bridge.Size.X, bounds.{key}.Y * bridge.Size.Y)");
                animation.SetReferenceParameter("bounds", _browserClipInputs);
                animation.SetReferenceParameter("bridge", surface);
                geometry.StartAnimation(target, animation);
            }
            surface.Clip = surface.Compositor.CreateGeometricClip(geometry);
        }

        _browserClipInputs.InsertVector2("Origin", NormalizedClip(clip.X, clip.Y));
        _browserClipInputs.InsertVector2("Extent", NormalizedClip(clip.Width, clip.Height));
        _browserClipInputs.InsertVector2("Radius", NormalizedClip(clip.Radius, clip.Radius));
    }

    private static Vector2 NormalizedClip(double x, double y) => new((float)(x / BrowserWidth), (float)(y / BrowserHeight));

    private async Task SavePageAsync(WebView2 view, ShelfNavigationStore storage, Uri page)
    {
        var address = page.AbsoluteUri;
        if (address == _lastSavedPage) return;
        _lastSavedPage = address;
        var version = ++_saveVersion;
        await storage.SaveAsync(address, () => ReferenceEquals(_view, view) && _remember && version == _saveVersion);
    }

    private async Task SuspendAsync(WebView2 view)
    {
        try
        {
            if (view.CoreWebView2 is not { } core)
                return;
            await core.TrySuspendAsync();
            if (ReferenceEquals(_view, view) && _visible)
                core.Resume();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // The compositor may not have hidden the view yet, or it may already be closed.
        }
    }

    private void StartNavigation(CoreWebView2 core, Uri uri)
    {
        if (_started)
            return;
        _started = true;
        core.Navigate(uri.AbsoluteUri);
    }

    private void Fail(WebView2 view)
    {
        if (!ReferenceEquals(_view, view))
            return;

        Reset();
        status("Предпросмотр недоступен. Откройте сайт в браузере.");
    }

    private void SetMessage(WebView2 view, string value)
    {
        if (!ReferenceEquals(_view, view))
            return;

        _message = value;
        if (_visible)
            status(value);
    }

    private void UpdateOrigin(string? source, Uri initial)
    {
        var address = Uri.TryCreate(source, UriKind.Absolute, out var current) && IsWebAddress(current)
            ? current : initial;
        var urlHost = address.IdnHost;
        if (address.HostNameType == UriHostNameType.IPv6 && !urlHost.StartsWith('['))
            urlHost = "[" + urlHost + "]";
        origin("HTTPS · " + urlHost + (address.IsDefaultPort ? "" : FormattableString.Invariant($":{address.Port}")));
    }

    private static bool IsWebAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsWebAddress(uri);

    private static bool IsWebAddress(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0;
}
