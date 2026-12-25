using System.Globalization;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;

namespace Maswadda.Infrastructure.Outlook;

/// <summary>
/// Reads and adds appointments of classic Outlook's own calendar. It reads only the subject, times, place and whether it
/// repeats: none of these make Outlook ask its security question. It never changes, sends or deletes anything.
/// </summary>
public sealed class ClassicOutlookCalendar : IOutlookCalendarPort
{
    private const int CalendarFolder = 9;
    private const int AppointmentItem = 1;
    private const int MaxAppointments = 2_000;
    private const int MaxLooked = 10_000;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly OutlookSession _outlook;

    public ClassicOutlookCalendar(OutlookSession outlook)
    {
        _outlook = outlook ?? throw new ArgumentNullException(nameof(outlook));
    }

    public Task<OutlookResult<IReadOnlyList<OutlookAppointment>>> GetAppointmentsAsync(DateTime from, DateTime to, bool mayStart, CancellationToken ct = default) =>
        _outlook.RunAsync<IReadOnlyList<OutlookAppointment>>(mayStart, Limit, (program, scope, started) => Read(program, scope, started, from, to), ct);

    public Task<OutlookResult<bool>> AddAsync(CalendarEvent happening, TimeZoneInfo zone, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(happening);
        ArgumentNullException.ThrowIfNull(zone);
        return _outlook.RunAsync<bool>(true, Limit, (program, scope, _) => Add(program, scope, happening.Normalized(), zone), ct);
    }

    /// <summary>
    /// Repeating appointments come as single times only in this order: sort by start, include recurrences, then filter.
    /// Count means nothing then, so the items are walked, with an upper limit.
    /// </summary>
    private static List<OutlookAppointment> Read(dynamic program, OutlookScope scope, bool started, DateTime from, DateTime to)
    {
        dynamic space = scope.Keep(program.GetNamespace("MAPI"));
        dynamic folder = scope.Keep(space.GetDefaultFolder(CalendarFolder));
        if (started)
        {
            // The user asked to open Outlook: without a window it would close again after this call.
            folder.Display();
        }

        dynamic items = scope.Keep(folder.Items);
        items.Sort("[Start]");
        items.IncludeRecurrences = true;
        dynamic found = scope.Keep(items.Restrict($"[Start] < '{FilterDate(to.AddDays(1))}' AND [End] > '{FilterDate(from.AddDays(-1))}'"));

        List<OutlookAppointment> appointments = [];
        object? item = found.GetFirst();
        for (int looked = 0; item is not null && looked < MaxLooked && appointments.Count < MaxAppointments; looked++)
        {
            object? next;
            try
            {
                dynamic current = item;
                DateTime start = DateTime.SpecifyKind((DateTime)current.Start, DateTimeKind.Unspecified);
                DateTime end = DateTime.SpecifyKind((DateTime)current.End, DateTimeKind.Unspecified);
                if (start < to && (end > from || start >= from))
                {
                    appointments.Add(new OutlookAppointment(
                        OutsideText.Clean((string?)current.Subject, CalendarEvent.MaxTitle), start, end, (bool)current.AllDayEvent,
                        OutsideText.Clean((string?)current.Location, CalendarEvent.MaxPlace), (bool)current.IsRecurring));
                }

                next = start > to.AddDays(2) ? null : found.GetNext();
            }
            finally
            {
                OutlookScope.Release(item);
            }

            item = next;
        }

        OutlookScope.Release(item);
        return appointments;
    }

    /// <summary>
    /// Outlook reads the date by Windows' regional settings and wants no seconds. Windows' own settings are the current
    /// culture; signs that only steer the text are taken out. The filter is a day wider, and the exact edges are checked above.
    /// </summary>
    public static string FilterDate(DateTime value) =>
        string.Concat(value.ToString("g", CultureInfo.CurrentCulture)
            .Select(c => c is '\u202F' or '\u00A0' ? ' ' : c).Where(c => c is not ('\u200E' or '\u200F' or '\u061C' or '\'')));

    private static bool Add(dynamic program, OutlookScope scope, CalendarEvent happening, TimeZoneInfo zone)
    {
        dynamic space = scope.Keep(program.GetNamespace("MAPI"));
        scope.Keep(space.GetDefaultFolder(CalendarFolder));
        dynamic item = scope.Keep(program.CreateItem(AppointmentItem));
        DateTime start = happening.StartLocal(zone);
        item.Subject = happening.Title;
        item.AllDayEvent = happening.IsAllDay;
        item.Start = start;
        item.End = happening.EndLocal(zone) ?? start;
        item.Location = happening.Place ?? string.Empty;
        if (happening.Note is not null)
        {
            item.Body = happening.Note;
        }

        // Outlook counts the alert of a whole day from midnight; one that comes later on that day has no place there.
        int? alert = happening.IsAllDay ? happening.AlertMinutesBefore - (ReminderElementCore.MorningHour * 60) : happening.AlertMinutesBefore;
        item.ReminderSet = alert >= 0;
        if (alert >= 0)
        {
            item.ReminderMinutesBeforeStart = alert.Value;
        }

        if (happening.Repeat != ReminderRepeat.None)
        {
            const int Daily = 0, Weekly = 1, Monthly = 2, MondayToFriday = 2 | 4 | 8 | 16 | 32;
            dynamic pattern = scope.Keep(item.GetRecurrencePattern());
            pattern.RecurrenceType = happening.Repeat switch { ReminderRepeat.Daily => Daily, ReminderRepeat.Monthly => Monthly, _ => Weekly };
            if (happening.Repeat is ReminderRepeat.Weekly or ReminderRepeat.Weekdays)
            {
                pattern.DayOfWeekMask = happening.Repeat == ReminderRepeat.Weekdays ? MondayToFriday : 1 << (int)start.DayOfWeek;
            }
            else if (happening.Repeat == ReminderRepeat.Monthly)
            {
                pattern.DayOfMonth = start.Day;
            }

            pattern.PatternStartDate = start.Date;
            pattern.NoEndDate = true;
        }

        item.Save();
        return true;
    }
}
