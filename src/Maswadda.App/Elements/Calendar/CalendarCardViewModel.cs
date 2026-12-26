using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Input;
using System.Windows.Markup;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>One line on a Calendar or Agenda card.</summary>
public sealed class CalendarEntryViewModel
{
    public CalendarEntryViewModel(CalendarEntry entry, CultureInfo culture, bool withDay)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        ArgumentNullException.ThrowIfNull(culture);
        string time = entry.IsAllDay ? string.Empty : entry.Start.ToString("t", culture);
        TimeText = string.Join(' ', new[] { withDay ? entry.Start.ToString("ddd d MMM", culture) : string.Empty, time }.Where(t => t.Length > 0));
        string span = entry.IsAllDay
            ? $"{entry.Start.ToString("D", culture)}{(entry.End?.AddDays(-1) > entry.Start ? $" – {entry.End!.Value.AddDays(-1).ToString("D", culture)}" : string.Empty)}, all day"
            : $"{entry.Start.ToString("f", culture)}{(entry.End is { } end && end > entry.Start ? $" – {end.ToString(end.Date == entry.Start.Date ? "t" : "f", culture)}" : string.Empty)}";
        Details = string.Join('\n', new[] { entry.Title, span, entry.Place, entry.Repeats ? "Repeats" : null, SourceText, IsOutlook ? null : "Click to open" }
            .Where(t => !string.IsNullOrEmpty(t)));
    }

    public CalendarEntry Entry { get; }

    public string Title => Entry.Title;

    public string TimeText { get; }

    public bool HasTimeText => TimeText.Length > 0;

    public string? Place => Entry.Place;

    public bool HasPlace => !string.IsNullOrEmpty(Entry.Place);

    public bool IsDone => Entry.IsDone;

    public bool IsOverdue => Entry.IsOverdue;

    public bool IsOutlook => Entry.Kind == CalendarEntryKind.Outlook;

    /// <summary>The colour of its kind: own events use the accent, the others their own.</summary>
    public string KindColor => Entry.Kind switch
    {
        CalendarEntryKind.Reminder => "#EA580C",
        CalendarEntryKind.Task => "#059669",
        CalendarEntryKind.Outlook => "#0284C7",
        CalendarEntryKind.OtherCard => "#7C3AED",
        _ => "#2563EB"
    };

    private string? SourceText => Entry.Kind switch
    {
        CalendarEntryKind.Reminder => $"Reminder card{(IsDone ? ", done" : IsOverdue ? ", overdue" : string.Empty)}",
        CalendarEntryKind.Task => $"Task card{(IsDone ? ", done" : IsOverdue ? ", overdue" : string.Empty)}",
        CalendarEntryKind.OtherCard => $"From the card \"{Entry.Source}\"",
        CalendarEntryKind.Outlook => "From Outlook (read only)",
        _ => null
    };

    public string Details { get; }
}

/// <summary>A choice in the event form.</summary>
public sealed record CalendarChoice<T>(T Value, string Label);

/// <summary>The form of one event. Nothing reaches the card before Save.</summary>
public sealed class CalendarEventForm : ObservableObject
{
    public const int NoAlert = -1;

    private readonly CalendarEvent _event;
    private string _error = string.Empty;
    private bool _isAllDay;

    public CalendarEventForm(CalendarEvent happening, bool isNew, TimeZoneInfo zone)
    {
        _event = happening ?? throw new ArgumentNullException(nameof(happening));
        IsNew = isNew;
        Zone = zone;
        Title = happening.Title;
        DateTime start = happening.StartLocal(zone);
        DateTime? end = happening.EndLocal(zone);
        StartDate = start.Date;
        _isAllDay = happening.IsAllDay;
        StartTime = (happening.IsAllDay ? start.AddHours(ReminderElementCore.MorningHour) : start).ToString("HH:mm", CultureInfo.InvariantCulture);
        EndDate = happening.IsAllDay ? end?.AddDays(-1) : end?.Date;
        EndTime = happening.IsAllDay ? string.Empty : end?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
        Place = happening.Place ?? string.Empty;
        Note = happening.Note ?? string.Empty;
        Repeat = happening.Repeat;
        Alert = happening.AlertMinutesBefore ?? NoAlert;
        IEnumerable<int> alerts = happening.AlertMinutesBefore is { } own ? CalendarEvent.AlertChoices.Append(own).Distinct().Order() : CalendarEvent.AlertChoices;
        AlertOptions = [new(NoAlert, "No alert"), .. alerts.Select(m => new CalendarChoice<int>(m, CalendarText.Alert(m)))];
    }

    public Guid Id => _event.Id;

    public bool IsNew { get; }

    public string Heading => IsNew ? "New event" : _event.Repeat == ReminderRepeat.None ? "Event" : "Event (every repeat of it)";

    public string Title { get; set; }

    public DateTime? StartDate { get; set; }

    public string StartTime { get; set; }

    public DateTime? EndDate { get; set; }

    public string EndTime { get; set; }

    public string Place { get; set; }

    public string Note { get; set; }

    public ReminderRepeat Repeat { get; set; }

    public int Alert { get; set; }

    public IReadOnlyList<CalendarChoice<int>> AlertOptions { get; }

    public bool IsAllDay
    {
        get => _isAllDay;
        set => SetProperty(ref _isAllDay, value);
    }

    public string Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error.Length > 0;

    private TimeZoneInfo Zone { get; }

    /// <summary>The event as filled in, or null with <see cref="Error"/> set.</summary>
    public CalendarEvent? Read()
    {
        Error = string.Empty;
        if (StartDate is not { } date || date.Year is < 1900 or > 9000)
        {
            return Fail("Choose a date.");
        }

        TimeSpan start = TimeSpan.Zero;
        TimeSpan end = TimeSpan.Zero;
        bool hasEndTime = !string.IsNullOrWhiteSpace(EndTime);
        if (!IsAllDay && !ReminderElementViewModel.TryParseTime(StartTime, out start))
        {
            return Fail("The start time is not clear. Use HH:mm, for example 14:30.");
        }

        if (!IsAllDay && hasEndTime && !ReminderElementViewModel.TryParseTime(EndTime, out end))
        {
            return Fail("The end time is not clear. Use HH:mm, or leave it empty.");
        }

        DateTime from = date.Date + start;
        DateTime? to = null;
        if (IsAllDay)
        {
            to = (EndDate ?? date).Date.AddDays(1);
        }
        else if (hasEndTime)
        {
            to = (EndDate ?? date).Date + end;
        }

        if (to <= from)
        {
            return Fail("The end is not after the start.");
        }

        return (_event with
        {
            Title = Title,
            StartUtc = ReminderElementCore.FromLocal(from, Zone),
            Day = IsAllDay ? DateOnly.FromDateTime(date) : null,
            DurationMinutes = to is { } until ? (int)Math.Min((until - from).TotalMinutes, ReminderElementCore.MaxDurationMinutes) : null,
            Place = Place,
            Note = Note,
            Repeat = Repeat,
            AlertMinutesBefore = Alert == NoAlert ? null : Alert
        }).Normalized();
    }

    private CalendarEvent? Fail(string error)
    {
        Error = error;
        return null;
    }
}

/// <summary>One event of a calendar file, shown before anything is added.</summary>
public sealed class CalendarImportRow : ObservableObject
{
    private bool _isSelected = true;

    public CalendarImportRow(CalendarEvent happening, TimeZoneInfo zone, CultureInfo culture)
    {
        Event = happening ?? throw new ArgumentNullException(nameof(happening));
        Text = happening.ShownTitle;
        Time = $"{happening.StartLocal(zone).ToString(happening.IsAllDay ? "D" : "f", culture)}{CalendarText.Repeat(happening.Repeat)}";
    }

    public CalendarEvent Event { get; }

    public string Text { get; }

    public string Time { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// What the Calendar and the Agenda card share: their own events with a form, the "Show also" sources, calendar files and
/// Outlook. Entries of other sources are read from there and kept on screen only; a click goes to the card they come from.
/// </summary>
public abstract class CalendarCardViewModel : CoreElementViewModel<CalendarElementCore>
{
    private IDateTimeProvider _clock;
    private TimeZoneInfo _zone = TimeZoneInfo.Local;
    private CalendarFeedService? _feed;
    private ScheduledAlertService? _scheduler;
    private TaskCountService? _tasks;
    private ISettingsService? _settings;
    private IDisposable? _live;
    private IReadOnlyList<CalendarEntry> _shared = [];
    private IReadOnlyList<CalendarEntry> _outlook = [];
    private (DateTime From, DateTime To) _loaded;
    private CalendarEventForm? _form;
    private IReadOnlyList<CalendarImportRow>? _import;
    private string _importNotes = string.Empty;
    private OutlookState? _outlookState;
    private string _outlookMessage = string.Empty;
    private bool _showOptions;
    private bool _isActive;
    private bool _isLoading;
    private bool _reloadAgain;
    private int _outlookCall;

    protected CalendarCardViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        _feed = GetAppService<CalendarFeedService>();
        AddEventCommand = new RelayCommand(() => BeginNew(NewEventDay), onError: OnError);
        OpenEntryCommand = new RelayCommand<CalendarEntryViewModel>(OpenEntry, onError: OnError);
        SaveEventCommand = new AsyncRelayCommand(SaveEventAsync, onError: OnError);
        DeleteEventCommand = new AsyncRelayCommand(DeleteEventAsync, onError: OnError);
        CancelEventCommand = new RelayCommand(() => Form = null, onError: OnError);
        RefreshCommand = new AsyncRelayCommand(() => Task.WhenAll(LoadSharedAsync(), LoadOutlookAsync(mayStart: false)), onError: OnError);
        OpenOutlookCommand = new AsyncRelayCommand(() => LoadOutlookAsync(mayStart: true), onError: OnError);
        ToggleOptionsCommand = new RelayCommand(() => ShowOptions = !ShowOptions, onError: OnError);
        ImportCommand = new AsyncRelayCommand(ImportAsync, onError: OnError);
        AddImportedCommand = new AsyncRelayCommand(AddImportedAsync, onError: OnError);
        CancelImportCommand = new RelayCommand(() => ImportRows = null, onError: OnError);
        ExportCommand = new RelayCommand(() => Export([.. ElementCore.Events.Select(e => CalendarExchange.Filled(e, this))]), onError: OnError);
        ExportShownCommand = new RelayCommand(() => Export(ShownEvents()), onError: OnError);
        AddToOutlookCommand = new AsyncRelayCommand(AddToOutlookAsync, onError: OnError);
    }

    public static IReadOnlyList<ReminderRepeatOption> RepeatOptions => ReminderElementViewModel.RepeatOptions;

    /// <summary>Makes date boxes use Windows' date format.</summary>
    public static XmlLanguage ScreenLanguage { get; } = XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);

    public ICommand AddEventCommand { get; }

    /// <summary>Opens the form of an own event, or goes to the card of a shared one.</summary>
    public ICommand OpenEntryCommand { get; }

    public ICommand SaveEventCommand { get; }

    public ICommand DeleteEventCommand { get; }

    public ICommand CancelEventCommand { get; }

    public ICommand RefreshCommand { get; }

    /// <summary>The user's click that may start Outlook.</summary>
    public ICommand OpenOutlookCommand { get; }

    public ICommand ToggleOptionsCommand { get; }

    public ICommand ImportCommand { get; }

    public ICommand AddImportedCommand { get; }

    public ICommand CancelImportCommand { get; }

    public ICommand ExportCommand { get; }

    public ICommand ExportShownCommand { get; }

    public ICommand AddToOutlookCommand { get; }

    /// <summary>The open form; null when none is open.</summary>
    public CalendarEventForm? Form
    {
        get => _form;
        private set
        {
            if (SetProperty(ref _form, value))
            {
                Notify(nameof(HasForm), nameof(CanAddToOutlook));
            }
        }
    }

    public bool HasForm => _form is not null;

    /// <summary>The events of a chosen file, waiting for the user's click; null when there are none.</summary>
    public IReadOnlyList<CalendarImportRow>? ImportRows
    {
        get => _import;
        private set
        {
            if (SetProperty(ref _import, value))
            {
                OnPropertyChanged(nameof(HasImport));
            }
        }
    }

    public bool HasImport => _import is not null;

    public string ImportNotes
    {
        get => _importNotes;
        private set => SetProperty(ref _importNotes, value);
    }

    public bool ShowOptions
    {
        get => _showOptions;
        set => SetProperty(ref _showOptions, value);
    }

    public bool ShowRemindersAndTasks
    {
        get => ElementCore.Data.ShowRemindersAndTasks;
        set => _ = SetShownAsync(value, ShowOtherCards, ShowOutlook);
    }

    public bool ShowOtherCards
    {
        get => ElementCore.Data.ShowOtherCards;
        set => _ = SetShownAsync(ShowRemindersAndTasks, value, ShowOutlook);
    }

    public bool ShowOutlook
    {
        get => ElementCore.Data.ShowOutlook;
        set => _ = SetShownAsync(ShowRemindersAndTasks, ShowOtherCards, value);
    }

    /// <summary>The setting for Outlook's calendar is on.</summary>
    public bool IsOutlookOn => _feed?.IsOutlookOn == true;

    public string OutlookHint => IsOutlookOn
        ? "Appointments of classic Outlook, read only"
        : "Turn on Settings › Integrations › Outlook calendar first";

    public bool CanAddToOutlook => IsOutlookOn && _form is { IsNew: false };

    /// <summary>Why Outlook's appointments are missing; empty when all is well.</summary>
    public string OutlookMessage
    {
        get => _outlookMessage;
        private set
        {
            if (SetProperty(ref _outlookMessage, value))
            {
                Notify(nameof(HasOutlookMessage), nameof(CanOpenOutlook));
            }
        }
    }

    public bool HasOutlookMessage => _outlookMessage.Length > 0;

    public bool CanOpenOutlook => _outlookState == OutlookState.NotRunning;

    protected CultureInfo Culture { get; private set; } = CalendarText.ScreenCulture(CultureInfo.CurrentCulture);

    protected DayOfWeek FirstDay => Culture.DateTimeFormat.FirstDayOfWeek;

    protected DateTime Now => DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(_clock.UtcNow, _zone).DateTime, DateTimeKind.Unspecified);

    /// <summary>The day a new event starts on.</summary>
    protected abstract DateTime NewEventDay { get; }

    /// <summary>The days on screen.</summary>
    protected abstract (DateTime From, DateTime To) Range { get; }

    /// <summary>Puts the entries on screen.</summary>
    protected abstract void Show(IReadOnlyList<CalendarEntry> entries);

    /// <summary>One line with the values of its {{names}}, from the pad the entry is on. Outlook's texts stay as they are.</summary>
    protected CalendarEntryViewModel Line(CalendarEntry entry, bool withDay) => new(
        entry.Kind == CalendarEntryKind.Outlook ? entry : entry with
        {
            Title = Filled(entry.Title, entry.BoardId),
            Place = entry.Place is null ? null : Filled(entry.Place, entry.BoardId),
            Source = entry.Source is null ? null : Filled(entry.Source, entry.BoardId)
        }, Culture, withDay);

    protected override void OnVariablesChanged() => Redraw();

    protected virtual void OnClockChanged()
    {
    }

    protected void OnError(Exception ex) => Notifications.ReportCrash(Definition.DisplayName, ex);

    /// <summary>Uses another clock, zone, culture and feed (tests).</summary>
    public void UseClock(IDateTimeProvider clock, TimeZoneInfo zone, CultureInfo? culture = null, CalendarFeedService? feed = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _zone = zone ?? throw new ArgumentNullException(nameof(zone));
        _feed = feed ?? _feed;
        Culture = CalendarText.ScreenCulture(culture ?? CultureInfo.CurrentCulture);
        OnClockChanged();
        OnCoreReloaded();
    }

    protected override void LoadElementData()
    {
        Activate();
        OnCoreReloaded();
    }

    protected override void OnCoreReloaded()
    {
        Redraw();
        Notify(nameof(ShowRemindersAndTasks), nameof(ShowOtherCards), nameof(ShowOutlook), nameof(IsOutlookOn), nameof(OutlookHint));
        RangeOrSourcesChanged();
    }

    /// <summary>The user went to other days.</summary>
    protected void RangeChanged()
    {
        Redraw();
        RangeOrSourcesChanged();
    }

    public void BeginNew(DateTime day)
    {
        DateTime start = day.Date == Now.Date ? day.Date.AddHours(Math.Min(Now.Hour + 1, 23)) : day.Date.AddHours(ReminderElementCore.MorningHour);
        Form = new CalendarEventForm(
            new CalendarEvent { StartUtc = ReminderElementCore.FromLocal(start, _zone), DurationMinutes = 60, AlertMinutesBefore = 0 }, isNew: true, _zone);
    }

    protected override string ContentName => Counted(ElementCore.Data.Events.Count, "event", "events");

    protected override string? ClearNote => "Reminders, tasks and Outlook aren't touched.";

    /// <summary>The view and what else is shown stay.</summary>
    protected override string? EmptyContent => new CalendarElementCore(ElementCore.Data with { Events = [] }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("calendar.add", "Add Event", AddEventCommand) { Group = ActionGroups.Element, Order = 0, Placement = Menus, IconKey = "IconPlus" });
        actions.Add(new ActionDescriptor("calendar.import", "Import Calendar File…", ImportCommand)
        {
            Group = ActionGroups.Element, Order = 20, Placement = Menus, ToolTip = "Reads an .ics file and shows its events first"
        });
        actions.Add(new ActionDescriptor("calendar.export", "Export This Card's Events…", ExportCommand) { Group = ActionGroups.Element, Order = 21, Placement = Menus });
        actions.Add(new ActionDescriptor("calendar.export.shown", "Export What Is Shown…", ExportShownCommand)
        {
            Group = ActionGroups.Element, Order = 22, Placement = Menus, ToolTip = "The events, reminders and tasks on screen, without Outlook's"
        });
    }

    protected override void OnDisposing()
    {
        _live?.Dispose();
        if (_scheduler is not null)
        {
            _scheduler.Checked -= ReloadShared;
        }

        if (_tasks is not null)
        {
            _tasks.Changed -= OnTasksChanged;
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged -= OnSettingsChanged;
        }

        base.OnDisposing();
    }

    private void Activate()
    {
        if (_isActive)
        {
            return;
        }

        _isActive = true;
        _scheduler = GetAppService<ScheduledAlertService>();
        _tasks = GetAppService<TaskCountService>();
        _settings = GetAppService<ISettingsService>();
        if (_scheduler is not null)
        {
            _scheduler.Checked += ReloadShared;
            _live = _scheduler.SubscribeLive(Redraw, LiveTickRate.Minute);
        }

        if (_tasks is not null)
        {
            _tasks.Changed += OnTasksChanged;
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged += OnSettingsChanged;
        }
    }

    private void OnTasksChanged()
    {
        if (ShowRemindersAndTasks)
        {
            _ = DeliveryBus.RunOnUiAsync(ReloadShared);
        }
    }

    private void OnSettingsChanged(AppSettings settings) => _ = DeliveryBus.RunOnUiAsync(() =>
    {
        if (IsDisposed)
        {
            return;
        }

        Notify(nameof(IsOutlookOn), nameof(OutlookHint), nameof(CanAddToOutlook));
        if (ShowOutlook && IsOutlookOn != _outlookState.HasValue)
        {
            _ = LoadOutlookAsync(mayStart: false);
        }
    });

    private void Redraw()
    {
        if (IsDisposed)
        {
            return;
        }

        (DateTime from, DateTime to) = Range;
        Show([.. ElementCore.Events.SelectMany(e => CalendarEntry.Of(e, from, to, _zone, CalendarEntryKind.Own)), .. _shared, .. _outlook]);
    }

    private void RangeOrSourcesChanged()
    {
        ReloadShared();
        if (Range != _loaded || (ShowOutlook && _outlookState is null) || (!ShowOutlook && _outlookState is not null))
        {
            _ = LoadOutlookAsync(mayStart: false);
        }
    }

    private void ReloadShared()
    {
        if (ShowRemindersAndTasks || ShowOtherCards || _shared.Count > 0)
        {
            _ = LoadSharedAsync();
        }
    }

    /// <summary>Reads reminders, tasks and other cards again. Calls during a read lead to one more read after it.</summary>
    public async Task LoadSharedAsync()
    {
        if (_feed is null || IsDisposed)
        {
            return;
        }

        if (_isLoading)
        {
            _reloadAgain = true;
            return;
        }

        _isLoading = true;
        try
        {
            do
            {
                _reloadAgain = false;
                CalendarElementData show = ElementCore.Data with { ShowOutlook = false };
                (DateTime from, DateTime to) = Range;
                CalendarFeed feed = await Task.Run(() => _feed.LoadAsync(show, Id, from, to, _zone));
                _shared = feed.Entries;
            }
            while (_reloadAgain && !IsDisposed);
            Redraw();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "The other calendar entries could not be read.");
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>Asks Outlook for the days on screen: only while the setting and the card's choice are on.</summary>
    public async Task LoadOutlookAsync(bool mayStart)
    {
        int call = ++_outlookCall;
        (DateTime from, DateTime to) = _loaded = Range;
        CalendarFeed feed = CalendarFeed.Empty;
        if (ShowOutlook && _feed is not null)
        {
            feed = await _feed.LoadAsync(new CalendarElementData { ShowOutlook = true }, Id, from, to, _zone, mayStart);
        }

        if (call != _outlookCall || IsDisposed)
        {
            return;
        }

        _outlook = feed.Entries;
        _outlookState = feed.Outlook;
        OutlookMessage = feed.OutlookMessage;
        OnPropertyChanged(nameof(CanOpenOutlook));
        Redraw();
    }

    private async Task SetShownAsync(bool remindersAndTasks, bool otherCards, bool outlook)
    {
        try
        {
            await ApplyAsync(core => core.SetShown(remindersAndTasks, otherCards, outlook));
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void OpenEntry(CalendarEntryViewModel? row)
    {
        switch (row?.Entry)
        {
            case { Kind: CalendarEntryKind.Own, Event: { } own } when ElementCore.Find(own.Id) is { } happening:
                Form = new CalendarEventForm(happening, isNew: false, _zone);
                break;
            case { BoardId: { } board, ItemId: { } item }:
                CardLinks.Open?.Invoke(board, item);
                break;
        }
    }

    private async Task SaveEventAsync()
    {
        if (_form?.Read() is not { } happening)
        {
            return;
        }

        bool saved = true;
        await ApplyAsync(core => saved = core.Save(happening, _clock));
        if (!saved)
        {
            PublishFull();
            return;
        }

        Form = null;
        _scheduler?.RequestCheck();
    }

    private async Task DeleteEventAsync()
    {
        if (_form is { IsNew: false, Id: var id })
        {
            await ApplyAsync(core => core.Remove(id));
            _scheduler?.RequestCheck();
        }

        Form = null;
    }

    private Task AddToOutlookAsync() =>
        _form is { IsNew: false } form && ElementCore.Find(form.Id) is { } happening
            ? CalendarExchange.AddToOutlookAsync(CalendarExchange.Filled(happening, this), _zone, AppServices, Notifications)
            : Task.CompletedTask;

    private async Task ImportAsync()
    {
        IElementFilePicker picker = GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance;
        if (picker.PickOpenFile("Import calendar file", IcsCalendar.FileFilter) is not { } path)
        {
            return;
        }

        IcsContent content;
        try
        {
            if (await Task.Run(() => new FileInfo(path).Length) > IcsCalendar.MaxFileBytes)
            {
                Notifications.Publish("File too large", "Calendar files up to 5 MB can be read.", ToastSeverity.Warning, NotificationCategory.Feature);
                return;
            }

            TimeZoneInfo zone = _zone;
            content = await Task.Run(() => IcsCalendar.Read(File.ReadAllText(path, Encoding.UTF8), zone));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notifications.Publish("Can't read the file", ex.Message, ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        if (content.Events.Count == 0)
        {
            Notifications.Publish("Nothing to import", content.Notes.Count > 0 ? string.Join(' ', content.Notes) : "The file has no events.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        ImportNotes = string.Join(' ', content.Notes);
        ImportRows = [.. content.Events.Select(e => new CalendarImportRow(e, _zone, Culture))];
    }

    private async Task AddImportedAsync()
    {
        List<CalendarEvent> chosen = [.. (_import ?? []).Where(r => r.IsSelected).Select(r => r.Event)];
        ImportRows = null;
        if (chosen.Count == 0)
        {
            return;
        }

        int added = 0;
        await ApplyAsync(core => added = chosen.Count(e => core.Save(e, _clock)));
        _scheduler?.RequestCheck();
        if (added < chosen.Count)
        {
            PublishFull();
        }

        Notifications.Publish("Imported", $"{added:N0} {(added == 1 ? "event" : "events")} added to \"{Title}\".", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private void PublishFull() =>
        Notifications.Publish("The card is full", $"One card holds {CalendarElementCore.MaxEvents:N0} events.", ToastSeverity.Warning, NotificationCategory.Feature);

    private void Export(IReadOnlyList<CalendarEvent> events) => _ = CalendarExchange.SaveAsync(events, Filled(Title), AppServices, Notifications, _zone);

    /// <summary>What is on screen, each series once. Outlook's appointments have no event and stay out.</summary>
    private IReadOnlyList<CalendarEvent> ShownEvents()
    {
        (DateTime from, DateTime to) = Range;
        return [.. ElementCore.Events.Where(e => e.Occurrences(from, to, _zone).Any()).Select(e => CalendarExchange.Filled(e, this)),
            .. _shared.Where(e => e.Event is not null).DistinctBy(e => e.Event!.Id).Select(e => CalendarExchange.Filled(e.Event!, this, e.BoardId))];
    }
}
