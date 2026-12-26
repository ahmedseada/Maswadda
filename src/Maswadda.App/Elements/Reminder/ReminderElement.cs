using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Reminder: text plus a due date/time, optional repeat, Snooze and Done.</summary>
public sealed class ReminderElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Reminder;
    public override string DisplayName => "Reminder";
    public override IReadOnlyList<CanvasItemType> Modes => TimerElementViewModel.TimeModes;
    public override IReadOnlyList<string> OtherNames => ["alarm", "alert", "notification", "due date", "تذكير", "منبه"];
    public override string Description => "Text with a date and time: a notification when due (even for pads that are not open), Snooze, Done, repeats";
    public override string BadgeColor => "#EA580C";
    public override string IconKey => "IconElementReminder";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 20;
    public override Size DefaultSize => new(320, 280);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Reminder/ReminderElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ReminderElementCore.Load(storedText, ElementAppServicesRegistration.SystemClock);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new ReminderElementViewModel(this, model, services);

    /// <summary>A new reminder is due in about an hour (rounded up to 5 minutes).</summary>
    protected override string? CreateInitialContent() => ReminderElementCore.CreateNew(string.Empty, ElementAppServicesRegistration.SystemClock).Save();

    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        CanvasItemViewModel? created = await base.CreateNewAsync(context);
        (context.Board.AppServices?.GetService(typeof(ScheduledAlertService)) as ScheduledAlertService)?.RequestCheck();
        return created;
    }
}

/// <summary>A repeat choice in the Reminder body.</summary>
public sealed record ReminderRepeatOption(ReminderRepeat Value, string Label);

/// <summary>
/// Reminder element over <see cref="ReminderElementCore"/>: edit the text, date, time and repeat; Snooze (5 min, 15 min,
/// 1 h, tomorrow morning) or Done once it is due. The app's single <see cref="ScheduledAlertService"/> fires the
/// notification (through the one notification service shared with Timer), also for pads that are not open, and reports
/// reminders that fell due while Maswadda was closed when it starts. Notifications never snooze or complete anything.
/// </summary>
public sealed class ReminderElementViewModel : CanvasItemViewModel
{
    public static IReadOnlyList<ReminderRepeatOption> RepeatOptions { get; } =
    [
        new(ReminderRepeat.None, "Does not repeat"),
        new(ReminderRepeat.Daily, "Every day"),
        new(ReminderRepeat.Weekdays, "Every weekday"),
        new(ReminderRepeat.Weekly, "Every week"),
        new(ReminderRepeat.Monthly, "Every month")
    ];

    /// <summary>Times offered by the time box (every 30 minutes); any HH:mm can be typed.</summary>
    public static IReadOnlyList<string> TimeChoices { get; } =
        Enumerable.Range(0, 48).Select(i => TimeSpan.FromMinutes(i * 30).ToString(@"hh\:mm", CultureInfo.InvariantCulture)).ToList();

    private static readonly string[] TimeFormats = ["H:mm", "HH:mm", "H.mm", "%H", "HH", "Hmm", "HHmm", "h:mm tt", "h tt", "htt", "h:mmtt"];

    private IDateTimeProvider _clock;
    private TimeZoneInfo _zone = TimeZoneInfo.Local;
    private ScheduledAlertService? _scheduler;
    private bool _schedulerOverridden;
    private ReminderElementCore _reminder;
    private IDisposable? _live;
    private bool _writing;
    private string _text = string.Empty;
    private string? _timeError;

    public ReminderElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        _reminder = ReminderElementCore.Load(model.TextContent, _clock, _zone);
        Action<Exception> onError = ex => Notifications.ReportCrash("Reminder", ex);
        DoneCommand = new AsyncRelayCommand(() => ChangeAsync(() => _reminder.MarkDone()), onError: onError);
        ReopenCommand = new AsyncRelayCommand(() => ChangeAsync(() => _reminder.Reopen()), onError: onError);
        SnoozeCommand = new AsyncRelayCommand<string>(key => ChangeAsync(() => _reminder.Snooze(key ?? "5m")), onError: onError);
    }

    /// <summary>Completes the reminder (a repeating one moves to its next occurrence).</summary>
    public ICommand DoneCommand { get; }

    public ICommand ReopenCommand { get; }

    /// <summary>Snoozes (parameter: "5m", "15m", "1h" or "tomorrow").</summary>
    public ICommand SnoozeCommand { get; }

    public IReadOnlyList<ReminderSnoozeOption> SnoozeOptions => ReminderElementCore.SnoozeOptions;

    /// <summary>What to be reminded of (saved on focus loss).</summary>
    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value ?? string.Empty);
    }

    /// <summary>The due date (local); changing it keeps the time of day and re-arms the reminder.</summary>
    public DateTime? DueDate
    {
        get => _reminder.DueLocal.Date;
        set
        {
            if (value is { } date && date.Date != _reminder.DueLocal.Date)
            {
                _ = RescheduleAsync(date.Date + _reminder.DueLocal.TimeOfDay);
            }
        }
    }

    /// <summary>The due time of day as "HH:mm" (typed values such as 9, 930, 9:30 pm are understood).</summary>
    public string DueTimeText
    {
        get => _reminder.DueLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        set
        {
            if (TryParseTime(value, out TimeSpan time))
            {
                TimeError = null;
                if (time != new TimeSpan(_reminder.DueLocal.Hour, _reminder.DueLocal.Minute, 0))
                {
                    _ = RescheduleAsync(_reminder.DueLocal.Date + time);
                }
            }
            else if (!string.IsNullOrWhiteSpace(value))
            {
                TimeError = $"\"{value}\" is not a time. Use HH:mm, for example 14:30.";
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The end time of day; empty for no end. One before the due time means the next day.</summary>
    public string EndTimeText
    {
        get => _reminder.EndLocal?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                TimeError = null;
                if (_reminder.EndLocal is not null)
                {
                    _ = ChangeAsync(() => _reminder.SetEndTime(null));
                }
            }
            else if (TryParseTime(value, out TimeSpan time))
            {
                TimeError = null;
                if (value.Trim() != EndTimeText)
                {
                    _ = ChangeAsync(() => _reminder.SetEndTime(time));
                }
            }
            else
            {
                TimeError = $"\"{value}\" is not a time. Use HH:mm, for example 14:30.";
                OnPropertyChanged();
            }
        }
    }

    /// <summary>It belongs to the whole day; the due time is then only when the notification comes.</summary>
    public bool IsAllDay
    {
        get => _reminder.IsAllDay;
        set
        {
            if (value != _reminder.IsAllDay)
            {
                _ = ChangeAsync(() => _reminder.SetAllDay(value));
            }
        }
    }

    public string Place
    {
        get => _reminder.Place;
        set
        {
            if ((value ?? string.Empty).Trim() != _reminder.Place)
            {
                _ = ChangeAsync(() => _reminder.SetPlace(value));
            }
        }
    }

    public ReminderRepeat Repeat
    {
        get => _reminder.Data.Repeat;
        set
        {
            if (value != _reminder.Data.Repeat)
            {
                _ = ChangeAsync(() => _reminder.SetRepeat(value));
            }
        }
    }

    public string? TimeError
    {
        get => _timeError;
        private set
        {
            if (SetProperty(ref _timeError, value))
            {
                OnPropertyChanged(nameof(HasTimeError));
            }
        }
    }

    public bool HasTimeError => _timeError is not null;

    /// <summary>"Due in 25 min", "Overdue by 2 h", "Snoozed until 14:30", "Done".</summary>
    public string DueDescription => _reminder.DescribeDue();

    public string DueLocalText => _reminder.FormatDueLocal();

    public bool IsDone => _reminder.IsDone;

    public bool IsOverdue => _reminder.IsOverdue;

    public bool IsSnoozed => _reminder.IsSnoozed;

    /// <summary>Snooze and Done are offered once the reminder is due (fired or overdue).</summary>
    public bool CanSnooze => !_reminder.IsDone && (_reminder.IsOverdue || _reminder.Status == ReminderStatus.Fired);

    public ReminderStatus Status => _reminder.Status;

    /// <summary>When the scheduler will alert next (null when done).</summary>
    public DateTimeOffset? NextDueUtc => _reminder.NextDueUtc;

    protected override IElementCore? Core => _reminder;

    private ScheduledAlertService? Scheduler => _schedulerOverridden ? _scheduler : _scheduler ??= GetAppService<ScheduledAlertService>();

    /// <summary>Uses another clock, time zone and scheduler (tests); reloads the reminder from its stored data.</summary>
    public void UseClock(IDateTimeProvider clock, TimeZoneInfo? zone = null, ScheduledAlertService? scheduler = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _zone = zone ?? TimeZoneInfo.Local;
        _scheduler = scheduler;
        _schedulerOverridden = true;
        ReloadReminder();
    }

    /// <summary>The reminder as a calendar event, for files and Outlook.</summary>
    public Maswadda.Application.Calendar.CalendarEvent ToCalendarEvent() =>
        Maswadda.Application.Calendar.CalendarEvent.From(Id, Title, _reminder.Data, _zone);

    /// <summary>Sets the due date and time (local wall clock) and re-arms the reminder.</summary>
    public async Task RescheduleAsync(DateTime localDueTime)
    {
        await ChangeAsync(() => _reminder.RescheduleLocal(localDueTime));
    }

    /// <summary>Re-reads relative texts ("Due in 5 min"); called each minute by the app's single timer.</summary>
    public void RefreshDue()
    {
        OnPropertyChanged(nameof(DueDescription));
        OnPropertyChanged(nameof(IsOverdue));
        OnPropertyChanged(nameof(CanSnooze));
    }

    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        string value = (text ?? string.Empty).Trim().ToUpperInvariant().Replace("AM", " AM", StringComparison.Ordinal).Replace("PM", " PM", StringComparison.Ordinal);
        value = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (DateTime.TryParseExact(value, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out DateTime parsed))
        {
            time = new TimeSpan(parsed.Hour, parsed.Minute, 0);
            return true;
        }

        return false;
    }

    protected override void LoadElementData() => ReloadReminder();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_writing)
        {
            ReloadReminder();
        }
    }

    /// <summary>Saves this element's own reminder (built with the injected clock) instead of the definition's core.</summary>
    protected override void WriteElementData()
    {
        _reminder.SetText(_text);
        _writing = true;
        try
        {
            TextContent = _reminder.Save();
        }
        finally
        {
            _writing = false;
        }
    }

    public override async Task CommitEditsAsync()
    {
        await base.CommitEditsAsync();
        Scheduler?.RequestCheck();
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
    }

    protected override string ContentName => "its text, time and repeat";

    protected override bool HasModeContent => HasOwnContent;

    /// <summary>A new reminder is due an hour after it was made, so its time only counts when it was changed.</summary>
    protected override bool HasOwnContent =>
        Text.Trim().Length > 0 || _reminder.Data with { DueAtUtc = default } != new ReminderElementData() ||
        (_reminder.Data.DueAtUtc - ReminderElementCore.DefaultDueAt(ModeContent.NewSince(Metadata) ?? Model.CreatedAt)).Duration() > TimeSpan.FromMinutes(5); // rounded, so a moment can make 5 minutes

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        if (IsDone)
        {
            actions.Add("reminder.reopen", "Reopen Reminder", ReopenCommand, ActionGroups.Element, 0, Everywhere);
        }
        else
        {
            actions.Add("reminder.done", Repeat == ReminderRepeat.None ? "Mark Reminder Done" : "Done (Next Occurrence)", DoneCommand, ActionGroups.Element, 0, Everywhere);
            actions.Add(new ActionDescriptor("reminder.snooze", "Snooze")
            {
                Group = ActionGroups.Element,
                Order = 10,
                Placement = Everywhere,
                Children = SnoozeOptions.Select(o => new ActionDescriptor($"reminder.snooze.{o.Key}", o.Label, SnoozeCommand, o.Key)).ToList()
            });
        }
    }

    protected override void OnDisposing()
    {
        _live?.Dispose();
        _live = null;
        base.OnDisposing();
    }

    private async Task ChangeAsync(Action change)
    {
        _reminder.SetText(_text);
        change();
        NotifyAll();
        await CommitEditsAsync();
    }

    private void ReloadReminder()
    {
        _reminder = ReminderElementCore.Load(TextContent, _clock, _zone);
        Text = _reminder.Text;
        NotifyAll();
    }

    private void NotifyAll()
    {
        if (!_reminder.IsDone && !IsDisposed)
        {
            _live ??= Scheduler?.SubscribeLive(RefreshDue, LiveTickRate.Minute);
        }
        else
        {
            _live?.Dispose();
            _live = null;
        }

        OnPropertyChanged(nameof(DueDate));
        OnPropertyChanged(nameof(DueTimeText));
        OnPropertyChanged(nameof(EndTimeText));
        OnPropertyChanged(nameof(IsAllDay));
        OnPropertyChanged(nameof(Place));
        OnPropertyChanged(nameof(Repeat));
        OnPropertyChanged(nameof(DueLocalText));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsSnoozed));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(NextDueUtc));
        RefreshDue();
    }
}
