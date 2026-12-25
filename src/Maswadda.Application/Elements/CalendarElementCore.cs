using System.Text;
using System.Text.Json.Serialization;
using Maswadda.Application.Calendar;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Elements;

[JsonConverter(typeof(JsonStringEnumConverter<CalendarView>))]
public enum CalendarView
{
    Month = 0,
    Week = 1
}

/// <summary>Stored data of a Calendar or Agenda card: its own events, and what else it shows (never copied into the card).</summary>
public sealed record CalendarElementData
{
    public IReadOnlyList<CalendarEvent> Events { get; init; } = [];

    public CalendarView View { get; init; }

    /// <summary>Also show the reminders and the tasks with a due date of every pad.</summary>
    public bool ShowRemindersAndTasks { get; init; }

    /// <summary>Also show the events of the other Calendar and Agenda cards.</summary>
    public bool ShowOtherCards { get; init; }

    /// <summary>Also show Outlook's appointments (works only while its setting is on).</summary>
    public bool ShowOutlook { get; init; }
}

/// <summary>Core of the Calendar and the Agenda card: they hold the same data and differ only in how they show it.</summary>
public sealed partial class CalendarElementCore : ElementCoreBase<CalendarElementData>
{
    /// <summary>The most events one card holds.</summary>
    public const int MaxEvents = 5_000;

    private readonly TimeZoneInfo _zone;

    public CalendarElementCore(CalendarElementData? data = null, TimeZoneInfo? zone = null)
        : base(data ?? new CalendarElementData())
    {
        _zone = zone ?? TimeZoneInfo.Local;
        IEnumerable<CalendarEvent> events = (Data.Events ?? []).Where(e => e is not null).Take(MaxEvents).Select(e => e.Normalized()).DistinctBy(e => e.Id);
        Data = Data with { Events = [.. events], View = Enum.IsDefined(Data.View) ? Data.View : CalendarView.Month };
    }

    public static CalendarElementCore Load(string? stored, TimeZoneInfo? zone = null) =>
        new(LoadData(stored, () => new CalendarElementData()), zone);

    public IReadOnlyList<CalendarEvent> Events => Data.Events;

    public CalendarEvent? Find(Guid id) => Data.Events.FirstOrDefault(e => e.Id == id);

    /// <summary>
    /// Adds the event, or replaces the one with its id. Alerts that would already be past stay silent.
    /// False when the card is full.
    /// </summary>
    public bool Save(CalendarEvent changed, IDateTimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(clock);
        CalendarEvent next = changed.Normalized() with { AlertedUntilUtc = changed.AlertMinutesBefore is null ? null : clock.UtcNow };
        List<CalendarEvent> events = [.. Data.Events];
        int index = events.FindIndex(e => e.Id == next.Id);
        if (index >= 0)
        {
            events[index] = next;
        }
        else if (events.Count >= MaxEvents)
        {
            return false;
        }
        else
        {
            events.Add(next);
        }

        Data = Data with { Events = events };
        return true;
    }

    public void Remove(Guid id) => Data = Data with { Events = [.. Data.Events.Where(e => e.Id != id)] };

    public void SetView(CalendarView view) => Data = Data with { View = view };

    public void SetShown(bool remindersAndTasks, bool otherCards, bool outlook) =>
        Data = Data with { ShowRemindersAndTasks = remindersAndTasks, ShowOtherCards = otherCards, ShowOutlook = outlook };

    /// <summary>When the next alert of any event comes; null when there is none.</summary>
    public DateTimeOffset? NextAlertUtc => Data.Events.Select(e => e.NextAlert(_zone)?.AtUtc).Min();

    /// <summary>The events whose alert has come, with the start they alert for. They are marked as shown.</summary>
    public IReadOnlyList<(CalendarEvent Event, DateTimeOffset AtUtc, DateTime Start)> TakeDueAlerts(DateTimeOffset now)
    {
        List<(CalendarEvent, DateTimeOffset, DateTime)> due = [];
        List<CalendarEvent> events = [];
        foreach (CalendarEvent item in Data.Events)
        {
            CalendarEvent rest = item;
            (DateTimeOffset AtUtc, DateTime Start)? last = null;
            while (rest.NextAlert(_zone) is { } next && next.AtUtc <= now)
            {
                // After a long break only the latest missed time of a repeating event is told.
                last = next;
                rest = rest with { AlertedUntilUtc = next.AtUtc };
            }

            if (last is { } alert)
            {
                due.Add((item, alert.AtUtc, alert.Start));
            }

            events.Add(rest);
        }

        if (due.Count > 0)
        {
            Data = Data with { Events = events };
        }

        return due;
    }

    public override string ToPlainText() => string.Join('\n', Sorted().Select(e => $"{e.DescribeTime(_zone)}: {e.ShownTitle}{Details(e)}"));

    public override string ToMarkdown(string title)
    {
        var text = new StringBuilder(MarkdownBlocks.Heading(title));
        foreach (CalendarEvent item in Sorted())
        {
            text.Append("- **").Append(item.DescribeTime(_zone)).Append("** ").Append(item.ShownTitle).Append(Details(item)).Append('\n');
        }

        return text.ToString();
    }

    private IEnumerable<CalendarEvent> Sorted() => Data.Events.OrderBy(e => e.StartLocal(_zone)).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase);

    private static string Details(CalendarEvent item) =>
        $"{CalendarText.Repeat(item.Repeat)}{(item.Place is null ? string.Empty : $", at {item.Place}")}{(item.Note is null ? string.Empty : $" ({item.Note.ReplaceLineEndings(" ")})")}";
}
