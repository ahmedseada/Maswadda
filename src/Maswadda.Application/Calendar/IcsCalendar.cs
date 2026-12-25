using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Calendar;

/// <summary>What a calendar file holds that a card can keep, and what was left out, in words for the user.</summary>
public sealed record IcsContent(IReadOnlyList<CalendarEvent> Events, IReadOnlyList<string> Notes);

/// <summary>
/// Reads and writes calendar files (.ics, RFC 5545), which Outlook, Google Calendar and others exchange. A file is
/// untrusted: sizes, lengths and dates are limited, only events are read, and nothing in it is opened or fetched.
/// </summary>
public static partial class IcsCalendar
{
    public const string FileFilter = "Calendar file (*.ics)|*.ics";
    public const int MaxFileBytes = 5 * 1024 * 1024;
    private const int MaxLineOctets = 75;
    private const int MaxValue = 20_000;
    private const int ZoneYears = 10;
    private const string UtcFormat = "yyyyMMdd'T'HHmmss'Z'";
    private const string LocalFormat = "yyyyMMdd'T'HHmmss";
    private const string DayFormat = "yyyyMMdd";
    private const string WeekdaysRule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR";

    /// <summary>The events as a calendar file. Repeating ones carry the time zone, so they keep their time over clock changes.</summary>
    public static string Write(IEnumerable<CalendarEvent> events, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(zone);
        List<CalendarEvent> all = [.. events.Select(e => e.Normalized())];
        var text = new StringBuilder();
        Line(text, "BEGIN:VCALENDAR");
        Line(text, "VERSION:2.0");
        Line(text, "PRODID:-//Maswadda//Calendar//EN");
        List<DateTime> zoned = [.. all.Where(IsZoned).Select(e => e.StartLocal(zone))];
        string zoneId = ZoneName(zone);
        if (zoned.Count > 0)
        {
            WriteZone(text, zone, zoneId, zoned.Min(), zoned.Max());
        }

        foreach (CalendarEvent item in all)
        {
            WriteEvent(text, item, now, zone, zoneId);
        }

        Line(text, "END:VCALENDAR");
        return text.ToString();
    }

    /// <summary>Reads the events of a file. Broken parts are left out and told in the notes; it never throws on bad text.</summary>
    public static IcsContent Read(string? text, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var notes = new List<string>();
        void Note(string note)
        {
            if (!notes.Contains(note, StringComparer.Ordinal))
            {
                notes.Add(note);
            }
        }

        var events = new List<CalendarEvent>();
        var stack = new Stack<string>();
        Dictionary<string, IcsLine>? current = null;
        int skipped = 0;
        bool isCalendar = false;
        foreach (IcsLine line in Lines(text ?? string.Empty))
        {
            if (line.Name == "BEGIN")
            {
                string part = line.Value.Trim().ToUpperInvariant();
                isCalendar |= part == "VCALENDAR";
                if (stack.Count > 20)
                {
                    break;
                }

                stack.Push(part);
                if (part == "VEVENT")
                {
                    current = new Dictionary<string, IcsLine>(StringComparer.Ordinal);
                }
                else if (part is "VTODO" or "VJOURNAL")
                {
                    Note("Tasks and journal entries in the file are left out.");
                }
            }
            else if (line.Name == "END")
            {
                string part = line.Value.Trim().ToUpperInvariant();
                if (stack.Count > 0 && stack.Peek() == part)
                {
                    stack.Pop();
                }

                if (part == "VEVENT" && current is not null)
                {
                    if (events.Count >= CalendarElementCore.MaxEvents)
                    {
                        Note($"Only the first {CalendarElementCore.MaxEvents:N0} events are read.");
                        break;
                    }

                    if (ReadEvent(current, zone, Note) is { } item)
                    {
                        events.Add(item);
                    }
                    else
                    {
                        skipped++;
                    }

                    current = null;
                }
            }
            else if (current is not null && stack.Count > 0)
            {
                string? key = stack.Peek() switch
                {
                    "VEVENT" => line.Name,
                    "VALARM" when line.Name == "TRIGGER" => "ALARM",
                    _ => null
                };
                if (key is not null)
                {
                    current.TryAdd(key, line);
                }
            }
        }

        if (!isCalendar)
        {
            Note("This is not a calendar file.");
        }
        else if (skipped > 0)
        {
            Note($"{skipped:N0} {(skipped == 1 ? "event" : "events")} left out: cancelled, without a usable date, or a changed time of a repeating event.");
        }

        return new IcsContent(events, notes);
    }

    private static bool IsZoned(CalendarEvent item) => !item.IsAllDay && item.Repeat != ReminderRepeat.None;

    private static void WriteEvent(StringBuilder text, CalendarEvent item, DateTimeOffset now, TimeZoneInfo zone, string zoneId)
    {
        DateTime start = item.StartLocal(zone);
        DateTime? end = item.EndLocal(zone);
        string At(DateTime value) => item.IsAllDay ? $";VALUE=DATE:{Text(value, DayFormat)}"
            : IsZoned(item) ? $";TZID={zoneId}:{Text(value, LocalFormat)}"
            : $":{ReminderElementCore.FromLocal(value, zone).UtcDateTime.ToString(UtcFormat, CultureInfo.InvariantCulture)}";
        Line(text, "BEGIN:VEVENT");
        Line(text, $"UID:{item.Id:D}@maswadda");
        Line(text, $"DTSTAMP:{now.UtcDateTime.ToString(UtcFormat, CultureInfo.InvariantCulture)}");
        Line(text, $"DTSTART{At(start)}");
        if (end is { } until)
        {
            Line(text, $"DTEND{At(until)}");
        }

        if (WriteRule(item.Repeat, start.Day) is { } rule)
        {
            Line(text, $"RRULE:{rule}");
        }

        Line(text, $"SUMMARY:{Escape(item.Title)}");
        if (item.Place is not null)
        {
            Line(text, $"LOCATION:{Escape(item.Place)}");
        }

        if (item.Note is not null)
        {
            Line(text, $"DESCRIPTION:{Escape(item.Note)}");
        }

        if (item.AlertMinutesBefore is { } minutes)
        {
            Line(text, "BEGIN:VALARM");
            Line(text, "ACTION:DISPLAY");
            Line(text, $"DESCRIPTION:{Escape(item.ShownTitle)}");
            Line(text, item.IsAllDay ? $"TRIGGER:{Trigger((ReminderElementCore.MorningHour * 60) - minutes)}" : $"TRIGGER:{Trigger(-minutes)}");
            Line(text, "END:VALARM");
        }

        Line(text, "END:VEVENT");
    }

    private static string Trigger(int minutes) => $"{(minutes < 0 ? "-" : string.Empty)}PT{Math.Abs(minutes).ToString(CultureInfo.InvariantCulture)}M";

    /// <summary>Our repeats as a rule. A month without the day uses its last day, which plain MONTHLY would skip.</summary>
    private static string? WriteRule(ReminderRepeat repeat, int day) => repeat switch
    {
        ReminderRepeat.Daily => "FREQ=DAILY",
        ReminderRepeat.Weekdays => WeekdaysRule,
        ReminderRepeat.Weekly => "FREQ=WEEKLY",
        ReminderRepeat.Monthly when day <= 28 => "FREQ=MONTHLY",
        ReminderRepeat.Monthly => $"FREQ=MONTHLY;BYMONTHDAY={string.Join(',', Enumerable.Range(28, day - 27))};BYSETPOS=-1",
        _ => null
    };

    private static ReminderRepeat? ReadRule(string value, DateTime start)
    {
        Dictionary<string, string> parts = value.ToUpperInvariant().Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).DistinctBy(p => p[0]).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
        parts.Remove("WKST");
        if (parts.Remove("INTERVAL", out string? interval) && interval != "1")
        {
            return null;
        }

        parts.Remove("FREQ", out string? frequency);
        string[] weekDays = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
        if (parts.Remove("BYDAY", out string? days))
        {
            var set = days.Split(',').ToHashSet(StringComparer.Ordinal);
            bool work = set.SetEquals(["MO", "TU", "WE", "TH", "FR"]) && frequency is "WEEKLY" or "DAILY";
            bool same = frequency == "WEEKLY" && set.SetEquals([weekDays[(int)start.DayOfWeek]]);
            return parts.Count > 0 ? null : work ? ReminderRepeat.Weekdays : same ? ReminderRepeat.Weekly : null;
        }

        if (frequency == "MONTHLY" && parts.Remove("BYMONTHDAY", out string? monthDays))
        {
            bool clamped = parts.Remove("BYSETPOS", out string? position) && position == "-1" && start.Day > 28
                && monthDays == string.Join(',', Enumerable.Range(28, start.Day - 27));
            bool plain = position is null && monthDays == start.Day.ToString(CultureInfo.InvariantCulture);
            if (!clamped && !plain)
            {
                return null;
            }
        }

        return parts.Count > 0 ? null : frequency switch
        {
            "DAILY" => ReminderRepeat.Daily,
            "WEEKLY" => ReminderRepeat.Weekly,
            "MONTHLY" => ReminderRepeat.Monthly,
            _ => null
        };
    }

    private static CalendarEvent? ReadEvent(Dictionary<string, IcsLine> fields, TimeZoneInfo zone, Action<string> note)
    {
        if (fields.ContainsKey("RECURRENCE-ID") ||
            (fields.TryGetValue("STATUS", out IcsLine? status) && status.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)) ||
            !fields.TryGetValue("DTSTART", out IcsLine? startLine) || ReadTime(startLine, zone, note) is not { } start)
        {
            return null;
        }

        DateTime? end = fields.TryGetValue("DTEND", out IcsLine? endLine) ? ReadTime(endLine, zone, note)?.Local
            : fields.TryGetValue("DURATION", out IcsLine? length) && ReadDuration(length.Value) is { } span ? start.Local + span : null;
        ReminderRepeat repeat = ReminderRepeat.None;
        if (fields.TryGetValue("RRULE", out IcsLine? rule))
        {
            ReminderRepeat? known = ReadRule(rule.Value, start.Local);
            repeat = known ?? ReminderRepeat.None;
            if (known is null)
            {
                note("Some repeats are of a kind Maswadda does not have (for example with an end date). Those events come once, at their first time.");
            }
        }

        if (fields.ContainsKey("RDATE") || (fields.ContainsKey("EXDATE") && repeat != ReminderRepeat.None))
        {
            note("Single extra or left-out times of repeating events are not kept.");
        }

        int? alert = null;
        if (fields.TryGetValue("ALARM", out IcsLine? alarm) && !alarm.Parameters.Contains("END", StringComparison.OrdinalIgnoreCase) && ReadDuration(alarm.Value) is { } trigger)
        {
            double before = -trigger.TotalMinutes + (start.IsDay ? ReminderElementCore.MorningHour * 60 : 0);
            alert = (int)Math.Clamp(before, 0, 28 * ReminderElementCore.MinutesPerDay);
        }

        string TextOf(string name) => fields.TryGetValue(name, out IcsLine? line) ? Unescape(line.Value) : string.Empty;
        return new CalendarEvent
        {
            Title = TextOf("SUMMARY"),
            StartUtc = ReminderElementCore.FromLocal(start.Local, zone),
            Day = start.IsDay ? DateOnly.FromDateTime(start.Local) : null,
            DurationMinutes = end > start.Local ? (int)Math.Min((end.Value - start.Local).TotalMinutes, ReminderElementCore.MaxDurationMinutes) : null,
            Place = TextOf("LOCATION"),
            Note = TextOf("DESCRIPTION"),
            Repeat = repeat,
            AlertMinutesBefore = alert
        }.Normalized();
    }

    /// <summary>A date or a time of the file on the clock of <paramref name="zone"/>.</summary>
    private static (DateTime Local, bool IsDay)? ReadTime(IcsLine line, TimeZoneInfo zone, Action<string> note)
    {
        string value = line.Value.Trim();
        bool Parse(string format, out DateTime parsed) =>
            DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) && parsed.Year is >= 1900 and <= 2200;
        if (Parse(DayFormat, out DateTime day))
        {
            return (day, true);
        }

        if (value.EndsWith('Z'))
        {
            value = value[..^1];
            return Parse(LocalFormat, out DateTime utc) ? (TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone), false) : null;
        }

        if (!Parse(LocalFormat, out DateTime local))
        {
            return null;
        }

        string? name = line.Parameter("TZID");
        if (name is null || string.Equals(name, ZoneName(zone), StringComparison.OrdinalIgnoreCase))
        {
            return (local, false);
        }

        if (FindZone(name) is not { } from)
        {
            note("A time zone in the file is not known here. Its times are read as this PC's time.");
            return (local, false);
        }

        return (DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(ReminderElementCore.FromLocal(local, from), zone).DateTime, DateTimeKind.Unspecified), false);
    }

    private static TimeZoneInfo? FindZone(string name)
    {
        if (name.Length > 100)
        {
            return null;
        }

        // Some programs write a path before the name: /mozilla.org/20050126_1/Europe/Paris.
        string[] parts = name.Trim('/', ' ').Split('/');
        return new[] { name, string.Join('/', parts.TakeLast(2)), string.Join('/', parts.TakeLast(3)) }
            .Select(id => TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? found) ? found : null)
            .FirstOrDefault(z => z is not null);
    }

    private static TimeSpan? ReadDuration(string value)
    {
        Match match = Duration().Match(value.Trim());
        if (!match.Success)
        {
            return null;
        }

        int Part(string name) => match.Groups[name].Success ? int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
        var span = new TimeSpan((Part("w") * 7) + Part("d"), Part("h"), Part("m"), Part("s"));
        return match.Groups["sign"].Value == "-" ? -span : span;
    }

    [GeneratedRegex(@"^(?<sign>[+-])?P(?:(?<w>\d{1,3})W)?(?:(?<d>\d{1,4})D)?(?:T(?:(?<h>\d{1,5})H)?(?:(?<m>\d{1,6})M)?(?:(?<s>\d{1,7})S)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Duration();

    private static string ZoneName(TimeZoneInfo zone) => TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? iana) ? iana : zone.Id;

    /// <summary>
    /// The clock changes of the zone, as the format asks for every zone that is named: each change from before the first
    /// event until ten years after the last one. Calendars that know the zone's name use their own rules anyway.
    /// </summary>
    private static void WriteZone(StringBuilder text, TimeZoneInfo zone, string zoneId, DateTime first, DateTime last)
    {
        Line(text, "BEGIN:VTIMEZONE");
        Line(text, $"TZID:{zoneId}");
        var hour = new DateTime(first.Year - 1, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime end = new(Math.Min(last.Year + ZoneYears, 9000), 1, 1, 0, 0, 0, DateTimeKind.Utc);
        TimeSpan offset = zone.GetUtcOffset(hour);
        WriteObservance(text, zone, hour, offset, offset);
        while (hour < end)
        {
            DateTime day = hour.AddDays(1);
            if (zone.GetUtcOffset(day) == offset)
            {
                hour = day;
                continue;
            }

            while (zone.GetUtcOffset(hour) == offset)
            {
                hour = hour.AddMinutes(30);
            }

            TimeSpan next = zone.GetUtcOffset(hour);
            WriteObservance(text, zone, hour, offset, next);
            offset = next;
        }

        Line(text, "END:VTIMEZONE");
    }

    private static void WriteObservance(StringBuilder text, TimeZoneInfo zone, DateTime utc, TimeSpan from, TimeSpan to)
    {
        string kind = zone.IsDaylightSavingTime(utc) ? "DAYLIGHT" : "STANDARD";
        Line(text, $"BEGIN:{kind}");
        Line(text, $"DTSTART:{Text(utc + from, LocalFormat)}");
        Line(text, $"TZOFFSETFROM:{Offset(from)}");
        Line(text, $"TZOFFSETTO:{Offset(to)}");
        Line(text, $"END:{kind}");
    }

    private static string Offset(TimeSpan offset) => (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hhmm", CultureInfo.InvariantCulture);

    private static string Text(DateTime value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal).Replace(",", "\\,", StringComparison.Ordinal)
            .ReplaceLineEndings("\n").Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                char next = text[++i];
                result.Append(next is 'n' or 'N' ? '\n' : next);
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }

    /// <summary>Writes a line, folded at 75 octets without cutting a character.</summary>
    private static void Line(StringBuilder text, string line)
    {
        int octets = 0;
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (octets + rune.Utf8SequenceLength > MaxLineOctets)
            {
                text.Append("\r\n ");
                octets = 1;
            }

            text.Append(rune);
            octets += rune.Utf8SequenceLength;
        }

        text.Append("\r\n");
    }

    /// <summary>The unfolded lines, split into name, parameters and value. A value that is too long is cut.</summary>
    private static IEnumerable<IcsLine> Lines(string text)
    {
        using var reader = new StringReader(text);
        var line = new StringBuilder();
        while (true)
        {
            string? next = reader.ReadLine();
            if (next is { Length: > 0 } && next[0] is ' ' or '\t')
            {
                if (line.Length < MaxValue)
                {
                    line.Append(next, 1, Math.Min(next.Length - 1, MaxValue - line.Length));
                }

                continue;
            }

            if (line.Length > 0 && Split(line.ToString()) is { } done)
            {
                yield return done;
            }

            if (next is null)
            {
                yield break;
            }

            line.Clear().Append(next, 0, Math.Min(next.Length, MaxValue));
        }
    }

    private static IcsLine? Split(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                string head = line[..i];
                int parameters = head.IndexOf(';', StringComparison.Ordinal);
                string name = (parameters < 0 ? head : head[..parameters]).Trim().ToUpperInvariant();
                return new IcsLine(name, parameters < 0 ? string.Empty : head[(parameters + 1)..], line[(i + 1)..]);
            }
        }

        return null;
    }

    private sealed record IcsLine(string Name, string Parameters, string Value)
    {
        public string? Parameter(string name) => Parameters.Split(';')
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1].Trim().Trim('"')).FirstOrDefault(v => v.Length > 0);
    }
}
