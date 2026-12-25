using Maswadda.Application.Calendar;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Reminder: one task row "Text (due yyyy-MM-dd HH:mm)", ticked when done — so it reads naturally in a
/// task list or note and converts back with its due time. A line of text becomes a reminder due in an hour.
/// </summary>
public sealed partial class ReminderElementCore : IConvertibleElementCore<ReminderElementCore>
{
    public static ReminderElementCore LoadForConversion(string? stored, ElementConversionContext context) =>
        Load(stored, context.Clock, context.TimeZone);

    public ElementContent ToContent()
    {
        DateTime start = Data.IsAllDay ? DueLocal.Date : DueLocal;
        var line = new DatedLine(Data.Text, start, DurationMinutes is { } minutes ? start.AddMinutes(minutes) : null, Data.IsAllDay, Data.Repeat);
        List<ContentBlock> rows = [new ListItemBlock(line.ToString(), 0, IsDone)];
        if (Data.Place is { } place)
        {
            rows.Add(new ListItemBlock(CalendarElementCore.PlaceRow + place, 1));
        }

        return new ElementContent(rows);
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
        string? readPlace = items.Count > 1 && items[1].Text.StartsWith(CalendarElementCore.PlaceRow, StringComparison.Ordinal)
            ? items[1].Text[CalendarElementCore.PlaceRow.Length..]
            : null;
        if (items.Count > (readPlace is null ? 1 : 2))
        {
            losses.Add("Only the first line becomes the reminder. Use Split to make one reminder per line.");
        }

        OutlineItem first = items[0];
        string text = first.Text;
        DatedLine? dated = DatedLine.Read(text);
        text = dated?.Text ?? text;
        ReminderElementCore core = CreateNew(text, context.Clock, context.TimeZone);
        if (dated is not null)
        {
            core.Data = core.Data with
            {
                DueAtUtc = FromLocal(dated.IsAllDay ? dated.Start.AddHours(MorningHour) : dated.Start, context.TimeZone),
                IsAllDay = dated.IsAllDay,
                DurationMinutes = dated.Minutes,
                Repeat = dated.Repeat
            };
        }

        core.SetPlace(readPlace);
        if (first.Checked == true)
        {
            core.Data = core.Data with { Status = ReminderStatus.Done, DoneAtUtc = context.Clock.UtcNow };
        }

        return ContentImport<ReminderElementCore>.Accept(core, losses, ContentText.Shorten(text, 48));
    }
}
