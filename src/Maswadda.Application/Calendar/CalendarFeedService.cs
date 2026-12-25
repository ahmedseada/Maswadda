using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Calendar;

/// <summary>What a card shows from elsewhere, and how the call to Outlook ended (null when Outlook was not asked).</summary>
public sealed record CalendarFeed(IReadOnlyList<CalendarEntry> Entries, OutlookState? Outlook = null, string OutlookMessage = "")
{
    public static CalendarFeed Empty { get; } = new([]);
}

/// <summary>
/// Reads what a Calendar or Agenda card shows from other places: reminders, tasks with a due date and other calendar cards
/// of every pad, and Outlook. Everything is read from its source each time and nothing is stored.
/// </summary>
public sealed class CalendarFeedService
{
    private readonly IScheduledElementQuery _cards;
    private readonly TaskDashboardService _tasks;
    private readonly IDateTimeProvider _clock;
    private readonly ISettingsService? _settings;
    private readonly IOutlookCalendarPort? _outlook;

    public CalendarFeedService(IScheduledElementQuery cards, TaskDashboardService tasks, IDateTimeProvider clock, ISettingsService? settings = null, IOutlookCalendarPort? outlook = null)
    {
        _cards = cards ?? throw new ArgumentNullException(nameof(cards));
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _settings = settings;
        _outlook = outlook;
    }

    /// <summary>The setting is on and this build has the connection to classic Outlook.</summary>
    public bool IsOutlookOn => _outlook is not null && _settings?.Current.ShowOutlookCalendar == true;

    /// <summary>The entries that touch the range. Overdue reminders and tasks come too, however old they are.</summary>
    /// <param name="cardId">The card that asks; its own events are not part of the answer.</param>
    public async Task<CalendarFeed> LoadAsync(
        CalendarElementData show, Guid cardId, DateTime from, DateTime to, TimeZoneInfo zone, bool mayStartOutlook = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(zone);
        List<CalendarEntry> entries = [];
        if (show.ShowRemindersAndTasks || show.ShowOtherCards)
        {
            foreach (ScheduledElementRecord card in await _cards.GetScheduledElementsAsync(ct).ConfigureAwait(false))
            {
                if (card.ItemType == CanvasItemType.Reminder && show.ShowRemindersAndTasks)
                {
                    entries.AddRange(OfReminder(card, from, to, zone));
                }
                else if (card.ItemType is CanvasItemType.Calendar or CanvasItemType.Agenda && show.ShowOtherCards && card.ItemId != cardId)
                {
                    entries.AddRange(CalendarElementCore.Load(card.TextContent, zone).Events
                        .SelectMany(e => CalendarEntry.Of(e, from, to, zone, CalendarEntryKind.OtherCard, card.BoardId, card.ItemId, card.Title)));
                }
            }
        }

        if (show.ShowRemindersAndTasks)
        {
            DateTime now = TimeZoneInfo.ConvertTime(_clock.UtcNow, zone).DateTime;
            TaskDashboard tasks = await _tasks.LoadAsync(ct).ConfigureAwait(false);
            entries.AddRange(tasks.Pads.SelectMany(p => p.Tasks).Select(t => OfTask(t, now, zone)).OfType<CalendarEntry>()
                .Where(e => e.IsOverdue || (e.Start < to && (e.End ?? e.Start.AddTicks(1)) > from)));
        }

        if (!show.ShowOutlook || !IsOutlookOn)
        {
            return new CalendarFeed(entries);
        }

        OutlookResult<IReadOnlyList<OutlookAppointment>> outlook = await _outlook!.GetAppointmentsAsync(from, to, mayStartOutlook, ct).ConfigureAwait(false);
        entries.AddRange((outlook.Value ?? []).Select(a =>
            new CalendarEntry(CalendarEntryKind.Outlook, a.Subject.Length == 0 ? "(no title)" : a.Subject, a.Start, a.End, a.IsAllDay, a.Place, "Outlook", a.Repeats)));
        return new CalendarFeed(entries, outlook.State, outlook.Message);
    }

    private IEnumerable<CalendarEntry> OfReminder(ScheduledElementRecord card, DateTime from, DateTime to, TimeZoneInfo zone)
    {
        ReminderElementCore reminder = ReminderElementCore.Load(card.TextContent, _clock, zone);
        CalendarEvent happening = CalendarEvent.From(card.ItemId, card.Title, reminder.Data, zone);
        DateTime due = happening.StartLocal(zone);
        IEnumerable<CalendarEntry> shown = CalendarEntry.Of(happening, from, to, zone, CalendarEntryKind.Reminder, card.BoardId, card.ItemId, card.Title)
            .Select(e => e with { IsDone = reminder.IsDone, IsOverdue = reminder.IsOverdue && e.Start == due });
        bool visible = due < to && (due >= from || happening.EndLocal(zone) > from);
        if (reminder.IsSnoozed && !reminder.IsOverdue)
        {
            // A snoozed reminder is shown at the time it comes back.
            DateTime back = TimeZoneInfo.ConvertTime(reminder.EffectiveDueUtc, zone).DateTime;
            shown = shown.Where(e => e.Start != due);
            return back >= from && back < to
                ? shown.Prepend(new CalendarEntry(CalendarEntryKind.Reminder, happening.ShownTitle, back, null, false, happening.Place, card.Title,
                    happening.Repeat != ReminderRepeat.None, BoardId: card.BoardId, ItemId: card.ItemId, Event: happening))
                : shown;
        }

        return reminder.IsOverdue && !visible
            ? shown.Prepend(CalendarEntry.Of(happening, due, due.AddDays(1), zone, CalendarEntryKind.Reminder, card.BoardId, card.ItemId, card.Title).First() with { IsOverdue = true })
            : shown;
    }

    private static CalendarEntry? OfTask(TaskEntry task, DateTime now, TimeZoneInfo zone)
    {
        if (task.Due is not { } due)
        {
            return null;
        }

        var happening = new CalendarEvent
        {
            Id = task.ItemId,
            Title = task.Text,
            StartUtc = ReminderElementCore.FromLocal(due.Value, zone),
            Day = due.HasTime ? null : DateOnly.FromDateTime(due.Value)
        };
        return new CalendarEntry(CalendarEntryKind.Task, happening.ShownTitle, due.Value, due.HasTime ? null : due.Value.Date.AddDays(1), !due.HasTime, Source: task.CardTitle,
            IsDone: task.IsDone, IsOverdue: !task.IsDone && TaskDue.IsOverdue(due, now), BoardId: task.BoardId, ItemId: task.ItemId, Event: happening);
    }
}
