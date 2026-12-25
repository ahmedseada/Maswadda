using System.Globalization;
using Maswadda.Application.Elements;
using Maswadda.Application.Proposals;

namespace Maswadda.Application.Calendar;

/// <summary>The optional due date of a card marked as a task. It lives in the card's metadata as wall-clock text.</summary>
public static class TaskDue
{
    public const string MetadataName = "taskDue";
    private const string DayFormat = "yyyy-MM-dd";
    private const string TimeFormat = "yyyy-MM-dd HH:mm";

    public static ReadDate? Of(string? metadataJson) =>
        string.IsNullOrEmpty(metadataJson) || !metadataJson.Contains(MetadataName, StringComparison.Ordinal) ? null : Of(CardMetadata.Parse(metadataJson));

    public static ReadDate? Of(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return ReadExact(metadata.GetText(MetadataName));
    }

    public static CardMetadata With(CardMetadata metadata, ReadDate? due)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.WithText(MetadataName, due is { } value ? Format(value) : null);
    }

    /// <summary>What a person typed: 2026-12-31, 2026-12-31 14:30, or words ("tomorrow", "الخميس القادم الساعة 5"). Null when it is not clear.</summary>
    public static ReadDate? Read(string? words, DateTime now) => ReadExact(words?.Trim()) ?? DateWords.Read(words, now);

    public static string Format(ReadDate due) => due.Value.ToString(due.HasTime ? TimeFormat : DayFormat, CultureInfo.InvariantCulture);

    /// <summary>A task due on a day is late the day after; one with a time is late when the time has passed.</summary>
    public static bool IsOverdue(ReadDate due, DateTime now) => due.HasTime ? due.Value <= now : due.Value.Date < now.Date;

    private static ReadDate? ReadExact(string? text) =>
        DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time) ? new ReadDate(time, true)
        : DateTime.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day) ? new ReadDate(day, false)
        : null;
}
