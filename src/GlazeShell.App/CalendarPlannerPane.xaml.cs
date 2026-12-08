using System.Diagnostics;
using System.Globalization;
using GlazeShell.Core.Calendar;
using GlazeShell.Core.Configuration;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class CalendarPlannerPane : UserControl
{
    private static readonly CultureInfo CalendarCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string[] Kinds = ["Событие", "Задача", "Заметка"];
    private static readonly string[] Categories = ["Личное", "Работа", "Учёба", "Здоровье", "Другое"];
    private static readonly string[] Repeats = ["Без повтора", "Каждый день", "По будням", "Каждую неделю", "Каждый месяц", "Каждый год"];
    private static readonly string[] ReminderLabels = ["Нет", "В момент начала", "За 5 минут", "За 15 минут",
        "За 30 минут", "За час", "За день"];
    private static readonly int?[] ReminderValues = [null, 0, 5, 15, 30, 60, 1440];
    private static readonly string[] DateFormats = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"];
    private static readonly string[] TimeFormats = ["H:mm", "HH:mm"];
    private readonly DispatcherQueueTimer _reminderTimer;
    private CalendarPlannerStore? _store;
    private IReadOnlyList<PlannerEntry> _entries = [];
    private IReadOnlyList<PlannerReminder> _reminders = [];
    private DateOnly _selectedDate = Today;
    private DateOnly _month = FirstOfMonth(Today);
    private PlannerEntry? _editing;
    private bool _ready;
    private bool _open;
    private bool _loaded;
    private bool _loadPending;
    private bool _readOnly;
    private bool _deleteConfirmed;
    private bool _plannerExpanded;
    private readonly UiFrameLoop _plannerMotion;
    private long _plannerTransitionStart;
    private double _plannerStartProgress;

    internal event Action? PopupHeightChanged;

    internal Func<bool>? PrefersReducedMotion { get; set; }

    public CalendarPlannerPane()
    {
        InitializeComponent();
        KindPicker.ItemsSource = Kinds;
        CategoryPicker.ItemsSource = Categories;
        RepeatPicker.ItemsSource = Repeats;
        ReminderPicker.ItemsSource = ReminderLabels;
        ViewPicker.SelectedIndex = 0;
        _reminderTimer = DispatcherQueue.CreateTimer();
        _reminderTimer.Interval = TimeSpan.FromSeconds(30);
        _reminderTimer.Tick += (_, _) => RenderReminders();
        _plannerMotion = new UiFrameLoop(DispatcherQueue, AdvancePlannerTransition);
        Unloaded += (_, _) =>
        {
            _reminderTimer.Stop();
            _plannerMotion.Stop();
        };
        CalendarContent.SizeChanged += (_, _) => PopupHeightChanged?.Invoke();
        _ready = true;
        Render();
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-((int)date.DayOfWeek + 6) % 7);
    private int ViewMode => PlannerViewport.Visibility == Visibility.Visible ? Math.Max(0, ViewPicker.SelectedIndex) : 0;

    internal void Configure(string? dataDirectory)
    {
        _store = new CalendarPlannerStore(dataDirectory ?? UserDataPaths.GetRootDirectory(GlazeShellConfiguration.CreateDefault()));
    }

    internal void SetOpen(bool visible)
    {
        _open = visible;
        if (!visible)
        {
            _reminderTimer.Stop();
            _plannerMotion.Stop();
            return;
        }

        QueuePlannerLoad();

        _plannerMotion.Stop();
        _plannerExpanded = false;
        AutomationProperties.SetName(PlannerToggle, "Развернуть планировщик");
        FinishPlannerTransition(false);
        _reminderTimer.Start();
        _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_open && !_plannerExpanded)
            {
                _ = CalendarScroll.ChangeView(null, 0, null, disableAnimation: true);
                _ = PlannerToggle.Focus(FocusState.Programmatic);
            }
        });
    }

    private void QueuePlannerLoad()
    {
        if (_loaded || _loadPending) return;
        if (_store is null) Configure(null);
        _loadPending = true;
        AddButton.IsEnabled = false;
        _ = LoadPlannerAsync(_store!);
    }

    private async Task LoadPlannerAsync(CalendarPlannerStore store)
    {
        var result = await Task.Run(store.Load).ConfigureAwait(false);
        _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(_store, store)) return;
            _loadPending = false;
            _loaded = true;
            _entries = result.Entries;
            _readOnly = result.Error is not null;
            AddButton.IsEnabled = !_readOnly;
            if (result.Error is { } error) ShowStatus(error + " Данные оставлены без изменений.");
            if (_open) Render();
        });
    }

    private void OnTogglePlanner(object sender, RoutedEventArgs args)
    {
        if (!_open) return;
        _plannerExpanded = !_plannerExpanded;
        var expanded = _plannerExpanded;
        AutomationProperties.SetName(PlannerToggle, expanded ? "Свернуть планировщик" : "Развернуть планировщик");

        if (expanded && PlannerViewport.Visibility != Visibility.Visible)
        {
            PlannerViewport.Visibility = Visibility.Visible;
            Render();
        }
        else if (!expanded)
        {
            _ = PlannerToggle.Focus(FocusState.Programmatic);
        }
        PlannerViewport.IsHitTestVisible = expanded;

        _plannerStartProgress = PlannerViewport.Progress;
        _plannerTransitionStart = Stopwatch.GetTimestamp();
        if (PrefersReducedMotion?.Invoke() == true || _plannerStartProgress == (expanded ? 1 : 0))
        {
            _plannerMotion.Stop();
            FinishPlannerTransition(expanded);
            PopupHeightChanged?.Invoke();
            return;
        }

        _plannerMotion.Start();
        PopupHeightChanged?.Invoke();
    }

    private void AdvancePlannerTransition()
    {
        var target = _plannerExpanded ? 1.0 : 0.0;
        var duration = (_plannerExpanded ? 270 : 220) * Math.Max(0.25, Math.Abs(target - _plannerStartProgress));
        var elapsed = UiFrameLoop.Progress(_plannerTransitionStart, duration);
        if (elapsed < 1)
        {
            SetPlannerProgress(_plannerStartProgress + (target - _plannerStartProgress) * UiFrameLoop.Ease(elapsed));
        }
        else
        {
            _plannerMotion.Stop();
            FinishPlannerTransition(_plannerExpanded);
        }
        PopupHeightChanged?.Invoke();
    }

    private void SetPlannerProgress(double progress)
    {
        PlannerViewport.Progress = progress;
        PlannerSection.Opacity = progress;
        PlannerChevron.Angle = 180 * progress;
    }

    private void FinishPlannerTransition(bool expanded)
    {
        SetPlannerProgress(expanded ? 1 : 0);
        PlannerViewport.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        PlannerViewport.IsHitTestVisible = expanded;
        if (!expanded) Render();
    }

    internal double MeasurePopupContent(double width)
    {
        CalendarContent.Measure(new Size(width, double.PositiveInfinity));
        return CalendarContent.DesiredSize.Height;
    }


    private void OnPrevious(object sender, RoutedEventArgs args) => MovePeriod(-1);
    private void OnNext(object sender, RoutedEventArgs args) => MovePeriod(1);
    private void OnToday(object sender, RoutedEventArgs args) => SelectDate(Today);
    private void OnViewChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready) Render();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (_ready)
        {
            RenderAgenda();
            _ = DispatcherQueue.TryEnqueue(() => Theming.ThemeApplicator.RefreshLocalText(this));
        }
    }

    private void MovePeriod(int direction)
    {
        if ((direction < 0 && _selectedDate.Year <= 1900 && _selectedDate.Month == 1) ||
            (direction > 0 && _selectedDate.Year >= 9998 && _selectedDate.Month == 12)) return;
        SelectDate(ViewMode == 1 ? _selectedDate.AddDays(direction * 7) :
            ViewMode == 2 ? _selectedDate.AddDays(direction * 30) : _selectedDate.AddMonths(direction));
    }

    private void SelectDate(DateOnly date)
    {
        if (date.Year is < 1900 or >= 9999) return;
        _selectedDate = date;
        _month = FirstOfMonth(date);
        Render();
    }

    private void Render()
    {
        if (!_ready) return;
        var week = WeekStart(_selectedDate);
        HeaderText.Text = ViewMode == 1 ? $"{week.ToString("d MMM", CalendarCulture)} — {week.AddDays(6).ToString("d MMM yyyy", CalendarCulture)}"
            : CalendarCulture.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy", CalendarCulture));
        SelectedDateText.Text = _selectedDate == Today ? $"Сегодня · {Today.ToString("d MMMM", CalendarCulture)}"
            : _selectedDate.ToString("dddd, d MMMM", CalendarCulture);
        RenderDays(week);
        if (PlannerViewport.Visibility == Visibility.Visible) RenderAgenda();
        RenderReminders();
        _ = DispatcherQueue.TryEnqueue(() => Theming.ThemeApplicator.RefreshLocalText(this));
    }

    private void RenderDays(DateOnly week)
    {
        DayGrid.Children.Clear();
        DayGrid.RowDefinitions.Clear();
        DayGrid.ColumnDefinitions.Clear();
        var rows = ViewMode == 1 ? 1 : MonthCalendar.WeekCount;
        for (var column = 0; column < 7; column++)
        {
            DayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var row = 0; row <= rows; row++)
        {
            DayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var dayNames = CalendarCulture.DateTimeFormat.AbbreviatedDayNames;
        for (var column = 0; column < 7; column++)
        {
            var label = new TextBlock
            {
                Text = dayNames[(column + 1) % 7].ToUpper(CalendarCulture),
                FontSize = 11,
                Foreground = Color("GlazePopoverSecondary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 5),
            };
            Grid.SetColumn(label, column);
            DayGrid.Children.Add(label);
        }

        var first = ViewMode == 1 ? week : MonthCalendar.Create(_month, Today).FirstVisibleDate;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < 7; column++)
            {
                var day = first.AddDays(row * 7 + column);
                var count = _entries.Count(entry => !entry.Completed && PlannerSchedule.OccursOn(entry, day));
                var label = new TextBlock
                {
                    Text = day.Day.ToString(CalendarCulture),
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = Color(day.Month == _month.Month ? "GlazePopoverPrimary" : "GlazePopoverSecondary"),
                };
                var indicator = new TextBlock
                {
                    Text = count == 0 ? "" : count <= 3 ? new string('•', count) : "•••",
                    FontSize = 8,
                    Foreground = Color("GlazePopoverAccent"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                };
                label.VerticalAlignment = VerticalAlignment.Center;
                var face = new Grid();
                face.Children.Add(label);
                face.Children.Add(indicator);
                var button = new Button
                {
                    Content = face,
                    Height = 34,
                    MinWidth = 0,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(day == _selectedDate || day == Today ? 1 : 0),
                    BorderBrush = Color("GlazePopoverAccent"),
                    Background = day == _selectedDate ? Color("GlazePopoverSelected") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(1),
                };
                var description = count == 0 ? day.ToString("D", CalendarCulture)
                    : $"{day.ToString("D", CalendarCulture)} · записей: {count}";
                AutomationProperties.SetName(button, description);
                ToolTipService.SetToolTip(button, description);
                button.Click += (_, _) => SelectDate(day);
                Grid.SetRow(button, row + 1);
                Grid.SetColumn(button, column);
                DayGrid.Children.Add(button);
            }
        }
    }

    private void RenderAgenda()
    {
        if (!_ready) return;
        AgendaItems.Children.Clear();
        var query = SearchBox.Text.Trim();
        if (query.Length > 0)
        {
            AgendaTitle.Text = "Результаты поиска";
            var matches = _entries.Where(entry => Matches(entry, query))
                .OrderByDescending(entry => entry.StartDate).ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)
                .Take(60).ToArray();
            AgendaHint.Text = matches.Length == 0 ? "Ничего не найдено." : "По названию, заметкам и категории.";
            AgendaHint.Visibility = Visibility.Visible;
            foreach (var item in matches) AddAgendaItem(item, item.StartDate, showDate: true);
            return;
        }

        AgendaTitle.Text = ViewMode switch { 1 => "Эта неделя", 2 => "Ближайшие 30 дней", _ => "В этот день" };
        var first = ViewMode == 1 ? WeekStart(_selectedDate) : _selectedDate;
        var count = ViewMode switch { 1 => 7, 2 => 30, _ => 1 };
        var displayed = 0;
        for (var index = 0; index < count && displayed < 60; index++)
        {
            var day = first.AddDays(index);
            var items = _entries.Where(entry => PlannerSchedule.OccursOn(entry, day))
                .OrderBy(entry => entry.Completed).ThenBy(entry => entry.StartTime).ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase);
            var firstItem = true;
            foreach (var item in items)
            {
                if (displayed >= 60) break;
                if (firstItem && count > 1)
                {
                    AgendaItems.Children.Add(new TextBlock
                    {
                        Text = day.ToString("ddd, d MMMM", CalendarCulture),
                        Margin = new Thickness(0, 4, 0, 0),
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = Color("GlazePopoverAccent"),
                    });
                }

                firstItem = false;
                AddAgendaItem(item, day, showDate: false);
                displayed++;
            }
        }

        AgendaHint.Text = displayed == 0 ? "Пока ничего. Нажмите «Добавить», чтобы запланировать событие или сохранить заметку." :
            displayed == 60 ? "Показаны первые 60 записей. Уточните период или воспользуйтесь поиском." : "";
        AgendaHint.Visibility = AgendaHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool Matches(PlannerEntry entry, string query)
    {
        var comparison = CalendarCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return comparison.IndexOf(entry.Title, query, options) >= 0 ||
            comparison.IndexOf(entry.Details, query, options) >= 0 ||
            comparison.IndexOf(Categories[(int)entry.Category], query, options) >= 0;
    }

    private void AddAgendaItem(PlannerEntry entry, DateOnly day, bool showDate)
    {
        var tile = new Grid { ColumnSpacing = 6 };
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (entry.Kind == PlannerEntryKind.Task)
        {
            var completion = new CheckBox
            {
                IsChecked = entry.Completed,
                IsEnabled = !_readOnly,
                MinWidth = 30,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(completion, $"Выполнено: {entry.Title}");
            completion.Click += (_, _) =>
            {
                if (!TrySave(ReplaceEntry(entry with { Completed = completion.IsChecked == true }), null))
                    completion.IsChecked = entry.Completed;
            };
            tile.Children.Add(completion);
        }

        var stack = new StackPanel { Spacing = 3, Opacity = entry.Completed ? 0.62 : 1 };
        var time = entry.Kind == PlannerEntryKind.Note ? "Заметка" : entry.StartTime is { } start &&
            (entry.StartDate == day || entry.Repeat != PlannerRepeat.None) ? start.ToString("HH:mm", CalendarCulture) :
            entry.Kind == PlannerEntryKind.Task ? "Задача" : "Весь день";
        if (entry.StartTime is not null && entry.EndTime is { } end &&
            (entry.EndDate == day || entry.Repeat != PlannerRepeat.None) && entry.StartDate == entry.EndDate)
            time += "–" + end.ToString("HH:mm", CalendarCulture);
        if (showDate) time = day.ToString("d MMM", CalendarCulture) + " · " + time;
        if (entry.Repeat != PlannerRepeat.None) time += " · ↻";

        stack.Children.Add(new TextBlock
        {
            Text = time + " · " + Categories[(int)entry.Category],
            FontSize = 10,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Color("GlazePopoverAccent"),
        });
        stack.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Color("GlazePopoverPrimary"),
        });
        if (entry.Details.Length > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = entry.Details.Replace('\r', ' ').Replace('\n', ' '),
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Color("GlazePopoverSecondary"),
            });
        }

        var button = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Color("GlazePopoverBorder"),
            Background = Color("GlazePopoverElevated"),
            Padding = new Thickness(9, 6, 9, 6),
        };
        AutomationProperties.SetName(button, $"{entry.Title}. {time}");
        button.Click += (_, _) => ShowEditor(entry);
        Grid.SetColumn(button, 1);
        tile.Children.Add(button);
        AgendaItems.Children.Add(tile);
    }

    private void OnAdd(object sender, RoutedEventArgs args)
    {
        if (EditorFace.Visibility == Visibility.Visible) return;
        ShowEditor(null);
    }

    private void ShowEditor(PlannerEntry? entry)
    {
        _editing = entry;
        _deleteConfirmed = false;
        EditorTitle.Text = entry is null ? "Новая запись" : "Редактирование";
        TitleInput.Text = entry?.Title ?? "";
        DetailsInput.Text = entry?.Details ?? "";
        KindPicker.SelectedIndex = (int)(entry?.Kind ?? PlannerEntryKind.Event);
        CategoryPicker.SelectedIndex = (int)(entry?.Category ?? PlannerCategory.Personal);
        StartDateInput.Text = FormatDate(entry?.StartDate ?? _selectedDate);
        EndDateInput.Text = entry is { } existing && existing.EndDate != existing.StartDate ? FormatDate(existing.EndDate) : "";
        StartTimeInput.Text = entry?.StartTime?.ToString("HH:mm", CalendarCulture) ?? "";
        EndTimeInput.Text = entry?.EndTime?.ToString("HH:mm", CalendarCulture) ?? "";
        RepeatPicker.SelectedIndex = (int)(entry?.Repeat ?? PlannerRepeat.None);
        RepeatUntilInput.Text = entry?.RepeatUntil is { } until ? FormatDate(until) : "";
        ReminderPicker.SelectedIndex = Array.IndexOf(ReminderValues, entry?.ReminderMinutes);
        CompletedInput.IsChecked = entry?.Completed == true;
        DeleteButton.Content = "Удалить";
        DeleteButton.Visibility = entry is null || _readOnly ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = !_readOnly;
        AgendaFace.Visibility = Visibility.Collapsed;
        EditorFace.Visibility = Visibility.Visible;
        UpdateEditorFields();
        if (!_readOnly) ShowStatus(null);
        _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_open && EditorFace.Visibility == Visibility.Visible)
                _ = TitleInput.Focus(FocusState.Programmatic);
        });
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready) UpdateEditorFields();
    }

    private void UpdateEditorFields()
    {
        var kind = (PlannerEntryKind)Math.Max(0, KindPicker.SelectedIndex);
        RepeatFields.Visibility = kind == PlannerEntryKind.Event ? Visibility.Visible : Visibility.Collapsed;
        TimeFields.Visibility = kind == PlannerEntryKind.Note ? Visibility.Collapsed : Visibility.Visible;
        ReminderPicker.Visibility = TimeFields.Visibility;
        CompletedInput.Visibility = kind == PlannerEntryKind.Task ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSave(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(TitleInput.Text))
        {
            ShowStatus("Добавьте название.");
            return;
        }

        if (!TryDate(StartDateInput.Text, out var start) || !TryOptionalDate(EndDateInput.Text, out var optionalEnd))
        {
            ShowStatus("Укажите дату в формате дд.мм.гггг.");
            return;
        }

        var kind = (PlannerEntryKind)Math.Max(0, KindPicker.SelectedIndex);
        var end = optionalEnd ?? start;
        TimeOnly? startTime = null;
        TimeOnly? endTime = null;
        if (kind != PlannerEntryKind.Note &&
            (!TryOptionalTime(StartTimeInput.Text, out startTime) || !TryOptionalTime(EndTimeInput.Text, out endTime)))
        {
            ShowStatus("Укажите время в формате чч:мм или оставьте поле пустым.");
            return;
        }

        var repeat = kind == PlannerEntryKind.Event ? (PlannerRepeat)Math.Max(0, RepeatPicker.SelectedIndex) : PlannerRepeat.None;
        DateOnly? until = null;
        if (repeat != PlannerRepeat.None && !TryOptionalDate(RepeatUntilInput.Text, out until))
        {
            ShowStatus("Укажите корректную дату окончания повтора.");
            return;
        }

        var reminder = kind == PlannerEntryKind.Note ? null : ReminderValues[Math.Max(0, ReminderPicker.SelectedIndex)];
        var entry = new PlannerEntry(_editing?.Id ?? Guid.NewGuid(), TitleInput.Text.Trim(), DetailsInput.Text.Trim(),
            kind, (PlannerCategory)Math.Max(0, CategoryPicker.SelectedIndex), start, end, startTime, endTime, repeat, until, reminder,
            _editing is { } old && old.StartDate == start && old.StartTime == startTime && old.ReminderMinutes == reminder &&
                old.Repeat == repeat ? old.ReminderAcknowledgedDate : null,
            kind == PlannerEntryKind.Task && CompletedInput.IsChecked == true);
        if (!entry.IsValid())
        {
            ShowStatus(repeat != PlannerRepeat.None ? "Повтор доступен для однодневного события. Конец повтора не может быть раньше начала." :
                "Конец не может быть раньше начала. Для времени «До» сначала задайте время «С».");
            return;
        }

        if (TrySave(ReplaceEntry(entry), "Сохранено."))
        {
            HideEditor();
            SelectDate(start);
        }
    }

    private void OnCancelEdit(object sender, RoutedEventArgs args)
    {
        HideEditor();
        if (!_readOnly) ShowStatus(null);
    }

    private void OnDelete(object sender, RoutedEventArgs args)
    {
        if (_editing is not { } entry) return;
        if (!_deleteConfirmed)
        {
            _deleteConfirmed = true;
            DeleteButton.Content = "Удалить точно";
            ShowStatus("Удаление уберёт запись, а у события с повтором всю серию.");
            return;
        }

        if (TrySave(_entries.Where(item => item.Id != entry.Id).ToArray(), "Запись удалена.")) HideEditor();
    }

    private void HideEditor()
    {
        EditorFace.Visibility = Visibility.Collapsed;
        AgendaFace.Visibility = Visibility.Visible;
        _editing = null;
        _deleteConfirmed = false;
    }

    private PlannerEntry[] ReplaceEntry(PlannerEntry entry) =>
        [.. _entries.Where(item => item.Id != entry.Id), entry];

    private bool TrySave(PlannerEntry[] entries, string? status)
    {
        if (!_loaded || _readOnly || _store is null) return false;
        if (entries.Length > CalendarPlannerStore.EntryLimit)
        {
            ShowStatus($"В календаре не больше {CalendarPlannerStore.EntryLimit} записей. Удалите ненужные записи.");
            return false;
        }

        try
        {
            _store.Save(entries);
        }
        catch (PersistenceException)
        {
            ShowStatus("Не удалось записать календарь. Предыдущие данные не изменены.");
            return false;
        }

        _entries = entries;
        ShowStatus(status);
        Render();
        return true;
    }

    private void RenderReminders()
    {
        if (!_ready) return;
        _reminders = PlannerSchedule.DueReminders(_entries, DateTime.Now);
        ReminderPanel.Visibility = _reminders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ReminderBadge.Visibility = ReminderPanel.Visibility;
        ReminderBadge.Text = _reminders.Count == 0 ? "" : $"Напоминания: {_reminders.Count}";
        if (_reminders.Count > 0)
        {
            var first = _reminders[0];
            var remaining = _reminders.Count - 1;
            var time = first.DueAt.ToString("HH:mm", CalendarCulture);
            ReminderText.Text = remaining == 0 ? $"{time} · {first.Entry.Title}" :
                $"{time} · {first.Entry.Title} · ещё {remaining}";
        }
    }

    private void OnAcknowledge(object sender, RoutedEventArgs args)
    {
        if (_reminders.Count == 0) return;
        _ = TrySave(PlannerSchedule.AcknowledgeReminder(_entries, _reminders[0]), null);
    }

    private void ShowStatus(string? status)
    {
        StatusText.Text = status ?? "";
        StatusText.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string FormatDate(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    private static bool TryDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text.Trim(), DateFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date) && date.Year is >= 1900 and <= 9998;

    private static bool TryOptionalDate(string text, out DateOnly? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!TryDate(text, out var value)) return false;
        result = value;
        return true;
    }

    private static bool TryOptionalTime(string text, out TimeOnly? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!TimeOnly.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None,
            out var value)) return false;
        result = value;
        return true;
    }

    private Brush Color(string key) => (Brush)Resources[key];
}
