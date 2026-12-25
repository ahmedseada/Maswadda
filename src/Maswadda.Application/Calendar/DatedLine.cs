using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Calendar;

/// <summary>
/// The one-line form of a dated thing, used when Reminder, Calendar and Agenda cards become another card and back:
/// "Call Ann (due 2026-12-25 10:00 - 11:00, repeats weekly)", or without a time for a whole day.
/// </summary>
public sealed partial record DatedLine(string Text, DateTime Start, DateTime? End, bool IsAllDay, ReminderRepeat Repeat)
{
    private const string Day = "yyyy-MM-dd";
    private const string Time = "yyyy-MM-dd HH:mm";

    public override string ToString()
    {
        string At(DateTime value) => value.ToString(IsAllDay ? Day : Time, CultureInfo.InvariantCulture);
        DateTime? end = IsAllDay ? End?.AddDays(-1) : End;
        string until = end > Start ? $" - {(end.Value.Date == Start.Date ? end.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : At(end.Value))}" : string.Empty;
        return $"{Text} (due {At(Start)}{until}{CalendarText.Repeat(Repeat)})";
    }

    /// <summary>Reads a line that ends with a date in that form; null when it has none.</summary>
    public static DatedLine? Read(string? line)
    {
        Match match = Suffix().Match(line ?? string.Empty);
        if (!match.Success || ReadAt(match.Groups["start"].Value) is not { } start)
        {
            return null;
        }

        bool allDay = match.Groups["start"].Length == Day.Length;
        string endText = match.Groups["end"].Value;
        DateTime? end = endText.Length == 0 ? null : ReadAt(endText.Length == 5 ? $"{start.ToString(Day, CultureInfo.InvariantCulture)} {endText}" : endText);
        end = allDay ? (end ?? start).AddDays(1) : end;
        _ = Enum.TryParse(match.Groups["repeat"].Value, ignoreCase: true, out ReminderRepeat repeat);
        return new DatedLine(line![..match.Index].TrimEnd(), start, end > start ? end : null, allDay, Enum.IsDefined(repeat) ? repeat : ReminderRepeat.None);
    }

    /// <summary>The length in minutes for a card's data; null without an end.</summary>
    public int? Minutes => End is { } end ? (int)Math.Min((end - Start).TotalMinutes, ReminderElementCore.MaxDurationMinutes) : null;

    private static DateTime? ReadAt(string text) =>
        DateTime.TryParseExact(text, [Time, Day], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value) && value.Year is >= 1900 and <= 9000 ? value : null;

    [GeneratedRegex(@"\s*\(due (?<start>\d{4}-\d{2}-\d{2}(?: \d{2}:\d{2})?)(?: - (?<end>\d{4}-\d{2}-\d{2}(?: \d{2}:\d{2})?|\d{2}:\d{2}))?(?:, repeats (?<repeat>[A-Za-z]+))?\)\s*$")]
    private static partial Regex Suffix();
}
