using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Theming;
using GlazeShell.Windows.Audio;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class AudioMixerWindow : Window
{
    private const int WidthDips = 360;
    private const int HeightDips = 428;
    private const int Offscreen = -30000;
    private readonly ThemeApplicator _themes;
    private readonly AdaptivePopupHeight _adaptiveHeight;
    private readonly AnchoredPanelState _anchor = new();
    private readonly DispatcherQueueTimer _timer;
    private readonly nint _handle;
    private Task? _prepared;
    private PanelBackdrop? _backdrop;
    private (int Transparency, global::Windows.UI.Color Tint) _key;
    private GlassBackdrop? _sample;
    private bool _closed;
    private bool _loading = true;
    private bool _switching;
    private long _shownAt;
    private long _lastDeviceRefresh;
    private nint _previousFocus;
    private AudioDeviceList _output = new([], null);
    private AudioDeviceList _input = new([], null);

    public bool IsPresented { get; private set; }
    internal bool IsOpenOrOpening => _anchor.WantsOpen;
    internal bool HasModalPicker => _eqPicking;
    internal int PopupAnchorX { get; private set; }
    internal RectInt32? PopupBounds
    {
        get
        {
            if (_closed || !IsPresented) return null;
            var point = AppWindow.Position;
            var size = AppWindow.Size;
            return new RectInt32(point.X, point.Y, size.Width, size.Height);
        }
    }

    public AudioMixerWindow(ThemeApplicator themes)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        InitializeComponent();
        _adaptiveHeight = new AdaptivePopupHeight(this, AdaptiveContent, Root.Padding, () => _themes.ReduceMotion);
        _handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _backdrop = _themes.CreatePanelBackdrop(PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true) as PanelBackdrop;
        SystemBackdrop = _backdrop;
        _key = _themes.GetTopBarMaterialKey();
        Root.Loaded += (_, _) => RefreshBackdrop();
        Root.KeyDown += OnRootKeyDown;
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(300);
        _timer.Tick += (_, _) => OnTick();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            StopEqPreview();
            _backdrop?.Dispose();
            _backdrop = null;
        };
        _loading = false;
    }

    public void RefreshBackdrop()
    {
        if (_closed) return;
        ApplyBackdropPalette();
        var key = _themes.GetTopBarMaterialKey();
        if (key == _key) return;
        _key = key;
        _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true);
        ApplyBackdropPalette();
    }

    private void QueueBackdropPalette() => _ = DispatcherQueue.TryEnqueue(ApplyBackdropPalette);

    private void ApplyBackdropPalette()
    {
        if (!_closed) _themes.ApplyFromSettings(Root, Root, PanelSurface.Popup, _sample,
            popupGlassAvailable: _backdrop?.HasGlass == true);
    }

    public Task PrepareAsync(double scale) =>
        _closed ? Task.CompletedTask : _prepared ??= PrepareCoreAsync(scale);

    private async Task PrepareCoreAsync(double scale)
    {
        OverlayWindow.MakeTopMostToolWindow(_handle, useRedirectionBitmap: true);
        OverlayWindow.UseRoundedCorners(_handle);
        OverlayWindow.SetNonActivating(_handle, true);
        AppWindow.MoveAndResize(new RectInt32(Offscreen, Offscreen, Pixels(WidthDips, scale), Pixels(HeightDips, scale)));
        AppWindow.Show();
        OverlayWindow.ShowWithoutActivation(_handle);
        await Task.Delay(320);
    }

    public async Task ShowNearIconAsync(int iconX, int popupTop, int screenLeft, int screenWidth, double scale)
    {
        if (_closed || _anchor.BeginOpen() is not { } version) return;
        await PrepareAsync(scale);
        if (_closed || !_anchor.IsCurrent(version)) return;

        if (!IsPresented && OverlayWindow.TryGetForegroundWindow(out var foreground, out _) && foreground != _handle)
            _previousFocus = foreground;

        var margin = Pixels(8, scale);
        var width = Math.Min(Pixels(WidthDips, scale), Math.Max(1, screenWidth - 2 * margin));
        var x = Math.Clamp(iconX - width / 2, screenLeft + margin,
            Math.Max(screenLeft + margin, screenLeft + screenWidth - width - margin));
        var height = _adaptiveHeight.InitialHeight(width, x, popupTop, scale);
        if (!IsPresented)
            _sample = _themes.TransparencyEnabled && !_themes.HighContrast
                ? ScreenLuminance.Sample(x, popupTop, width, height)
                : null;
        PopupAnchorX = x;
        AppWindow.MoveAndResize(new RectInt32(x, popupTop, width, height));
        RefreshBackdrop();
        SetStatus(null);
        RefreshDevices(force: true);
        Root.IsHitTestVisible = true;
        IsPresented = true;
        _adaptiveHeight.Start();
        TopBarPopupMotion.Show(Root, _themes.ReduceMotion);
        _shownAt = Environment.TickCount64;
        OverlayWindow.SetNonActivating(_handle, false);
        Activate();
        OverlayWindow.ActivateForInput(_handle);
        _timer.Start();
    }

    public void ClosePanel(bool immediate = false, bool restorePreviousFocus = true)
    {
        if (_closed) return;
        StopEqPreview();
        _adaptiveHeight.Stop();
        var version = _anchor.BeginClose();
        if (version is null && (!immediate || !IsPresented)) return;
        _timer.Stop();
        if (!IsPresented) return;
        OutputPicker.IsDropDownOpen = false;
        InputPicker.IsDropDownOpen = false;
        Root.IsHitTestVisible = false;
        TopBarPopupMotion.Hide(Root, immediate || _themes.ReduceMotion, () =>
        {
            if (_closed || _anchor.WantsOpen || (version is { } stamp && !_anchor.IsCurrent(stamp))) return;
            IsPresented = false;
            var restore = restorePreviousFocus && !immediate && OverlayWindow.IsActiveWindow(_handle) ? _previousFocus : 0;
            _previousFocus = 0;
            OverlayWindow.SetNonActivating(_handle, true);
            AppWindow.Move(new PointInt32(Offscreen, Offscreen));
            if (restore != 0) OverlayWindow.RestoreForegroundWindow(restore);
        });
    }

    public void ShiftBy(int deltaPx, int deltaX = 0)
    {
        if (_closed || !IsPresented || (deltaPx == 0 && deltaX == 0)) return;
        var position = AppWindow.Position;
        AppWindow.Move(new PointInt32(position.X + deltaX, position.Y + deltaPx));
        _adaptiveHeight.RequestMeasure();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != global::Windows.System.VirtualKey.Escape ||
            OutputPicker.IsDropDownOpen || InputPicker.IsDropDownOpen) return;
        args.Handled = true;
        ClosePanel();
    }

    private void OnTick()
    {
        if (_closed || !IsPresented || _eqPicking) return;
        if (!OverlayWindow.IsLeftButtonDown() && !OverlayWindow.IsRightButtonDown() &&
            Environment.TickCount64 - _shownAt > 800 &&
            OverlayWindow.TryGetForegroundWindow(out var hwnd, out var process) &&
            hwnd != _handle && process != (uint)Environment.ProcessId)
        {
            ClosePanel();
            return;
        }

        if (_switching || OutputPicker.IsDropDownOpen || InputPicker.IsDropDownOpen) return;
        if (Environment.TickCount64 - _lastDeviceRefresh >= 1500)
            RefreshDevices(force: false);
        else
            RefreshLevels();
    }

    private void OnRefresh(object sender, RoutedEventArgs args)
    {
        if (_switching) return;
        SetStatus(null);
        RefreshDevices(force: true);
    }

    private void RefreshDevices(bool force)
    {
        _lastDeviceRefresh = Environment.TickCount64;
        _loading = true;
        try
        {
            UpdatePicker(OutputPicker, ref _output, AudioEndpointMixer.List(false), force);
            UpdatePicker(InputPicker, ref _input, AudioEndpointMixer.List(true), force);
            OutputGlyph.Glyph = (OutputPicker.SelectedItem as AudioEndpoint)?.Glyph ?? "\uE767";
            UpdateLevel(OutputPicker, OutputLevel, OutputMute);
            UpdateLevel(InputPicker, InputLevel, InputMute);
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshLevels()
    {
        _loading = true;
        try
        {
            UpdateLevel(OutputPicker, OutputLevel, OutputMute);
            UpdateLevel(InputPicker, InputLevel, InputMute);
        }
        finally
        {
            _loading = false;
        }
    }

    private static void UpdatePicker(ComboBox picker, ref AudioDeviceList snapshot, AudioDeviceList fresh, bool force)
    {
        if (!force && snapshot.DefaultId == fresh.DefaultId && snapshot.Devices.SequenceEqual(fresh.Devices)) return;
        snapshot = fresh;
        picker.ItemsSource = fresh.Devices;
        picker.SelectedItem = fresh.Devices.FirstOrDefault(device => device.Id == fresh.DefaultId);
        picker.IsEnabled = fresh.Devices.Count > 0;
    }

    private static void UpdateLevel(ComboBox picker, Slider level, ToggleButton mute)
    {
        if (picker.SelectedItem is AudioEndpoint device && AudioEndpointMixer.TryGetLevel(device, out var percent, out var muted))
        {
            level.IsEnabled = true;
            mute.IsEnabled = true;
            if (level.Value != percent) level.Value = percent;
            mute.IsChecked = muted;
        }
        else
        {
            level.IsEnabled = false;
            mute.IsEnabled = false;
            level.Value = 0;
            mute.IsChecked = false;
        }
    }

    private async void OnOutputChanged(object sender, SelectionChangedEventArgs args) => await SetDefaultAsync(OutputPicker, false);
    private async void OnInputChanged(object sender, SelectionChangedEventArgs args) => await SetDefaultAsync(InputPicker, true);

    private async Task SetDefaultAsync(ComboBox picker, bool input)
    {
        if (_loading || _switching || !_anchor.WantsOpen || picker.SelectedItem is not AudioEndpoint device ||
            device.Id == (input ? _input : _output).DefaultId) return;
        if (!input && _eqPreview is not null)
        {
            StopEqPreview();
            EqualizerStatus.Text = "Открой аудио снова, чтобы слушать на новом устройстве.";
        }
        _switching = true;
        OutputPicker.IsEnabled = InputPicker.IsEnabled = false;
        OutputLevel.IsEnabled = InputLevel.IsEnabled = false;
        OutputMute.IsEnabled = InputMute.IsEnabled = false;
        SetStatus("Переключение устройства…");
        bool changed;
        try
        {
            changed = await Task.Run(() => AudioEndpointMixer.TrySetDefault(device, input));
        }
        finally
        {
            _switching = false;
        }
        if (_closed || !_anchor.WantsOpen) return;
        RefreshDevices(force: true);
        SetStatus(changed ? null : "Windows не переключила устройство. Попробуйте через параметры звука.");
    }

    private void OnOutputLevelChanged(object sender, RangeBaseValueChangedEventArgs args) =>
        SetLevel(OutputPicker, OutputLevel, args.NewValue);
    private void OnInputLevelChanged(object sender, RangeBaseValueChangedEventArgs args) =>
        SetLevel(InputPicker, InputLevel, args.NewValue);
    private void OnOutputMute(object sender, RoutedEventArgs args) => SetMute(OutputPicker, OutputMute);
    private void OnInputMute(object sender, RoutedEventArgs args) => SetMute(InputPicker, InputMute);

    private void SetLevel(ComboBox picker, Slider slider, double value)
    {
        if (_loading || _switching || !_anchor.WantsOpen || !slider.IsEnabled ||
            picker.SelectedItem is not AudioEndpoint endpoint) return;
        if (!AudioEndpointMixer.TrySetLevel(endpoint, value))
        {
            SetStatus("Уровень не изменён. Проверьте подключение устройства.");
            RefreshLevels();
        }
    }

    private void SetMute(ComboBox picker, ToggleButton button)
    {
        if (_loading || _switching || !_anchor.WantsOpen || picker.SelectedItem is not AudioEndpoint endpoint) return;
        if (!AudioEndpointMixer.TrySetMuted(endpoint, button.IsChecked == true))
        {
            SetStatus("Не удалось изменить состояние звука.");
            RefreshLevels();
        }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs args)
    {
        ClosePanel(immediate: true);
        ShellTargets.Open("ms-settings:sound");
    }

    private void SetStatus(string? text)
    {
        StatusText.Text = text ?? string.Empty;
        StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static int Pixels(int dips, double scale) => Math.Max(1, (int)Math.Round(dips * scale));
}
