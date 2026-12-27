using System.Globalization;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.PadAgent;

/// <summary>Timers, reminders and events of the agent: how they are shown to the user, and as what they are stored.</summary>
public static class AgentTimes
{
    public const string Timer = "timer";
    public const string Reminder = "reminder";
    public const string Calendar = "calendar";

    // As a new event of the Calendar card.
    private const int EventMinutes = 60;

    /// <summary>"Friday, 25 December 2026, 17:00".</summary>
    public static string Day(ReadMoment when) =>
        when.Value.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture) + (when.HasTime ? when.Value.ToString(", HH:mm", CultureInfo.InvariantCulture) : ", all day");

    /// <summary>"1 hour 30 minutes".</summary>
    public static string Span(TimeSpan length) => string.Join(' ', new[]
    {
        Counted((int)length.TotalHours, "hour"), Counted(length.Minutes, "minute"), Counted(length.Seconds, "second")
    }.OfType<string>());

    public static string? Repeats(ReminderRepeat repeat) => repeat switch
    {
        ReminderRepeat.Daily => "Every day.",
        ReminderRepeat.Weekdays => "Every weekday, Monday to Friday.",
        ReminderRepeat.Weekly => "Every week.",
        ReminderRepeat.Monthly => "Every month.",
        _ => null
    };

    /// <summary>A look by the name the app shows.</summary>
    public static string LookOf(string theme) => theme == "dracula" ? "Dracula" : theme;

    /// <summary>The stored text of the timer, reminder or calendar that <paramref name="change"/> adds; a timer runs from now.</summary>
    public static (CanvasItemType Type, string Text) NewCard(AgentChange change, IDateTimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(change);
        switch (change.Action)
        {
            case AgentAction.Timer:
                var timer = new TimerElementCore(null, clock);
                timer.SetCountdown(change.Length);
                timer.Start();
                return (CanvasItemType.Timer, timer.Save());
            case AgentAction.Reminder:
                ReminderElementCore reminder = ReminderElementCore.CreateNew(change.Name, clock);
                reminder.RescheduleLocal(change.When!.Value.Value);
                reminder.SetRepeat(change.When.Value.Repeat);
                return (CanvasItemType.Reminder, reminder.Save());
            default:
                return (CanvasItemType.Calendar, WithEvent(null, change, clock)!);
        }
    }

    /// <summary>The stored text of a calendar with the event of <paramref name="change"/> in it; null when the calendar is full.</summary>
    public static string? WithEvent(string? calendar, AgentChange change, IDateTimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(change);
        CalendarElementCore events = CalendarElementCore.Load(calendar);
        ReadMoment when = change.When!.Value;
        var added = new CalendarEvent
        {
            Title = change.Name,
            Day = when.HasTime ? null : DateOnly.FromDateTime(when.Value),
            StartUtc = when.HasTime ? ReminderElementCore.FromLocal(when.Value, TimeZoneInfo.Local) : default,
            DurationMinutes = when.HasTime ? EventMinutes : null,
            Repeat = when.Repeat,
            AlertMinutesBefore = 0
        };
        return events.Save(added, clock) ? events.Save() : null;
    }

    private static string? Counted(int count, string unit) => count == 0 ? null : $"{count.ToString(CultureInfo.InvariantCulture)} {unit}{(count == 1 ? string.Empty : "s")}";
}
