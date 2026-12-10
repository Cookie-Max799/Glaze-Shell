using GlazeShell.Core.Models;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.Web.WebView2.Core;

namespace GlazeShell.App;

internal sealed class ShelfWebsitePreview(Grid host, Action<string> status, Action<string> origin)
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

    public async Task ShowAsync(Uri uri, string profileName, bool remember)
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
            existing.Visibility = Visibility.Visible;
            if (_ready && existing.CoreWebView2 is { } active)
            {
                active.Resume();
                StartNavigation(active, _startPage ?? uri);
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
        var view = new WebView2();
        CompositionRoundedRectangleGeometry? pageClip = null;
        Visual? clippedVisual = null;
        void ClipWebSurface()
        {
            if (view.ActualWidth <= 0 || view.ActualHeight <= 0) return;
            // The browser is attached as a separate composition child; clip that surface too.
            var visual = ElementCompositionPreview.GetElementChildVisual(view);
            if (visual is null) return;
            if (pageClip is null || !ReferenceEquals(visual, clippedVisual))
            {
                clippedVisual = visual;
                pageClip = visual.Compositor.CreateRoundedRectangleGeometry();
                visual.Clip = visual.Compositor.CreateGeometricClip(pageClip);
                // The bridge uses raster pixels and an inverse scale. Bind to its actual size,
                // so fractional DPI and moving between displays cannot crop the page.
                using var size = visual.Compositor.CreateExpressionAnimation("surface.Size");
                size.SetReferenceParameter("surface", visual);
                pageClip.StartAnimation("Size", size);
                using var corners = visual.Compositor.CreateExpressionAnimation(
                    "Vector2(Min(12 / surface.Scale.X, Min(surface.Size.X, surface.Size.Y) * 0.5), Min(12 / surface.Scale.Y, Min(surface.Size.X, surface.Size.Y) * 0.5))");
                corners.SetReferenceParameter("surface", visual);
                pageClip.StartAnimation("CornerRadius", corners);
            }
        }
        view.SizeChanged += (_, _) => ClipWebSurface();
        view.Loaded += (_, _) => ClipWebSurface();
        _view = view;
        host.Children.Add(view);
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

            ClipWebSurface();
            var navigation = remember ? new ShelfNavigationStore(folder, profileName) : null;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            core.IsMuted = true;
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
                if (ReferenceEquals(_view, view)) ClipWebSurface();
                if (args.IsSuccess)
                {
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
        if (_view is not { } view)
            return;

        view.Visibility = Visibility.Collapsed;
        if (_ready)
            _ = SuspendAsync(view);
    }

    public void Reset()
    {
        _visible = false;
        _ready = false;
        _started = false;
        _uri = null;
        _profileName = null;
        _startPage = null;
        _lastSavedPage = null;
        _saveVersion++;
        _remember = false;
        origin("");
        _message = "";
        if (_view is not { } view)
            return;

        _view = null;
        host.Children.Remove(view);
        view.Close();
    }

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
