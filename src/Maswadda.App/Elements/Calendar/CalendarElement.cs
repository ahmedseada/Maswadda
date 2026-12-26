using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Models;
using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Calendar: a month or a week of the card's own events, and of other sources when the user turns them on.</summary>
public sealed class CalendarElementDefinition : ElementDefinition, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.Calendar;
    public override string DisplayName => "Calendar";
    public override string? SettingsKey => nameof(AppSettings.ShowOutlookCalendar);
    public override IReadOnlyList<CanvasItemType> Modes => TimerElementViewModel.TimeModes;
    public override IReadOnlyList<string> OtherNames => ["month", "week", "events", "schedule", "تقويم", "مواعيد"];
    public override string Description => "A month or week with its own events, repeats and alerts; it can also show reminders, dated tasks and Outlook";
    public override string BadgeColor => "#2563EB";
    public override string IconKey => "IconElementCalendar";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 22;
    public override Size DefaultSize => new(560, 460);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Calendar/CalendarElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => CalendarElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new CalendarElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new CalendarElementViewModel(this, model, services);

    /// <summary>What the calendar adds to other cards: a due date on task cards, and the way out of a reminder to files and Outlook.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        INotificationCenter notifications = context.Board.NotificationCenter;
        IServiceProvider? services = context.Board.AppServices;
        if (element.IsTask)
        {
            string label = element.TaskDueDate is { } due ? $"Due Date: {TaskDue.Format(due)}…" : "Due Date…";
            actions.Add(new ActionDescriptor("card.task.due", label, new AsyncRelayCommand(() => AskDueDateAsync(element, services, notifications), onError: ex => notifications.ReportCrash("Due Date", ex)))
            {
                Group = ActionGroups.Card, Order = 11, Placement = Menus, ToolTip = "When this task is due: it shows in the tasks list, and in calendars that show tasks"
            });
        }

        if (element is not ReminderElementViewModel reminder)
        {
            return;
        }

        actions.Add(new ActionDescriptor("reminder.ics", "Export as Calendar File…", new RelayCommand(
            () => _ = CalendarExchange.SaveAsync([CalendarExchange.Filled(reminder.ToCalendarEvent(), reminder)], reminder.Filled(reminder.Title), services, notifications), onError: ex => notifications.ReportCrash("Export Reminder", ex)))
        {
            Group = ActionGroups.Element, Order = 20, Placement = Menus, ToolTip = "Saves an .ics file for Outlook, Google Calendar and others"
        });
        if (CalendarExchange.IsOutlookOn(services))
        {
            actions.Add(new ActionDescriptor("reminder.outlook", "Add to Outlook", new AsyncRelayCommand(
                () => CalendarExchange.AddToOutlookAsync(CalendarExchange.Filled(reminder.ToCalendarEvent(), reminder), TimeZoneInfo.Local, services, notifications), onError: ex => notifications.ReportCrash("Add to Outlook", ex)))
            {
                Group = ActionGroups.Element, Order = 21, Placement = Menus, ToolTip = "Adds an appointment to your own calendar in classic Outlook. Nobody is invited and nothing is sent."
            });
        }
    }

    private static async Task AskDueDateAsync(CanvasItemViewModel card, IServiceProvider? services, INotificationCenter notifications)
    {
        if (card.Host is null || await card.Host.PromptAsync("Due Date", "A date like 2026-12-31 or 2026-12-31 14:30, or words like \"tomorrow\". Leave it empty for no date.",
                card.TaskDueDate is { } old ? TaskDue.Format(old) : string.Empty) is not { } words)
        {
            return;
        }

        ReadDate? due = TaskDue.Read(words, DateTime.Now);
        if (due is null && !string.IsNullOrWhiteSpace(words))
        {
            notifications.Publish("Not a clear date", $"\"{words.Trim()}\" was not understood. Write it as 2026-12-31 or 2026-12-31 14:30.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        await card.SetTaskDueDateAsync(due);
        (services?.GetService(typeof(ScheduledAlertService)) as ScheduledAlertService)?.RequestCheck();
    }
}

/// <summary>Agenda: the same events as a list under Overdue, Today, Tomorrow, This week and Later.</summary>
public sealed class AgendaElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Agenda;
    public override string DisplayName => "Agenda";
    public override string? SettingsKey => nameof(AppSettings.ShowOutlookCalendar);
    public override IReadOnlyList<CanvasItemType> Modes => TimerElementViewModel.TimeModes;
    public override IReadOnlyList<string> OtherNames => ["upcoming", "events", "schedule", "جدول أعمال", "مواعيد"];
    public override string Description => "A list of what comes next with its own events: overdue, today, tomorrow, this week, later; it can also show reminders, dated tasks and Outlook";
    public override string BadgeColor => "#0891B2";
    public override string IconKey => "IconElementAgenda";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 24;
    public override Size DefaultSize => new(340, 420);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Calendar/CalendarElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => CalendarElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new CalendarElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new AgendaElementViewModel(this, model, services);
}

/// <summary>One day of the Calendar card.</summary>
public sealed class CalendarDayViewModel : ObservableObject
{
    private bool _isSelected;

    public CalendarDayViewModel(DateTime date, bool isToday, bool isInMonth, IReadOnlyList<CalendarEntryViewModel> entries, string number)
    {
        Date = date;
        IsToday = isToday;
        IsInMonth = isInMonth;
        Entries = entries;
        Number = number;
    }

    public DateTime Date { get; }

    public string Number { get; }

    public bool IsToday { get; }

    public bool IsInMonth { get; }

    public IReadOnlyList<CalendarEntryViewModel> Entries { get; }

    /// <summary>How many there are; a small card can't show them all.</summary>
    public string CountText => Entries.Count > 1 ? Entries.Count.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>What the cell draws; the day panel lists them all.</summary>
    public IEnumerable<CalendarEntryViewModel> Shown => Entries.Take(12);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Calendar card: Month and Week.</summary>
public sealed class CalendarElementViewModel : CalendarCardViewModel
{
    private IReadOnlyList<CalendarDayViewModel> _days = [];
    private IReadOnlyList<string> _dayNames = [];
    private DateTime _anchor;
    private DateTime _selected;

    public CalendarElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _anchor = _selected = Now.Date;
        PreviousCommand = new RelayCommand(() => MoveTo(Step(-1)), onError: OnError);
        NextCommand = new RelayCommand(() => MoveTo(Step(1)), onError: OnError);
        TodayCommand = new RelayCommand(() => MoveTo(Now.Date), onError: OnError);
        SelectDayCommand = new RelayCommand<CalendarDayViewModel>(day => { if (day is not null) { Select(day.Date); } }, onError: OnError);
        SetViewCommand = new AsyncRelayCommand<string>(async view =>
        {
            _anchor = _selected;
            await ApplyAsync(core => core.SetView(view == "Week" ? CalendarView.Week : CalendarView.Month));
        }, onError: OnError);
    }

    public ICommand PreviousCommand { get; }

    public ICommand NextCommand { get; }

    public ICommand TodayCommand { get; }

    /// <summary>Parameter "Month" or "Week".</summary>
    public ICommand SetViewCommand { get; }

    public ICommand SelectDayCommand { get; }

    public bool IsWeek => ElementCore.Data.View == CalendarView.Week;

    public bool IsMonth => !IsWeek;

    public int Rows => IsWeek ? 1 : CalendarGrid.MonthDays / 7;

    public IReadOnlyList<CalendarDayViewModel> Days
    {
        get => _days;
        private set => SetProperty(ref _days, value);
    }

    public IReadOnlyList<string> DayNames
    {
        get => _dayNames;
        private set => SetProperty(ref _dayNames, value);
    }

    /// <summary>"December 2026", or the first and last day of the week.</summary>
    public string HeaderText => IsWeek
        ? $"{RangeStart.ToString("d MMM", Culture)} – {RangeEnd.AddDays(-1).ToString("d MMM yyyy", Culture)}"
        : _anchor.ToString("Y", Culture);

    public string SelectedDayText => _selected.ToString("D", Culture);

    public IReadOnlyList<CalendarEntryViewModel> SelectedEntries => Days.FirstOrDefault(d => d.IsSelected)?.Entries ?? [];

    public bool HasNoSelectedEntries => SelectedEntries.Count == 0;

    protected override DateTime NewEventDay => _selected;

    protected override (DateTime From, DateTime To) Range => (RangeStart, RangeEnd);

    private DateTime RangeStart => IsWeek ? CalendarGrid.StartOfWeek(_anchor, FirstDay) : CalendarGrid.StartOfMonthGrid(_anchor, FirstDay);

    private DateTime RangeEnd => RangeStart.AddDays(IsWeek ? 7 : CalendarGrid.MonthDays);

    protected override void Show(IReadOnlyList<CalendarEntry> entries)
    {
        DateTime today = Now.Date;
        List<CalendarEntry> sorted = [.. CalendarEntry.Sort(entries)];
        DayNames = [.. Enumerable.Range(0, 7).Select(i => Culture.DateTimeFormat.AbbreviatedDayNames[((int)FirstDay + i) % 7])];
        Days = [.. Enumerable.Range(0, IsWeek ? 7 : CalendarGrid.MonthDays).Select(i =>
        {
            DateTime day = RangeStart.AddDays(i);
            return new CalendarDayViewModel(day, day == today, IsWeek || day.Month == _anchor.Month,
                [.. sorted.Where(e => e.IsOn(day)).Select(e => Line(e, withDay: false))], day.Day.ToString(Culture))
            { IsSelected = day == _selected };
        })];
        Notify(nameof(IsWeek), nameof(IsMonth), nameof(Rows), nameof(HeaderText));
        NotifySelected();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("calendar.today", "Go to Today", TodayCommand) { Group = ActionGroups.Element, Order = 5, Placement = Menus });
        actions.Add(new ActionDescriptor("calendar.view", "View")
        {
            Group = ActionGroups.Element, Order = 6, Placement = Menus,
            Children =
            [
                Child("calendar.view.month", "Month", SetViewCommand, "Month", IsMonth),
                Child("calendar.view.week", "Week", SetViewCommand, "Week", IsWeek)
            ]
        });
    }

    protected override void OnClockChanged() => _anchor = _selected = Now.Date;

    /// <summary>Shows and selects a day (tests and the buttons).</summary>
    public void MoveTo(DateTime day)
    {
        _anchor = _selected = day.Date;
        RangeChanged();
    }

    private DateTime Step(int direction)
    {
        DateTime day = IsWeek ? _anchor : new DateTime(_anchor.Year, _anchor.Month, 1);
        if (day.Year is < 1901 or > 9000)
        {
            return Now.Date;
        }

        return IsWeek ? day.AddDays(7 * direction) : day.AddMonths(direction);
    }

    private void Select(DateTime date)
    {
        _selected = date;
        foreach (CalendarDayViewModel day in Days)
        {
            day.IsSelected = day.Date == date;
        }

        NotifySelected();
    }

    private void NotifySelected() => Notify(nameof(SelectedDayText), nameof(SelectedEntries), nameof(HasNoSelectedEntries));
}

/// <summary>One heading of the Agenda card with its lines.</summary>
public sealed record AgendaGroupViewModel(string Title, bool IsOverdue, IReadOnlyList<CalendarEntryViewModel> Entries);

/// <summary>Agenda card.</summary>
public sealed class AgendaElementViewModel : CalendarCardViewModel
{
    private IReadOnlyList<AgendaGroupViewModel> _groups = [];

    public AgendaElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public IReadOnlyList<AgendaGroupViewModel> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    public bool IsEmpty => _groups.Count == 0;

    /// <summary>Today's date, above the list.</summary>
    public string HeaderText => Now.ToString("D", Culture);

    protected override DateTime NewEventDay => Now.Date;

    protected override (DateTime From, DateTime To) Range => (Now.Date, Now.Date.AddDays(AgendaGroup.DaysAhead));

    protected override void Show(IReadOnlyList<CalendarEntry> entries)
    {
        Groups = [.. AgendaGroup.Build(entries, Now, FirstDay).Select(g => new AgendaGroupViewModel(g.Title, g.Kind == AgendaGroupKind.Overdue,
            [.. g.Entries.Select(e => Line(e, withDay: g.Kind is not (AgendaGroupKind.Today or AgendaGroupKind.Tomorrow)))]))];
        Notify(nameof(IsEmpty), nameof(HeaderText));
    }
}
