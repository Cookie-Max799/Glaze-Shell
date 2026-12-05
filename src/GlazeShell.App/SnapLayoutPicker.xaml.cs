using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class SnapLayoutPicker : UserControl
{
    private sealed class Tile(Grid target, Border petal, Border halo, Border fill, int layout)
    {
        internal readonly Grid Target = target;
        internal readonly Border Petal = petal;
        internal readonly Border Halo = halo;
        internal readonly Border Fill = fill;
        internal readonly int Layout = layout;
        internal readonly CompositeTransform Transform = new();
        internal readonly CompositeTransform FillTransform = new();
        internal double Emphasis;
    }

    private readonly UiFrameLoop _motion;
    private readonly CompositeTransform _backdropMotion = new();
    private readonly Tile[] _tiles;
    private long _lastFrame;
    private double _progress;
    private bool _visible;
    private bool _reduceMotion;
    private bool _useFixedBackdrop;
    private int? _highlighted;
    private Action? _closed;
    internal event Action<int>? LayoutInvoked;

    public SnapLayoutPicker()
    {
        InitializeComponent();
        _motion = new UiFrameLoop(DispatcherQueue, RenderFrame);
        _tiles =
        [
            new(LeftTarget, LeftPetal, LeftHalo, LeftFill, -1),
            new(FullTarget, FullPetal, FullHalo, FullFill, 0),
            new(RightTarget, RightPetal, RightHalo, RightFill, 1),
        ];
        PickerBackdrop.RenderTransformOrigin = new Point(0.5, 0);
        PickerBackdrop.RenderTransform = _backdropMotion;
        foreach (var tile in _tiles) Link(tile);
        Paint();
        Unloaded += (_, _) => _motion.Stop();
    }

    internal int? GetLayoutAt(Point point)
    {
        foreach (var tile in _tiles)
        {
            // Targets never scale or translate; only the non-interactive artwork inside them does.
            var bounds = tile.Target.TransformToVisual(this)
                .TransformBounds(new Rect(0, 0, tile.Target.ActualWidth, tile.Target.ActualHeight));
            if (bounds.Contains(point)) return tile.Layout;
        }
        return null;
    }

    internal void Reveal(bool reduceMotion, bool fixedBackdrop = false)
    {
        _closed = null; // Reversing a close must not collapse the now visible picker.
        _visible = true;
        _reduceMotion = reduceMotion;
        _useFixedBackdrop = fixedBackdrop;
        if (fixedBackdrop)
        {
            // The standalone HWND has no transparent client backing.
            PickerBackdrop.Background = (Brush)Application.Current.Resources["GlazePanelCardBrush"];
        }
        StartMotion();
    }

    internal void Conceal(bool reduceMotion, Action completed)
    {
        _visible = false;
        _reduceMotion = reduceMotion;
        _closed = completed;
        _highlighted = null;
        StartMotion();
    }

    internal void Reset()
    {
        _closed = null;
        _motion.Stop();
        _visible = false;
        _progress = 0;
        _highlighted = null;
        foreach (var tile in _tiles) tile.Emphasis = 0;
        Paint();
    }

    internal void Highlight(int? layout)
    {
        if (_highlighted == layout) return;
        _highlighted = layout;
        StartMotion();
    }

    private void StartMotion()
    {
        if (_reduceMotion)
        {
            _progress = _visible ? 1 : 0;
            foreach (var tile in _tiles) tile.Emphasis = _highlighted == tile.Layout ? 1 : 0;
            Paint();
            FinishMotion();
            return;
        }

        if (_motion.IsRunning) return;
        _lastFrame = Stopwatch.GetTimestamp();
        Paint();
        _motion.Start();
    }

    private void RenderFrame()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds;
        _lastFrame = now;
        _progress = Step(_progress, _visible ? 1 : 0, elapsed / (_visible ? 325 : 185));
        var pending = _progress != (_visible ? 1 : 0);
        foreach (var tile in _tiles)
        {
            var end = _highlighted == tile.Layout ? 1d : 0d;
            tile.Emphasis = Step(tile.Emphasis, end, elapsed / (end == 1 ? 135 : 160));
            pending |= tile.Emphasis != end;
        }
        Paint();
        if (!pending) FinishMotion();
    }

    private void Paint()
    {
        var shell = EaseOut(_progress);
        PickerBackdrop.Opacity = _useFixedBackdrop ? 1 : Math.Clamp(_progress * 2.4, 0, 1);
        _backdropMotion.ScaleX = _useFixedBackdrop ? 1 : 0.18 + 0.82 * shell;
        _backdropMotion.ScaleY = _useFixedBackdrop ? 1 : 0.26 + 0.74 * shell;
        for (var i = 0; i < _tiles.Length; i++)
        {
            var tile = _tiles[i];
            // Center first, side petals open a fraction later. Each grows in its own hit target.
            var delay = i == 1 ? 0.04 : 0.14;
            var t = Math.Clamp((_progress - delay) / (1 - delay), 0, 1);
            var grow = EaseOut(t);
            var emphasis = EaseOut(tile.Emphasis);
            tile.Transform.ScaleX = (0.18 + 0.82 * grow) * (1 + 0.035 * emphasis);
            tile.Transform.ScaleY = (0.22 + 0.78 * grow) * (1 + 0.025 * emphasis);
            tile.Transform.TranslateY = -7 * (1 - grow) - 1.25 * emphasis;
            tile.Petal.Opacity = Math.Clamp(t * 3.2, 0, 1);
            tile.Halo.Opacity = emphasis;
            tile.Fill.Opacity = 0.73 + 0.27 * emphasis;
            tile.FillTransform.ScaleX = 0.85 + 0.15 * emphasis;
            tile.FillTransform.ScaleY = tile.FillTransform.ScaleX;
        }
    }

    private void FinishMotion()
    {
        _motion.Stop();
        var closed = _closed;
        _closed = null;
        closed?.Invoke();
    }

    private static double Step(double value, double target, double step) =>
        value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);

    private static double EaseOut(double value) => 1 - Math.Pow(1 - value, 3);

    private void Link(Tile tile)
    {
        tile.Petal.RenderTransformOrigin = new Point(0.5, 0.5);
        tile.Petal.RenderTransform = tile.Transform;
        tile.Fill.RenderTransformOrigin = new Point(tile.Layout == 0 ? 0.5 : tile.Layout < 0 ? 0 : 1, 0.5);
        tile.Fill.RenderTransform = tile.FillTransform;
        AutomationProperties.SetName(tile.Target, tile.Layout < 0 ? "Слева" : tile.Layout == 0 ? "Целиком" : "Справа");
        tile.Target.PointerEntered += (_, _) => { if (LayoutInvoked is not null) Highlight(tile.Layout); };
        tile.Target.PointerExited += (_, _) => { if (LayoutInvoked is not null) Highlight(null); };
        tile.Target.Tapped += (_, _) => LayoutInvoked?.Invoke(tile.Layout);
    }
}
