using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Reminder: one task row "Text (due yyyy-MM-dd HH:mm)", ticked when done — so it reads naturally in a
/// task list or note and converts back with its due time. A line of text becomes a reminder due in an hour.
/// </summary>
public sealed partial class ReminderElementCore : IConvertibleElementCore<ReminderElementCore>
{
    public const string DueFormat = "yyyy-MM-dd HH:mm";

    public static ReminderElementCore LoadForConversion(string? stored, ElementConversionContext context) =>
        Load(stored, context.Clock, context.TimeZone);

    public ElementContent ToContent()
    {
        string due = TimeZoneInfo.ConvertTime(Data.DueAtUtc, _zone).ToString(DueFormat, CultureInfo.InvariantCulture);
        string repeat = Data.Repeat == ReminderRepeat.None ? string.Empty : $", repeats {Data.Repeat.ToString().ToLowerInvariant()}";
        return new ElementContent([new ListItemBlock($"{Data.Text} (due {due}{repeat})", 0, IsDone)]);
    }

    public static ContentImport<ReminderElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (content.IsSensitive)
        {
            return ContentImport<ReminderElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content);
        if (items.Count == 0)
        {
            return ContentImport<ReminderElementCore>.Reject(ConversionMessages.EmptyRefused);
        }

        var losses = new ConversionLosses();
        if (items.Count > 1)
        {
            losses.Add("Only the first line becomes the reminder. Use Split to make one reminder per line.");
        }

        OutlineItem first = items[0];
        string text = first.Text;
        DateTimeOffset? due = null;
        ReminderRepeat repeat = ReminderRepeat.None;
        Match suffix = DueSuffix().Match(text);
        if (suffix.Success &&
            DateTime.TryParseExact(suffix.Groups["due"].Value, DueFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local))
        {
            due = FromLocal(local, context.TimeZone);
            text = text[..suffix.Index].TrimEnd();
            if (suffix.Groups["repeat"].Success && Enum.TryParse(suffix.Groups["repeat"].Value, ignoreCase: true, out ReminderRepeat parsed))
            {
                repeat = parsed;
            }
        }

        ReminderElementCore core = CreateNew(text, context.Clock, context.TimeZone);
        if (due is not null)
        {
            core.Data = core.Data with { DueAtUtc = due.Value };
        }

        core.Data = core.Data with { Repeat = repeat };
        if (first.Checked == true)
        {
            core.Data = core.Data with { Status = ReminderStatus.Done, DoneAtUtc = context.Clock.UtcNow };
        }

        return ContentImport<ReminderElementCore>.Accept(core, losses, ContentText.Shorten(text, 48));
    }

    [GeneratedRegex(@"\s*\(due (?<due>\d{4}-\d{2}-\d{2} \d{2}:\d{2})(?:, repeats (?<repeat>\w+))?\)\s*$")]
    private static partial Regex DueSuffix();
}
