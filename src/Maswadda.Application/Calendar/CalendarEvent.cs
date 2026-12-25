using System.Globalization;
using System.Text.Json.Serialization;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Calendar;

/// <summary>
/// One event of a Calendar or Agenda card. A time is stored in UTC and repeats on the clock of the user's zone, as with
/// reminders; an all-day event is stored as its date, so it stays on its day in every zone.
/// </summary>
public sealed record CalendarEvent
{
    public const int MaxTitle = 300;
    public const int MaxPlace = 300;
    public const int MaxNote = 8_000;

    /// <summary>The choices for the alert: minutes before the start.</summary>
    public static IReadOnlyList<int> AlertChoices { get; } = [0, 5, 15, 30, 60, ReminderElementCore.MinutesPerDay];

    public Guid Id { get; init; } = Guid.NewGuid();

    public string Title { get; init; } = string.Empty;

    /// <summary>The start of an event with a time; not used for an all-day event.</summary>
    public DateTimeOffset StartUtc { get; init; }

    /// <summary>The first day of an all-day event; null for an event with a time.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Day { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DurationMinutes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Place { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ReminderRepeat Repeat { get; init; }

    /// <summary>Minutes before the start that the alert comes (an all-day event starts at 09:00 for this); null for no alert.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AlertMinutesBefore { get; init; }

    /// <summary>Alerts up to this moment are done: shown, or already past when the event was made.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? AlertedUntilUtc { get; init; }

    [JsonIgnore]
    public bool IsAllDay => Day is not null;

    /// <summary>The length that is used: null without an end, whole days for an all-day event.</summary>
    [JsonIgnore]
    public int? Length => ReminderElementCore.NormalizeDuration(DurationMinutes, IsAllDay);

    [JsonIgnore]
    public string ShownTitle => string.IsNullOrWhiteSpace(Title) ? "(no title)" : Title;

    public DateTime StartLocal(TimeZoneInfo zone) =>
        Day is { } day ? day.ToDateTime(TimeOnly.MinValue) : DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(StartUtc, zone).DateTime, DateTimeKind.Unspecified);

    public DateTime? EndLocal(TimeZoneInfo zone) => Length is { } minutes ? StartLocal(zone).AddMinutes(minutes) : null;

    /// <summary>The start times on the zone's clock whose span touches [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public IEnumerable<DateTime> Occurrences(DateTime from, DateTime to, TimeZoneInfo zone)
    {
        TimeSpan length = TimeSpan.FromMinutes(Length ?? 0);
        foreach (DateTime start in ReminderElementCore.LocalSchedule(StartLocal(zone), Repeat))
        {
            if (start >= to)
            {
                yield break;
            }

            if (start >= from || start + length > from)
            {
                yield return start;
            }
        }
    }

    /// <summary>When the alert of the occurrence at <paramref name="start"/> comes.</summary>
    public DateTimeOffset AlertAt(DateTime start, TimeZoneInfo zone) =>
        ReminderElementCore.FromLocal(IsAllDay ? start.AddHours(ReminderElementCore.MorningHour) : start, zone).AddMinutes(-(AlertMinutesBefore ?? 0));

    /// <summary>The first alert that has not been shown, with the start it belongs to; null when there is none.</summary>
    public (DateTimeOffset AtUtc, DateTime Start)? NextAlert(TimeZoneInfo zone)
    {
        if (AlertMinutesBefore is null)
        {
            return null;
        }

        foreach (DateTime start in ReminderElementCore.LocalSchedule(StartLocal(zone), Repeat))
        {
            DateTimeOffset at = AlertAt(start, zone);
            if (AlertedUntilUtc is not { } done || at > done)
            {
                return (at, start);
            }
        }

        return null;
    }

    /// <summary>The event with safe lengths of text and time, whatever was typed, stored or read from a file.</summary>
    public CalendarEvent Normalized() => this with
    {
        Id = Id == Guid.Empty ? Guid.NewGuid() : Id,
        Title = OutsideText.Clean(Title, MaxTitle),
        Place = NullIfEmpty(OutsideText.Clean(Place, MaxPlace)),
        Note = NullIfEmpty(OutsideText.Clean(Note, MaxNote, keepLines: true)),
        StartUtc = IsAllDay ? default : StartUtc,
        DurationMinutes = Length,
        Repeat = Enum.IsDefined(Repeat) ? Repeat : ReminderRepeat.None,
        AlertMinutesBefore = AlertMinutesBefore is { } minutes ? Math.Clamp(minutes, 0, 28 * ReminderElementCore.MinutesPerDay) : null
    };

    /// <summary>A reminder as an event, for the calendar, files and Outlook.</summary>
    public static CalendarEvent From(Guid id, string title, ReminderElementData reminder, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        return new CalendarEvent
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(reminder.Text) ? title : reminder.Text,
            StartUtc = reminder.DueAtUtc,
            Day = reminder.IsAllDay ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reminder.DueAtUtc, zone).DateTime) : null,
            DurationMinutes = reminder.DurationMinutes,
            Place = reminder.Place,
            Repeat = reminder.Repeat,
            AlertMinutesBefore = 0
        }.Normalized();
    }

    /// <summary>"Fri 25 Dec 2026 10:00 – 11:00", for text that leaves the card.</summary>
    public string DescribeTime(TimeZoneInfo zone) => CalendarText.Span(StartLocal(zone), EndLocal(zone), IsAllDay);

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
}

/// <summary>The words for times and repeats that leave a card as text.</summary>
public static class CalendarText
{
    private const string DayFormat = "ddd d MMM yyyy";

    public static string Span(DateTime start, DateTime? end, bool allDay)
    {
        string Text(DateTime value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
        if (allDay)
        {
            DateTime last = (end ?? start.AddDays(1)).AddDays(-1);
            return last.Date > start.Date ? $"{Text(start, DayFormat)} – {Text(last, DayFormat)}, all day" : $"{Text(start, DayFormat)}, all day";
        }

        string from = Text(start, $"{DayFormat} HH:mm");
        return end is { } to ? $"{from} – {Text(to, to.Date == start.Date ? "HH:mm" : $"{DayFormat} HH:mm")}" : from;
    }

    public static string Repeat(ReminderRepeat repeat) => repeat == ReminderRepeat.None ? string.Empty : $", repeats {repeat.ToString().ToLowerInvariant()}";

    public static string Alert(int minutes) => minutes switch
    {
        0 => "At the start",
        60 => "1 hour before",
        ReminderElementCore.MinutesPerDay => "1 day before",
        _ => $"{minutes} minutes before"
    };

    /// <summary>The culture for dates on screen: Windows' own, with the Gregorian calendar that the cards show.</summary>
    public static CultureInfo ScreenCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (culture.DateTimeFormat.Calendar is GregorianCalendar || culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() is not { } gregorian)
        {
            return culture;
        }

        var copy = (CultureInfo)culture.Clone();
        copy.DateTimeFormat.Calendar = gregorian;
        return copy;
    }
}
