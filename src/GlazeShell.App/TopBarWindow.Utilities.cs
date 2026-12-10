using GlazeShell.Core.Configuration;
using GlazeShell.Core.Interfaces;
using GlazeShell.Infrastructure.System;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private QuickAccessWindow _quickAccess = null!;
    private ClockToolsWindow _clockTools = null!;
    private AudioMixerWindow _audioMixer = null!;

    private void InitializeUtilityPanels(IApplicationManager applications, IApplicationLauncher launcher,
        IWindowManager windows, string? dataDirectory)
    {
        var root = dataDirectory ?? UserDataPaths.GetRootDirectory(GlazeShellConfiguration.CreateDefault());
        _quickAccess = new QuickAccessWindow(_themes, applications, launcher, windows, root);
        _clockTools = new ClockToolsWindow(_themes);
        _audioMixer = new AudioMixerWindow(_themes);
        InitializeRunningAppsStrip(applications, launcher, windows);
    }

    private bool UtilityPanelOpen => _quickAccess.IsOpenOrOpening || _clockTools.IsOpenOrOpening || _audioMixer.IsOpenOrOpening;
    private bool UtilityPanelPresented => _quickAccess.IsPresented || _clockTools.IsPresented || _audioMixer.IsPresented;

    private void CloseUtilityPanels()
    {
        _quickAccess.ClosePanel(immediate: true);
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
        _clockTools.RefreshBackdrop();
        _audioMixer.RefreshBackdrop();
    }

    private void CloseUtilityWindows()
    {
        _quickAccess.Close();
        _clockTools.Close();
        _audioMixer.Close();
        StopRunningAppsStrip();
    }

    private void ShiftUtilityPanels(int delta)
    {
        _quickAccess.ShiftBy(delta);
        _clockTools.ShiftBy(delta);
        _audioMixer.ShiftBy(delta);
    }

    private void AppendUtilityPanels(List<object> active)
    {
        if (_quickAccess.IsPresented && _quickAccess.IsOpenOrOpening) active.Add(_quickAccess);
        if (_clockTools.IsPresented && _clockTools.IsOpenOrOpening) active.Add(_clockTools);
        if (_audioMixer.IsPresented && _audioMixer.IsOpenOrOpening) active.Add(_audioMixer);
    }

    private bool UtilityPanelHasFocus(nint hwnd) =>
        (_quickAccess.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_quickAccess) == hwnd) ||
        (_clockTools.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_clockTools) == hwnd) ||
        (_audioMixer.IsPresented && WinRT.Interop.WindowNative.GetWindowHandle(_audioMixer) == hwnd);

    private static RectInt32 UtilityBounds(Window window) =>
        new(window.AppWindow.Position.X, window.AppWindow.Position.Y, window.AppWindow.Size.Width, window.AppWindow.Size.Height);

    private void OnQuickAccessClick(object sender, RoutedEventArgs e) => ToggleQuickAccess(false, QuickAccessButton);

    private void ToggleQuickAccess(bool running, FrameworkElement anchor)
    {
        if (_quickAccess.IsOpenOrOpening && _quickAccess.RunningMode == running)
        {
            _quickAccess.ClosePanel();
            return;
        }

        OpenUtilityPanel();
        _ = _quickAccess.OpenAsync(GetIconCenterX(anchor), StatusPopupTop(), _screenLeft, _screenWidth, _scale, running);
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
