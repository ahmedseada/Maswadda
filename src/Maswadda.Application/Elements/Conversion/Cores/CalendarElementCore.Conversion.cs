using Maswadda.Application.Calendar;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Calendar and Agenda: one row per own event with its date ("Title (due 2026-12-25 10:00 - 11:00)"), its
/// place and note as rows below it. Rows without such a date can't become events. Shown entries of others never convert.
/// </summary>
public sealed partial class CalendarElementCore : IConvertibleElementCore<CalendarElementCore>
{
    internal const string PlaceRow = "Place: ";
    internal const string NoteRow = "Note: ";

    public static CalendarElementCore LoadForConversion(string? stored, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Load(stored, context.TimeZone);
    }

    public ElementContent ToContent()
    {
        List<ContentBlock> rows = [];
        foreach (CalendarEvent item in Sorted())
        {
            rows.Add(new ListItemBlock(new DatedLine(item.ShownTitle, item.StartLocal(_zone), item.EndLocal(_zone), item.IsAllDay, item.Repeat).ToString()));
            if (item.Place is { } place)
            {
                rows.Add(new ListItemBlock(PlaceRow + place, 1));
            }

            if (item.Note is { } note)
            {
                rows.Add(new ListItemBlock(NoteRow + note.ReplaceLineEndings(" "), 1));
            }
        }

        return new ElementContent(rows);
    }

    public static ContentImport<CalendarElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (content.IsSensitive)
        {
            return ContentImport<CalendarElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var losses = new ConversionLosses();
        List<CalendarEvent> events = [];
        foreach (OutlineItem row in ContentShaping.ToOutline(content, losses))
        {
            if (DatedLine.Read(row.Text) is { } dated)
            {
                events.Add(new CalendarEvent
                {
                    Title = dated.Text,
                    StartUtc = ReminderElementCore.FromLocal(dated.Start, context.TimeZone),
                    Day = dated.IsAllDay ? DateOnly.FromDateTime(dated.Start) : null,
                    DurationMinutes = dated.Minutes,
                    Repeat = dated.Repeat
                });
                if (row.Checked is not null)
                {
                    losses.Add(ConversionMessages.CheckboxesDropped);
                }
            }
            else if (events.Count > 0 && row.Text.StartsWith(PlaceRow, StringComparison.Ordinal))
            {
                events[^1] = events[^1] with { Place = row.Text[PlaceRow.Length..] };
            }
            else if (events.Count > 0 && row.Text.StartsWith(NoteRow, StringComparison.Ordinal))
            {
                events[^1] = events[^1] with { Note = row.Text[NoteRow.Length..] };
            }
            else
            {
                losses.Add("Rows without a date are left out.");
            }
        }

        return events.Count == 0
            ? ContentImport<CalendarElementCore>.Reject("No row has a date. Write it as \"Call Ann (due 2026-12-25 10:00)\".")
            : ContentImport<CalendarElementCore>.Accept(new CalendarElementCore(new CalendarElementData { Events = events }, context.TimeZone), losses);
    }
}
