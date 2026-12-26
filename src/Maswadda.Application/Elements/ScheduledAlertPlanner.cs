using Maswadda.Application.Calendar;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements;

/// <summary>A Timer, Reminder, Calendar or Agenda card as stored, from any pad.</summary>
public sealed record ScheduledElementRecord(Guid ItemId, Guid BoardId, CanvasItemType ItemType, string Title, string? TextContent, string? Metadata = null);

/// <summary>Reads every Timer, Reminder, Calendar and Agenda card across all pads, so alerts fire even for pads that are not open.</summary>
public interface IScheduledElementQuery
{
    Task<IReadOnlyList<ScheduledElementRecord>> GetScheduledElementsAsync(CancellationToken ct = default);
}

/// <summary>
/// An alert to show now. <see cref="UpdatedTextContent"/> is the element's new stored content (reminder marked fired,
/// timer finished or moved to its next phase) and must be saved so the alert is not repeated
/// (<see cref="ModeContent.Write"/>: <see cref="ItemType"/> is the mode it belongs to, not always the one the card shows).
/// </summary>
public sealed record ScheduledAlert(
    Guid ItemId,
    Guid BoardId,
    CanvasItemType ItemType,
    string Title,
    string Message,
    DateTimeOffset DueAtUtc,
    bool WasMissed,
    bool PlaySound,
    string UpdatedTextContent);

/// <summary>What is due now and when to check again.</summary>
public sealed record ScheduledAlertPlan(IReadOnlyList<ScheduledAlert> DueNow, DateTimeOffset? NextWakeUtc);

/// <summary>
/// Decides which Timer and Reminder alerts are due across all pads and when the next one falls due, so the UI needs a
/// single timer. Reminders that fell due before <c>appStartedAtUtc</c> are reported as missed (shown at startup).
/// </summary>
public static class ScheduledAlertPlanner
{
    public static ScheduledAlertPlan Plan(
        IEnumerable<ScheduledElementRecord> items,
        IDateTimeProvider clock,
        DateTimeOffset? appStartedAtUtc = null,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(clock);
        List<ScheduledAlert> due = [];
        DateTimeOffset? nextWake = null;

        // A timer that runs, a reminder and events go on while their card shows another mode.
        foreach (ScheduledElementRecord item in items.SelectMany(i =>
                     ModeContent.Kept(i.ItemType, i.Metadata).Select(k => i with { ItemType = k.Mode, TextContent = k.Text }).Prepend(i)))
        {
            switch (item.ItemType)
            {
                case CanvasItemType.Reminder:
                    PlanReminder(item, clock, appStartedAtUtc, zone, due, ref nextWake);
                    break;
                case CanvasItemType.Timer:
                    PlanTimer(item, clock, due, ref nextWake);
                    break;
                case CanvasItemType.Calendar or CanvasItemType.Agenda:
                    PlanEvents(item, clock, appStartedAtUtc, zone, due, ref nextWake);
                    break;
            }
        }

        due.Sort((a, b) => a.DueAtUtc.CompareTo(b.DueAtUtc));
        return new ScheduledAlertPlan(due, nextWake);
    }

    private static void PlanReminder(
        ScheduledElementRecord item,
        IDateTimeProvider clock,
        DateTimeOffset? appStartedAtUtc,
        TimeZoneInfo? zone,
        List<ScheduledAlert> due,
        ref DateTimeOffset? nextWake)
    {
        ReminderElementCore reminder = ReminderElementCore.Load(item.TextContent, clock, zone);
        if (reminder.IsDue)
        {
            bool missed = appStartedAtUtc is { } started && reminder.WasMissedBefore(started);
            DateTimeOffset dueAt = reminder.EffectiveDueUtc;
            string message = reminder.BuildNotificationMessage(missed);
            reminder.MarkFired();
            due.Add(new ScheduledAlert(item.ItemId, item.BoardId, item.ItemType, item.Title, message, dueAt, missed, true, reminder.Save()));
            return;
        }

        Earliest(ref nextWake, reminder.NextDueUtc);
    }

    private static void PlanEvents(
        ScheduledElementRecord item,
        IDateTimeProvider clock,
        DateTimeOffset? appStartedAtUtc,
        TimeZoneInfo? zone,
        List<ScheduledAlert> due,
        ref DateTimeOffset? nextWake)
    {
        CalendarElementCore calendar = CalendarElementCore.Load(item.TextContent, zone);
        IReadOnlyList<(CalendarEvent Event, DateTimeOffset AtUtc, DateTime Start)> alerts = calendar.TakeDueAlerts(clock.UtcNow);
        string updated = alerts.Count == 0 ? string.Empty : calendar.Save();
        foreach ((CalendarEvent happening, DateTimeOffset at, DateTime start) in alerts)
        {
            bool missed = at < appStartedAtUtc;
            DateTime? end = happening.Length is { } minutes ? start.AddMinutes(minutes) : null;
            string message = $"{CalendarText.Span(start, end, happening.IsAllDay)}{(happening.Place is null ? string.Empty : $", at {happening.Place}")}";
            due.Add(new ScheduledAlert(item.ItemId, item.BoardId, item.ItemType, happening.ShownTitle,
                missed ? $"{message} (while Maswadda was closed)" : message, at, missed, true, updated));
        }

        Earliest(ref nextWake, calendar.NextAlertUtc);
    }

    private static void PlanTimer(ScheduledElementRecord item, IDateTimeProvider clock, List<ScheduledAlert> due, ref DateTimeOffset? nextWake)
    {
        TimerElementCore timer = TimerElementCore.Load(item.TextContent, clock);
        TimerTickResult tick = timer.Tick();
        if (tick.JustFinished)
        {
            due.Add(new ScheduledAlert(
                item.ItemId,
                item.BoardId,
                item.ItemType,
                string.IsNullOrWhiteSpace(item.Title) ? tick.NotificationTitle ?? "Timer" : $"{item.Title}: {tick.NotificationTitle}",
                tick.NotificationMessage ?? string.Empty,
                tick.FinishedAtUtc ?? clock.UtcNow,
                tick.FinishedWhileAway,
                timer.Data.PlaySound,
                timer.Save()));
        }

        Earliest(ref nextWake, timer.NextDueUtc);
    }

    private static void Earliest(ref DateTimeOffset? current, DateTimeOffset? candidate)
    {
        if (candidate is { } value && (current is null || value < current))
        {
            current = value;
        }
    }
}
