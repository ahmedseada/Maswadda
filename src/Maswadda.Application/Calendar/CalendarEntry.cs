using System.Globalization;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Calendar;

/// <summary>Where a line on a Calendar or Agenda card comes from.</summary>
public enum CalendarEntryKind
{
    /// <summary>An event of the card itself.</summary>
    Own = 0,

    /// <summary>An event of another Calendar or Agenda card.</summary>
    OtherCard = 1,
    Reminder = 2,
    Task = 3,
    Outlook = 4
}

/// <summary>
/// One line on a Calendar or Agenda card: one occurrence, in wall-clock time. <paramref name="Event"/> is what it comes from
/// (the whole series); it is null for Outlook, whose appointments never leave the screen.
/// </summary>
public sealed record CalendarEntry(
    CalendarEntryKind Kind,
    string Title,
    DateTime Start,
    DateTime? End,
    bool IsAllDay,
    string? Place = null,
    string? Source = null,
    bool Repeats = false,
    bool IsDone = false,
    bool IsOverdue = false,
    Guid? BoardId = null,
    Guid? ItemId = null,
    CalendarEvent? Event = null)
{
    /// <summary>The entry covers a part of <paramref name="day"/>. One without an end belongs to the day it starts.</summary>
    public bool IsOn(DateTime day) => Start.Date == day.Date || (Start < day.Date && End > day.Date);

    public static IEnumerable<CalendarEntry> Of(
        CalendarEvent source, DateTime from, DateTime to, TimeZoneInfo zone, CalendarEntryKind kind, Guid? boardId = null, Guid? itemId = null, string? sourceName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        foreach (DateTime start in source.Occurrences(from, to, zone))
        {
            yield return new CalendarEntry(kind, source.ShownTitle, start, source.Length is { } minutes ? start.AddMinutes(minutes) : null, source.IsAllDay,
                source.Place, sourceName, source.Repeat != ReminderRepeat.None, BoardId: boardId, ItemId: itemId, Event: source);
        }
    }

    /// <summary>All-day entries first, then by time and title.</summary>
    public static IEnumerable<CalendarEntry> Sort(IEnumerable<CalendarEntry> entries) =>
        entries.OrderBy(e => e.Start.Date).ThenByDescending(e => e.IsAllDay).ThenBy(e => e.Start).ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase);
}

/// <summary>The days a Calendar card shows.</summary>
public static class CalendarGrid
{
    public const int MonthDays = 6 * 7;

    public static DateTime StartOfWeek(DateTime day, DayOfWeek firstDay) => day.Date.AddDays(-((7 + (int)day.DayOfWeek - (int)firstDay) % 7));

    /// <summary>The first of the six weeks that show the month of <paramref name="day"/>.</summary>
    public static DateTime StartOfMonthGrid(DateTime day, DayOfWeek firstDay) => StartOfWeek(new DateTime(day.Year, day.Month, 1), firstDay);
}

public enum AgendaGroupKind
{
    Overdue = 0,
    Today = 1,
    Tomorrow = 2,
    ThisWeek = 3,
    Later = 4
}

/// <summary>One heading of the agenda with its lines.</summary>
public sealed record AgendaGroup(AgendaGroupKind Kind, IReadOnlyList<CalendarEntry> Entries)
{
    /// <summary>How far ahead the agenda looks.</summary>
    public const int DaysAhead = 366;

    public string Title => Kind == AgendaGroupKind.ThisWeek ? "This week" : Kind.ToString();

    /// <summary>
    /// Sorts entries into Overdue, Today, Tomorrow, This week and Later. What is over and was not something to do is left
    /// out, and in Later a repeating entry is listed once, with its next time.
    /// </summary>
    public static IReadOnlyList<AgendaGroup> Build(IEnumerable<CalendarEntry> entries, DateTime now, DayOfWeek firstDay)
    {
        ArgumentNullException.ThrowIfNull(entries);
        DateTime today = now.Date;
        DateTime nextWeek = CalendarGrid.StartOfWeek(today, firstDay).AddDays(7);
        var groups = new SortedDictionary<AgendaGroupKind, List<CalendarEntry>>();
        var listed = new HashSet<Guid>();
        foreach (CalendarEntry entry in CalendarEntry.Sort(entries))
        {
            AgendaGroupKind? kind = entry switch
            {
                { IsOverdue: true } => AgendaGroupKind.Overdue,
                _ when entry.IsOn(today) || (entry.Start < today && entry.End > today) => AgendaGroupKind.Today,
                _ when entry.Start < today => null,
                _ when entry.Start < today.AddDays(2) => AgendaGroupKind.Tomorrow,
                _ when entry.Start < nextWeek => AgendaGroupKind.ThisWeek,
                _ => AgendaGroupKind.Later
            };

            if (kind is not { } group || (group == AgendaGroupKind.Later && entry is { Repeats: true, Event: { } series } && !listed.Add(series.Id)))
            {
                continue;
            }

            if (!groups.TryGetValue(group, out List<CalendarEntry>? list))
            {
                groups[group] = list = [];
            }

            list.Add(entry);
        }

        return [.. groups.Select(g => new AgendaGroup(g.Key, g.Value))];
    }
}
