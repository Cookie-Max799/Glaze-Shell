using GlazeShell.Core.Configuration;
using GlazeShell.Core.Interfaces;
using GlazeShell.Infrastructure.System;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private QuickAccessWindow _quickAccess = null!;
    private QuickAccessWindow? _runningAppsPanel;
    private Func<QuickAccessWindow> _createQuickAccess = null!;
    private FrameworkElement? _runningAppsAnchor;
    private bool _nativeSwitcherVisible;
    private nint _shelfForegroundHwnd;
    private ClockToolsWindow _clockTools = null!;
    private AudioMixerWindow _audioMixer = null!;

    private void InitializeUtilityPanels(IApplicationManager applications, IApplicationLauncher launcher,
        IWindowManager windows, string? dataDirectory)
    {
        var root = dataDirectory ?? UserDataPaths.GetRootDirectory(GlazeShellConfiguration.CreateDefault());
        _createQuickAccess = () => new QuickAccessWindow(_themes, applications, launcher, windows, root);
        _quickAccess = _createQuickAccess();
        _quickAccess.ShelfPlacementChanged += ReanchorQuickAccess;
        _clockTools = new ClockToolsWindow(_themes);
        _audioMixer = new AudioMixerWindow(_themes);
        InitializeRunningAppsStrip(applications, launcher, windows);
    }

    private void ObserveShelfForeground(nint hwnd, uint processId)
    {
        if (_shelfForegroundHwnd == hwnd) return;
        _shelfForegroundHwnd = hwnd;
        _nativeSwitcherVisible = hwnd != 0 && processId != _ownProcessId && ShellForeground.IsTaskSwitchUi(hwnd);
        UpdateShelfSwitcherVisibility();
    }

    private void UpdateShelfSwitcherVisibility()
    {
        var visible = _nativeSwitcherVisible || _overviewVisible || _taskViewBarVisible;
        _quickAccess?.SetSwitcherOverlayVisible(visible);
        _runningAppsPanel?.SetSwitcherOverlayVisible(visible);
    }

    private bool UtilityPanelOpen => (_quickAccess.IsOpenOrOpening && _quickAccess.CanDismissFromOutside) || _runningAppsPanel?.IsOpenOrOpening == true ||
        _clockTools.IsOpenOrOpening || _audioMixer.IsOpenOrOpening;
    private bool UtilityPanelHoldsTopBar => (_quickAccess.IsOpenOrOpening && _quickAccess.CanDismissFromOutside) ||
        _runningAppsPanel?.IsOpenOrOpening == true || _clockTools.IsOpenOrOpening || _audioMixer.IsOpenOrOpening;
    private bool UtilityPanelPresented => _runningAppsPanel?.IsPresented == true ||
        _clockTools.IsPresented || _audioMixer.IsPresented;

    private void CloseUtilityPanels()
    {
        if (_quickAccess.CanDismissFromOutside) _quickAccess.ClosePanel(immediate: true);
        _runningAppsPanel?.ClosePanel(immediate: true);
        _clockTools.ClosePanel(immediate: true);
        _audioMixer.ClosePanel(immediate: true);
    }

    private void CloseExternalPanels()
    {
        CloseUtilityPanels();
        _networkPanel?.ClosePanel(immediate: true);
        _bluetoothPanel?.ClosePanel(immediate: true);
    }

    private void PrepareUtilityPanels()
    {
        _ = _quickAccess.PrepareAsync(_scale);
        _ = _clockTools.PrepareAsync(_scale);
        _ = _audioMixer.PrepareAsync(_scale);
    }

    private void RefreshUtilityPanels()
    {
        _quickAccess.RefreshBackdrop();
        _runningAppsPanel?.RefreshBackdrop();
        _clockTools.RefreshBackdrop();
        _audioMixer.RefreshBackdrop();
    }

    private void CloseUtilityWindows()
    {
        _quickAccess.Close();
        _runningAppsPanel?.Close();
        _clockTools.Close();
        _audioMixer.Close();
        StopRunningAppsStrip();
    }

    private void ShiftUtilityPanels(int delta)
    {
        _quickAccess.ShiftBy(delta);
        _runningAppsPanel?.ShiftBy(delta);
        _clockTools.ShiftBy(delta);
        _audioMixer.ShiftBy(delta);
    }

    private void AppendUtilityPanels(List<object> active)
    {
        if (_runningAppsPanel is { IsPresented: true, IsOpenOrOpening: true } running) active.Add(running);
        if (_clockTools.IsPresented && _clockTools.IsOpenOrOpening) active.Add(_clockTools);
        if (_audioMixer.IsPresented && _audioMixer.IsOpenOrOpening) active.Add(_audioMixer);
    }

    private bool UtilityPanelHasFocus(nint hwnd) =>
        (_quickAccess.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_quickAccess) == hwnd) ||
        (_runningAppsPanel is { IsPresented: true } running && WinRT.Interop.WindowNative.GetWindowHandle(running) == hwnd) ||
        (_clockTools.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_clockTools) == hwnd) ||
        (_audioMixer.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_audioMixer) == hwnd);

    private static RectInt32 UtilityBounds(Window window) =>
        new(window.AppWindow.Position.X, window.AppWindow.Position.Y, window.AppWindow.Size.Width, window.AppWindow.Size.Height);

    private void ReanchorQuickAccess()
    {
        if (_quickAccess is { IsPresented: true, IsDetached: false, IsResizingPreview: false } shelf)
            shelf.AnchorUnderBar(GetIconCenterX(_quickAccessAnchor ?? QuickAccessButton),
                StatusPopupTop(), _screenLeft, _screenWidth, _scale);
    }

    private void OnQuickAccessClick(object sender, RoutedEventArgs e) => ToggleQuickAccess(false, QuickAccessButton);

    private void ToggleQuickAccess(bool running, FrameworkElement anchor)
    {
        var panel = running ? _runningAppsPanel ??= CreateRunningAppsPanel() : _quickAccess;
        _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out var processId);
        ObserveShelfForeground(foreground, processId);
        panel.SetSwitcherOverlayVisible(_nativeSwitcherVisible || _overviewVisible || _taskViewBarVisible);
        if (panel.IsOpenOrOpening)
        {
            panel.ClosePanel();
            return;
        }

        OpenUtilityPanel();
        if (running) _runningAppsAnchor = anchor;
        else _quickAccessAnchor = anchor;
        _ = panel.OpenAsync(GetIconCenterX(anchor), StatusPopupTop(), _screenLeft, _screenWidth, _scale, running);
    }

    private QuickAccessWindow CreateRunningAppsPanel()
    {
        var panel = _createQuickAccess();
        panel.ShelfPlacementChanged += QueueOverlayBoundsUpdate;
        return panel;
    }

    private void OnClockToolsClick(object sender, RoutedEventArgs e)
    {
        if (_clockTools.IsOpenOrOpening) { _clockTools.ClosePanel(); return; }
        OpenUtilityPanel();
        _ = _clockTools.ShowNearIconAsync(GetIconCenterX(ClockToolsButton), StatusPopupTop(), _screenLeft, _screenWidth, _scale);
    }

    private void OnMixerClick()
    {
        if (_audioMixer.IsOpenOrOpening) { _audioMixer.ClosePanel(); return; }
        _volumeToast?.Hide();
        OpenUtilityPanel();
        _ = _audioMixer.ShowNearIconAsync(GetIconCenterX(VolumeButton), StatusPopupTop(), _screenLeft, _screenWidth, _scale);
    }

    private void OpenUtilityPanel()
    {
        CloseInlineStatusPanels();
        CloseExternalPanels();
        HoldRevealed();
        QueueOverlayBoundsUpdate();
    }
}
