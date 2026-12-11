using GlazeShell.Core.Display;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private readonly PointerClickRelease _outsidePrimary = new();
    private readonly PointerClickRelease _outsideContext = new();
    private FrameworkElement? _quickAccessAnchor;

    private bool SearchHasInputFocus => _inputEnabled && SearchBox.FocusState != FocusState.Unfocused;

    private bool HasDismissiblePopup => ViewModel.HasQuery || _searchFocusPending ||
        SearchHasInputFocus || ViewModel.QuickSettings.IsOpen ||
        ViewModel.Calendar.IsOpen || UtilityPanelHoldsTopBar || _networkPanel?.IsOpenOrOpening == true ||
        _bluetoothPanel?.IsOpenOrOpening == true;

    private void ObservePopupClick(bool leftDown)
    {
        var rightDown = OverlayWindow.IsRightButtonDown();
        var havePoint = OverlayWindow.TryGetCursorScreenPosition(out var x, out var y);
        var eligible = havePoint && HasDismissiblePopup && !_overviewVisible && _movingWindow == 0 &&
            !_audioMixer.HasModalPicker && _runningAppMenu is null && !DesktopFileDrag.IsActive;
        var tolerance = Math.Max(2, (int)Math.Round(5 * _scale));
        var now = Environment.TickCount64;
        var leftClick = _outsidePrimary.Observe(leftDown, eligible && !rightDown, x, y, tolerance, now);
        var rightClick = _outsideContext.Observe(rightDown, eligible && !leftDown, x, y, tolerance, now);
        if (!leftClick && !rightClick) return;

        var position = AppWindow.Position;
        var point = new Point((x - position.X) / _scale, (y - position.Y) / _scale);
        var target = OverlayWindow.WindowAtScreenPoint(x, y);
        bool Over(FrameworkElement element)
        {
            if (target != _hwnd || !element.IsLoaded || element.Visibility != Visibility.Visible ||
                element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
            return element.TransformToVisual(Root)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight)).Contains(point);
        }

        bool InPanel(Window panel) =>
            OverlayWindow.IsWindowOrOwnedBy(target, WinRT.Interop.WindowNative.GetWindowHandle(panel));

        if ((target != _hwnd && OverlayWindow.IsWindowOrOwnedBy(target, _hwnd)) ||
            ((ViewModel.HasQuery || _searchFocusPending || SearchHasInputFocus) &&
                (Over(SearchHit) || Over(ResultsPanel))) ||
            (ViewModel.QuickSettings.IsOpen && (Over(QuickSettingsPanel) || Over(ControlCenterButton))) ||
            (ViewModel.Calendar.IsOpen && (Over(CalendarPanel) || Over(ClockButton))) ||
            (_networkPanel is { IsOpenOrOpening: true } network &&
                (Over(NetworkButton) || (network.IsPresented && InPanel(network)))) ||
            (_bluetoothPanel is { IsOpenOrOpening: true } bluetooth &&
                (Over(BluetoothButton) || (bluetooth.IsPresented && InPanel(bluetooth)))) ||
            (_clockTools.IsOpenOrOpening && (Over(ClockToolsButton) || (_clockTools.IsPresented && InPanel(_clockTools)))) ||
            (_audioMixer.IsOpenOrOpening && (Over(VolumeButton) || (_audioMixer.IsPresented && InPanel(_audioMixer)))) ||
            (_quickAccess.IsOpenOrOpening && _quickAccess.CanDismissFromOutside && ((_quickAccessAnchor is { } anchor && Over(anchor)) ||
                (_quickAccess.IsPresented && InPanel(_quickAccess)))) ||
            (_runningAppsPanel is { IsOpenOrOpening: true } running && ((_runningAppsAnchor is { } runningAnchor && Over(runningAnchor)) ||
                (running.IsPresented && InPanel(running))))) return;

        // Only a completed click can dismiss a popup; the press may start a file drag.
        if (_networkPanel is { IsOpenOrOpening: true }) _networkPanel.ClosePanel(restorePreviousFocus: false);
        if (_bluetoothPanel is { IsOpenOrOpening: true }) _bluetoothPanel.ClosePanel(restorePreviousFocus: false);
        if (_clockTools is { IsOpenOrOpening: true }) _clockTools.ClosePanel(restorePreviousFocus: false);
        if (_audioMixer is { IsOpenOrOpening: true }) _audioMixer.ClosePanel(restorePreviousFocus: false);
        if (_quickAccess is { IsOpenOrOpening: true, CanDismissFromOutside: true }) _quickAccess.ClosePanel(restorePreviousFocus: false);
        if (_runningAppsPanel is { IsOpenOrOpening: true }) _runningAppsPanel.ClosePanel(restorePreviousFocus: false);
        CancelSearchFocus();
        ViewModel.CloseQuickSettings();
        ViewModel.CloseCalendar();
        ViewModel.ClearSearch();
        _inputEnabled = false;
        _previousForegroundHwnd = 0;
        OverlayWindow.SetNonActivating(_hwnd, true);
        _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
        QueueOverlayBoundsUpdate();
    }
}
