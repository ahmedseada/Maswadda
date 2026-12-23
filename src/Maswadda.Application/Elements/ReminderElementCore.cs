using System.Globalization;
using System.Text.Json.Serialization;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Elements;

[JsonConverter(typeof(JsonStringEnumConverter<ReminderStatus>))]
public enum ReminderStatus
{
    /// <summary>Waiting for its due (or snoozed) time.</summary>
    Pending = 0,

    /// <summary>The notification was shown; waiting for Snooze or Done.</summary>
    Fired = 1,

    Done = 2
}

[JsonConverter(typeof(JsonStringEnumConverter<ReminderRepeat>))]
public enum ReminderRepeat
{
    None = 0,
    Daily = 1,
    Weekdays = 2,
    Weekly = 3,
    Monthly = 4
}

/// <summary>A snooze choice offered on the notification and the card.</summary>
public sealed record ReminderSnoozeOption(string Key, string Label);

/// <summary>Persisted data of a Reminder element. Times are stored in UTC.</summary>
public sealed record ReminderElementData
{
    public string Text { get; init; } = string.Empty;

    public DateTimeOffset DueAtUtc { get; init; }

    public ReminderStatus Status { get; init; } = ReminderStatus.Pending;

    public DateTimeOffset? SnoozedUntilUtc { get; init; }

    public DateTimeOffset? FiredAtUtc { get; init; }

    public DateTimeOffset? DoneAtUtc { get; init; }

    public ReminderRepeat Repeat { get; init; } = ReminderRepeat.None;
}

/// <summary>
/// Reminder element core: text plus a due date/time, due and missed detection, snooze, done and optional repeats.
/// All "now" values come from the injected clock; local-time rules (repeats, "tomorrow morning") use the given zone.
/// </summary>
public sealed partial class ReminderElementCore : ElementCoreBase<ReminderElementData>
{
    public const int MorningHour = 9;

    private readonly IDateTimeProvider _clock;
    private readonly TimeZoneInfo _zone;

    public ReminderElementCore(ReminderElementData? data, IDateTimeProvider clock, TimeZoneInfo? zone = null)
        : base(data ?? new ReminderElementData())
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _zone = zone ?? TimeZoneInfo.Local;
        if (Data.DueAtUtc == default)
        {
            Data = Data with { DueAtUtc = DefaultDueAt(_clock.UtcNow) };
        }
    }

    public static ReminderElementCore Load(string? stored, IDateTimeProvider clock, TimeZoneInfo? zone = null) =>
        new(LoadData(stored, () => new ReminderElementData(), legacy => new ReminderElementData { Text = legacy.Trim() }), clock, zone);

    /// <summary>A new reminder due one hour from now, rounded up to the next 5 minutes.</summary>
    public static ReminderElementCore CreateNew(string? text, IDateTimeProvider clock, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new ReminderElementCore(new ReminderElementData { Text = text?.Trim() ?? string.Empty, DueAtUtc = DefaultDueAt(clock.UtcNow) }, clock, zone);
    }

    public static IReadOnlyList<ReminderSnoozeOption> SnoozeOptions { get; } =
    [
        new("5m", "5 minutes"),
        new("15m", "15 minutes"),
        new("1h", "1 hour"),
        new("tomorrow", "Tomorrow morning")
    ];

    public string Text => Data.Text;

    public ReminderStatus Status => Data.Status;

    public bool IsDone => Data.Status == ReminderStatus.Done;

    public bool IsSnoozed => Data.Status == ReminderStatus.Pending && Data.SnoozedUntilUtc is not null;

    /// <summary>When the reminder next fires: the snooze time while snoozed, otherwise the due time.</summary>
    public DateTimeOffset EffectiveDueUtc => Data.SnoozedUntilUtc ?? Data.DueAtUtc;

    /// <summary>True when a pending reminder's time has come and its notification should be shown.</summary>
    public bool IsDue => Data.Status == ReminderStatus.Pending && EffectiveDueUtc <= _clock.UtcNow;

    /// <summary>True when the due time has passed and the reminder is not done (fired or not).</summary>
    public bool IsOverdue => Data.Status != ReminderStatus.Done && EffectiveDueUtc <= _clock.UtcNow;

    /// <summary>True when the reminder fell due before <paramref name="appStartedAtUtc"/>, i.e. while the app was closed.</summary>
    public bool WasMissedBefore(DateTimeOffset appStartedAtUtc) =>
        Data.Status == ReminderStatus.Pending && EffectiveDueUtc < appStartedAtUtc;

    /// <summary>When the scheduler should next wake for this reminder; null when nothing is pending.</summary>
    public DateTimeOffset? NextDueUtc => Data.Status == ReminderStatus.Pending ? EffectiveDueUtc : null;

    public DateTime DueLocal => TimeZoneInfo.ConvertTime(Data.DueAtUtc, _zone).DateTime;

    public void SetText(string? text) => Data = Data with { Text = text?.Trim() ?? string.Empty };

    public void SetRepeat(ReminderRepeat repeat) => Data = Data with { Repeat = repeat };

    /// <summary>Sets a new due time and re-arms the reminder.</summary>
    public void Reschedule(DateTimeOffset dueAtUtc) =>
        Data = Data with { DueAtUtc = dueAtUtc.ToUniversalTime(), Status = ReminderStatus.Pending, SnoozedUntilUtc = null, FiredAtUtc = null, DoneAtUtc = null };

    /// <summary>Sets the due time from a wall-clock time in the reminder's zone (what a date/time picker returns).</summary>
    public void RescheduleLocal(DateTime localDueTime) => Reschedule(FromLocal(localDueTime));

    /// <summary>Records that the notification was shown.</summary>
    public void MarkFired() => Data = Data with { Status = ReminderStatus.Fired, FiredAtUtc = _clock.UtcNow };

    public void Snooze(TimeSpan duration)
    {
        TimeSpan safe = duration <= TimeSpan.Zero ? TimeSpan.FromMinutes(5) : duration;
        SnoozeUntil(_clock.UtcNow + safe);
    }

    public void SnoozeUntil(DateTimeOffset untilUtc) =>
        Data = Data with { Status = ReminderStatus.Pending, SnoozedUntilUtc = untilUtc.ToUniversalTime(), FiredAtUtc = null };

    /// <summary>Snoozes with one of <see cref="SnoozeOptions"/>.</summary>
    public void Snooze(string optionKey) => SnoozeUntil(GetSnoozeTarget(optionKey));

    /// <summary>The UTC time a snooze option resolves to ("tomorrow" = 09:00 local tomorrow).</summary>
    public DateTimeOffset GetSnoozeTarget(string optionKey)
    {
        DateTimeOffset now = _clock.UtcNow;
        return optionKey switch
        {
            "5m" => now.AddMinutes(5),
            "15m" => now.AddMinutes(15),
            "1h" => now.AddHours(1),
            "tomorrow" => FromLocal(TimeZoneInfo.ConvertTime(now, _zone).Date.AddDays(1).AddHours(MorningHour)),
            _ => throw new ArgumentException($"Unknown snooze option '{optionKey}'.", nameof(optionKey))
        };
    }

    /// <summary>Completes the reminder. A repeating reminder moves to its next occurrence after now instead.</summary>
    public void MarkDone()
    {
        DateTimeOffset now = _clock.UtcNow;
        if (Data.Repeat == ReminderRepeat.None)
        {
            Data = Data with { Status = ReminderStatus.Done, DoneAtUtc = now, SnoozedUntilUtc = null };
            return;
        }

        DateTimeOffset next = NextOccurrence(Data.DueAtUtc, Data.Repeat, now, _zone);
        Data = Data with { DueAtUtc = next, Status = ReminderStatus.Pending, SnoozedUntilUtc = null, FiredAtUtc = null, DoneAtUtc = null };
    }

    /// <summary>Undoes Done.</summary>
    public void Reopen()
    {
        if (Data.Status == ReminderStatus.Done)
        {
            Data = Data with { Status = ReminderStatus.Pending, DoneAtUtc = null };
        }
    }

    /// <summary>
    /// The first occurrence of a repeating schedule strictly after <paramref name="afterUtc"/>, keeping the original local
    /// wall-clock time across DST changes. Monthly keeps the day of month, clamped to shorter months.
    /// </summary>
    public static DateTimeOffset NextOccurrence(DateTimeOffset dueUtc, ReminderRepeat repeat, DateTimeOffset afterUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (repeat == ReminderRepeat.None)
        {
            return dueUtc;
        }

        DateTime anchor = TimeZoneInfo.ConvertTime(dueUtc, zone).DateTime;
        for (int step = 1; step < 100_000; step++)
        {
            DateTime candidate = repeat switch
            {
                ReminderRepeat.Daily => anchor.AddDays(step),
                ReminderRepeat.Weekdays => anchor.AddDays(step),
                ReminderRepeat.Weekly => anchor.AddDays(7 * step),
                ReminderRepeat.Monthly => AddMonthsKeepingDay(anchor, step),
                _ => anchor
            };

            if (repeat == ReminderRepeat.Weekdays && candidate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            DateTimeOffset utc = FromLocal(candidate, zone);
            if (utc > afterUtc)
            {
                return utc;
            }
        }

        throw new InvalidOperationException("No next occurrence could be computed.");
    }

    /// <summary>A short relative description, e.g. "Due in 25 min", "Overdue by 2 h", "Snoozed until 14:30", "Done".</summary>
    public string DescribeDue()
    {
        if (IsDone)
        {
            return "Done";
        }

        DateTimeOffset now = _clock.UtcNow;
        TimeSpan delta = EffectiveDueUtc - now;
        if (IsSnoozed && delta > TimeSpan.Zero)
        {
            return $"Snoozed until {FormatLocal(EffectiveDueUtc, includeDate: !IsSameLocalDay(EffectiveDueUtc, now))}";
        }

        return delta > TimeSpan.Zero ? $"Due in {FormatSpan(delta)}" : delta > -TimeSpan.FromMinutes(1) ? "Due now" : $"Overdue by {FormatSpan(-delta)}";
    }

    /// <summary>The due time in the reminder's zone, e.g. "Thu 24 Dec 2026 09:00".</summary>
    public string FormatDueLocal() => FormatLocal(Data.DueAtUtc, includeDate: true);

    /// <summary>Notification text for a due reminder.</summary>
    public string BuildNotificationMessage(bool wasMissed)
    {
        string what = string.IsNullOrWhiteSpace(Data.Text) ? "Reminder" : Data.Text;
        return wasMissed ? $"{what} (was due {FormatDueLocal()} while Maswadda was closed)" : what;
    }

    public override string ToPlainText()
    {
        string state = IsDone ? " (done)" : string.Empty;
        string repeat = Data.Repeat == ReminderRepeat.None ? string.Empty : $", repeats {Data.Repeat.ToString().ToLowerInvariant()}";
        return $"Reminder: {Data.Text} - due {FormatDueLocal()}{repeat}{state}";
    }

    public override string ToMarkdown(string title)
    {
        string repeat = Data.Repeat == ReminderRepeat.None ? string.Empty : $" (repeats {Data.Repeat.ToString().ToLowerInvariant()})";
        string text = string.IsNullOrWhiteSpace(Data.Text) ? "Reminder" : Data.Text;
        return MarkdownBlocks.Heading(title) + MarkdownBlocks.TaskItem($"{text} - due **{FormatDueLocal()}**{repeat}", IsDone);
    }

    private static DateTimeOffset DefaultDueAt(DateTimeOffset nowUtc)
    {
        DateTimeOffset target = nowUtc.AddHours(1);
        long fiveMinutes = TimeSpan.FromMinutes(5).Ticks;
        long ticks = ((target.UtcTicks + fiveMinutes - 1) / fiveMinutes) * fiveMinutes;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private DateTimeOffset FromLocal(DateTime local) => FromLocal(local, _zone);

    private static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo zone)
    {
        DateTime unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            // Skipped by a DST jump: move forward past the gap.
            unspecified = unspecified.AddHours(1);
        }

        TimeSpan offset = zone.IsAmbiguousTime(unspecified)
            ? zone.GetAmbiguousTimeOffsets(unspecified).Max()
            : zone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static DateTime AddMonthsKeepingDay(DateTime anchor, int months)
    {
        DateTime firstOfTarget = new DateTime(anchor.Year, anchor.Month, 1).AddMonths(months);
        int day = Math.Min(anchor.Day, DateTime.DaysInMonth(firstOfTarget.Year, firstOfTarget.Month));
        return new DateTime(firstOfTarget.Year, firstOfTarget.Month, day, anchor.Hour, anchor.Minute, anchor.Second, DateTimeKind.Unspecified);
    }

    private bool IsSameLocalDay(DateTimeOffset a, DateTimeOffset b) =>
        TimeZoneInfo.ConvertTime(a, _zone).Date == TimeZoneInfo.ConvertTime(b, _zone).Date;

    private string FormatLocal(DateTimeOffset utc, bool includeDate)
    {
        DateTime local = TimeZoneInfo.ConvertTime(utc, _zone).DateTime;
        return local.ToString(includeDate ? "ddd d MMM yyyy HH:mm" : "HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatSpan(TimeSpan span)
    {
        if (span.TotalMinutes < 60)
        {
            return $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} min";
        }

        if (span.TotalHours < 48)
        {
            return $"{(int)Math.Round(span.TotalHours)} h";
        }

        return $"{(int)Math.Round(span.TotalDays)} days";
    }
}
