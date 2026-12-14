using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using GlazeShell.Core.Settings;
using System.ComponentModel;
using Windows.Graphics;

namespace GlazeShell.App;

/// <summary>
/// Окно настроек (I1, базовый слайс): одиночное окно с сайдбаром страниц и панелью настроек.
/// Создаётся из главного окна кнопкой «Настройки» и переиспользуется, чтобы не плодить окна.
/// Настройки применяются вживую через <see cref="ISettingsManager"/>.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const int DefaultWidth = 880;
    private const int DefaultHeight = 680;

    private readonly ThemeApplicator _themes;
    private readonly ISettingsManager _groupSettings;
    private readonly IApplicationManager? _appCatalog;
    private readonly IDisposable _settingsChanged;
    private readonly TranslateTransform _pageOffset = new();
    private Storyboard? _pageMotion;

    public SettingsWindow(ISettingsManager settings, IEventManager events, ThemeApplicator themes,
        IApplicationManager? appCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);

        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _groupSettings = settings;
        _appCatalog = appCatalog;
        ViewModel = new SettingsViewModel(settings, events);

        InitializeComponent();
        SettingsPageBody.RenderTransform = _pageOffset;
        Title = "Настройки Glaze Shell";

        _themes.ApplyFromSettings(Root);
        _themes.ApplyTitleBar(this);
        var applied = settings.GetSettings();
        _settingsChanged = events.Subscribe<SettingsChanged>(change =>
        {
            void Refresh()
            {
                var current = settings.GetSettings();
                var impact = SettingsImpacts.Between(applied, current);
                applied = current;
                if ((impact & (SettingsImpact.Palette | SettingsImpact.Motion | SettingsImpact.TopBarMaterial |
                    SettingsImpact.DockMaterial | SettingsImpact.StartMaterial)) == 0) return;
                _themes.ApplyFromSettings(Root);
                if (impact.HasFlag(SettingsImpact.Palette)) _themes.ApplyTitleBar(this);
                if (_themes.ReduceMotion) StopPageMotion();
            }
            if (DispatcherQueue.HasThreadAccess) Refresh();
            else _ = DispatcherQueue.TryEnqueue(Refresh);
        });
        ViewModel.PropertyChanged += OnPageChanged;
        Root.Loaded += (_, _) => AnimatePage();

        AppWindow.Resize(new SizeInt32(DefaultWidth, DefaultHeight));
        Closed += OnClosed;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SettingsViewModel.SelectedPage)) return;
        _ = SettingsPageScroll.ChangeView(null, 0, null, disableAnimation: true);
        AnimatePage();
    }

    private void AnimatePage()
    {
        if (!SettingsPageBody.IsLoaded) return;
        StopPageMotion();
        if (_themes.ReduceMotion) return;
        var time = TimeSpan.FromMilliseconds(165);
        var fade = new DoubleAnimation { From = 0.84, To = 1, Duration = time, FillBehavior = FillBehavior.Stop };
        var move = new DoubleAnimation
        {
            From = 5, To = 0, Duration = time, FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, SettingsPageBody);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(move, _pageOffset);
        Storyboard.SetTargetProperty(move, "Y");
        var motion = new Storyboard();
        motion.Children.Add(fade);
        motion.Children.Add(move);
        _pageMotion = motion;
        motion.Begin();
    }

    private void StopPageMotion()
    {
        _pageMotion?.Stop();
        _pageMotion = null;
    }

    private void OnResetPageClick(object sender, RoutedEventArgs e) => ViewModel.ResetSelectedPage();

    private void OnTouchpadSettingsClick(object sender, RoutedEventArgs e) =>
        ShellTargets.Open("ms-settings:devices-touchpad");

    private void OnClosed(object sender, WindowEventArgs args)
    {
        StopPageMotion();
        ViewModel.PropertyChanged -= OnPageChanged;
        _settingsChanged.Dispose();
        ViewModel.Dispose();
    }
}
