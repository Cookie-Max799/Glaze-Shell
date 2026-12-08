using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using MonitorInfo = GlazeShell.Core.Models.MonitorInfo;
using GlazeShell.Windows.WindowManagement;
using GlazeShell.Windows.Switching;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GlazeShell.App;

/// <summary>
/// Плашка смены раскладки с анимацией появления и исчезновения.
/// </summary>
internal sealed class LanguageToastWindow : Window
{
    private const int WidthDips = 214;
    private const int HeightDips = 66;

    /// <summary>Отступ от правого края рабочей области.</summary>
    private const int MarginDips = 12;

    private const int OffscreenX = -30000;
    private const int OffscreenY = -30000;
    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(1450);

    private readonly Border _root;
    private readonly TextBlock _code;
    private readonly TextBlock _name;
    private readonly StackPanel _text;
    private readonly ThemeApplicator _themes;
    private readonly DispatcherQueueTimer _timer;
    private readonly nint _hwnd;

    private RectInt32 _target;
    private bool _visible;
    private bool _dismissing;
    private bool _closed;
    private bool _preloaded;

    public LanguageToastWindow(ThemeApplicator themes)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));

        _code = new TextBlock
        {
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _name = new TextBlock
        {
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _text = new StackPanel
        {
            Spacing = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _text.Children.Add(_code);
        _text.Children.Add(_name);

        _root = new Border
        {
            Width = WidthDips,
            Height = HeightDips,
            Padding = new Thickness(16, 8, 16, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = _text,
        };

        Content = _root;
        AppWindow.IsShownInSwitchers = false;
        Title = "Glaze Shell — Раскладка";

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd);
        OverlayWindow.SetNonActivating(_hwnd, true);
        OverlayWindow.UseRoundedCorners(_hwnd);

        // Backdrop создаётся один раз: пересоздание на каждом показе перезапускало
        // подключение Acrylic, и первый кадр появлялся плотным.
        var backdrop = _themes.CreatePanelBackdrop(PanelSurface.TopBar) as PanelBackdrop;
        SystemBackdrop = backdrop;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = HoldTime;
        _timer.Tick += OnTick;

        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _timer.Tick -= OnTick;
            backdrop?.Dispose();
        };
    }

    /// <summary>
    /// Прогревает окно вне экрана: XAML и Acrylic подключаются до первого показа,
    /// поэтому плашка раскрывается сразу со стеклом.
    /// </summary>
    public void Prewarm(double scale)
    {
        if (_closed || _preloaded)
        {
            return;
        }

        _preloaded = true;
        _root.Opacity = 0;

        var width = Math.Max(1, (int)Math.Round(WidthDips * scale));
        var height = Math.Max(1, (int)Math.Round(HeightDips * scale));
        AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, width, height));
        OverlayWindow.ShowWithoutActivation(_hwnd);
    }

    /// <param name="topOffsetDips">
    /// Верх плашки в DIP от края монитора: под открытой панелью верхней полосы,
    /// чтобы плашка не оказывалась за её окном.
    /// </param>
    public void ShowLanguage(string code, string name, MonitorInfo monitor, double topOffsetDips) =>
        ShowStatus(code, name, monitor, topOffsetDips, centered: false);

    public void ShowDesktop(Guid id, string name, MonitorInfo monitor, double topOffsetDips)
    {
        _ = VirtualDesktopStrip.PlaceWindowOnDesktop(_hwnd, id);
        ShowStatus(string.Empty, name, monitor, topOffsetDips, centered: true);
    }

    private void ShowStatus(string code, string name, MonitorInfo monitor, double topOffsetDips, bool centered)
    {
        if (_closed)
        {
            return;
        }

        _root.Background = (Brush)Application.Current.Resources["GlazeTopBarGlassBrush"];
        _root.BorderBrush = (Brush)Application.Current.Resources["GlazeBorderBrush"];
        _code.Foreground = (Brush)Application.Current.Resources["GlazeGlassTextPrimaryBrush"];
        _name.Foreground = (Brush)Application.Current.Resources["GlazeGlassTextSecondaryBrush"];
        _code.Text = code;
        _name.Text = name;
        _code.Visibility = centered ? Visibility.Collapsed : Visibility.Visible;
        _text.HorizontalAlignment = centered ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _name.HorizontalAlignment = centered ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _name.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right;
        _name.FontSize = centered ? 15 : 11.5;
        _name.FontWeight = centered ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

        var scale = monitor.ScaleFactor;
        var area = monitor.Bounds;
        var right = area.X + area.Width - (int)Math.Round(MarginDips * scale);
        var top = area.Y + (int)Math.Round(Math.Max(0, topOffsetDips) * scale);
        var width = (int)Math.Round(WidthDips * scale);
        var height = (int)Math.Round(HeightDips * scale);
        _target = new RectInt32(centered ? area.X + (area.Width - width) / 2 : right - width, top, width, height);
        PopupAnchorX = _target.X;
        _themes.ApplyToast(this, _root, _target, _visible);
        if (centered) _name.Foreground = _code.Foreground;
        AppWindow.MoveAndResize(_target);

        if (centered || !_visible || _dismissing)
        {
            TopBarPopupMotion.Show(_root, _themes.ReduceMotion);
        }
        _dismissing = false;
        _visible = true;
        _timer.Stop();
        OverlayWindow.ShowWithoutActivation(_hwnd);
        _timer.Start();
    }

    /// <summary>
    /// Верхняя панель сдвинулась по вертикали: плашка едет вместе с ней тем же шагом,
    /// поэтому при автоскрытии не остаётся висеть отдельно от полосы.
    /// </summary>
    internal RectInt32? PopupBounds => _visible ? _target : null;

    internal int PopupAnchorX { get; private set; }

    public void ShiftBy(int deltaPixels, int deltaX = 0)
    {
        if (_closed || !_visible || (deltaPixels == 0 && deltaX == 0))
        {
            return;
        }

        var position = AppWindow.Position;
        AppWindow.Move(new PointInt32(position.X + deltaX, position.Y + deltaPixels));

        _target = new RectInt32(_target.X + deltaX, _target.Y + deltaPixels, _target.Width, _target.Height);
    }

    public void Dismiss()
    {
        if (_closed || !_visible || _dismissing)
        {
            return;
        }

        _timer.Stop();
        _dismissing = true;
        TopBarPopupMotion.Hide(_root, _themes.ReduceMotion, () =>
        {
            _dismissing = false;
            _visible = false;
            if (!_closed) AppWindow.Hide();
        });
    }

    private void OnTick(DispatcherQueueTimer sender, object args) => Dismiss();
}
