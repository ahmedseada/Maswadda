using System.Text;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Xunit;

namespace Maswadda.Tests.Calendar;

/// <summary>Calendar files: round trips, the format's rules, files of other programs, and hostile files.</summary>
public sealed class IcsCalendarTests
{
    private static readonly TimeZoneInfo Cet = ReminderElementCoreTests.Cet;
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RoundTrip_KeepsEverythingWeHave()
    {
        string note = string.Join('\n', Enumerable.Repeat("سطر طويل; مع, علامات \\ و 😀", 12));
        List<CalendarEvent> events =
        [
            CalendarCoreTests.At("Plain, with; signs \\ here", new DateTime(2026, 12, 25, 10, 0, 0), Cet, alert: 15) with { Place = "Room 1; floor 2", Note = note },
            CalendarCoreTests.At("No end", new DateTime(2027, 7, 1, 23, 30, 0), Cet, null),
            CalendarCoreTests.AllDay("رحلة", new DateOnly(2026, 12, 31), 3) with { AlertMinutesBefore = 0 },
            .. new[] { ReminderRepeat.Daily, ReminderRepeat.Weekdays, ReminderRepeat.Weekly, ReminderRepeat.Monthly }
                .Select(r => CalendarCoreTests.At(r.ToString(), new DateTime(2026, 12, 25, 10, 0, 0), Cet, repeat: r)),
            .. new[] { 29, 30, 31 }.Select(d => CalendarCoreTests.At($"Day {d}", new DateTime(2026, 12, d, 10, 0, 0), Cet, repeat: ReminderRepeat.Monthly))
        ];

        string text = IcsCalendar.Write(events, Now, Cet);
        Assert.All(text.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        Assert.DoesNotContain('\n', text.Replace("\r\n", string.Empty, StringComparison.Ordinal));

        IcsContent read = IcsCalendar.Read(text, Cet);
        Assert.Empty(read.Notes);
        Assert.Equal(events.Select(e => e.Normalized() with { Id = Guid.Empty }), read.Events.Select(e => e with { Id = Guid.Empty }));
    }

    [Fact]
    public void Write_NamesTheZoneOnlyForRepeats_AndDescribesItsClockChanges()
    {
        string single = IcsCalendar.Write([CalendarCoreTests.At("One", new DateTime(2026, 7, 1, 10, 0, 0), Cet)], Now, Cet);
        Assert.Contains("DTSTART:20260701T080000Z", single, StringComparison.Ordinal);
        Assert.DoesNotContain("VTIMEZONE", single, StringComparison.Ordinal);

        string series = IcsCalendar.Write([CalendarCoreTests.At("Many", new DateTime(2026, 7, 1, 10, 0, 0), Cet, repeat: ReminderRepeat.Monthly)], Now, Cet);
        Assert.Contains("DTSTART;TZID=Test/CET:20260701T100000", series, StringComparison.Ordinal);
        Assert.Contains("BEGIN:DAYLIGHT\r\nDTSTART:20270328T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nEND:DAYLIGHT", series, StringComparison.Ordinal);
        Assert.Contains("BEGIN:STANDARD\r\nDTSTART:20271031T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nEND:STANDARD", series, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_FilesOfOtherPrograms()
    {
        string text = File(
            "BEGIN:VTIMEZONE\nTZID:Egypt Standard Time\nBEGIN:STANDARD\nDTSTART:16011028T235959\nEND:STANDARD\nEND:VTIMEZONE",
            Event("SUMMARY;LANGUAGE=ar:اجتماع", "DTSTART;TZID=\"Egypt Standard Time\":20261225T100000", "DURATION:PT1H30M", "BEGIN:VALARM\nTRIGGER:-PT10M\nDESCRIPTION:Reminder\nSUMMARY:wrong\nEND:VALARM"),
            Event("SUMMARY:Paris", "DTSTART;TZID=/mozilla.org/20050126_1/Europe/Paris:20261225T100000", "DTEND;TZID=Europe/Paris:20261225T110000"),
            Event("SUMMARY:Odd zone", "DTSTART;TZID=Customized Time Zone:20261225T100000"),
            Event("SUMMARY:Ends", "DTSTART;VALUE=DATE:20261225", "RRULE:FREQ=WEEKLY;COUNT=5"),
            Event("SUMMARY:Same weekday", "DTSTART:20261225T100000Z", "RRULE:FREQ=WEEKLY;WKST=SU;INTERVAL=1;BYDAY=FR"),
            Event("SUMMARY:Off", "STATUS:CANCELLED", "DTSTART:20261225T100000Z"),
            Event("SUMMARY:Moved", "RECURRENCE-ID:20261225T100000Z", "DTSTART:20261225T100000Z"));
        IcsContent read = IcsCalendar.Read(text, TimeZoneInfo.Utc);
        Assert.Equal(["اجتماع", "Paris", "Odd zone", "Ends", "Same weekday"], read.Events.Select(e => e.Title));
        Assert.Equal((new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero), 90, 10), (read.Events[0].StartUtc, read.Events[0].Length!.Value, read.Events[0].AlertMinutesBefore!.Value));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero), read.Events[1].StartUtc);
        Assert.Equal((true, ReminderRepeat.None), (read.Events[3].IsAllDay, read.Events[3].Repeat));
        Assert.Equal(ReminderRepeat.Weekly, read.Events[4].Repeat);
        Assert.Equal(3, read.Notes.Count);
        Assert.Contains(read.Notes, n => n.StartsWith("2 events left out", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a calendar")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:99999999T999999Z\nEND:VEVENT")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART;TZID=:x\nRRULE:;;==\nDURATION:P99999999999D\nEND:VEVENT")]
    [InlineData("END:VEVENT\nEND:VCALENDAR\n:\n;:;\n \n\"\"\":")]
    public void Read_BrokenFilesGiveNoEvents_AndNeverThrow(string text) => Assert.Empty(IcsCalendar.Read(text, Cet).Events);

    [Fact]
    public void Read_HostileFileIsLimitedAndCleaned()
    {
        string nested = string.Concat(Enumerable.Repeat("BEGIN:VEVENT\n", 10_000));
        Assert.Empty(IcsCalendar.Read("BEGIN:VCALENDAR\n" + nested, Cet).Events);

        string big = File(Event($"SUMMARY:{new string('A', 2_000_000)}\u202E\u0000", "DTSTART:20261225T100000Z", "DTEND:22001225T100000Z", "ATTACH:file:///C:/secret.txt", "URL:https://example.com/track"));
        CalendarEvent item = Assert.Single(IcsCalendar.Read(big, Cet).Events);
        Assert.Equal(CalendarEvent.MaxTitle, item.Title.Length);
        Assert.Equal(ReminderElementCore.MaxDurationMinutes, item.Length);
        Assert.Null(item.Note);

        string many = File(string.Join('\n', Enumerable.Repeat(Event("SUMMARY:x", "DTSTART:20261225T100000Z"), CalendarElementCore.MaxEvents + 10)));
        IcsContent read = IcsCalendar.Read(many, Cet);
        Assert.Equal(CalendarElementCore.MaxEvents, read.Events.Count);
        Assert.Contains(read.Notes, n => n.StartsWith("Only the first", StringComparison.Ordinal));
    }

    private static string File(params string[] parts) => $"BEGIN:VCALENDAR\nVERSION:2.0\n{string.Join('\n', parts)}\nEND:VCALENDAR";

    private static string Event(params string[] lines) => $"BEGIN:VEVENT\nUID:1\n{string.Join('\n', lines)}\nEND:VEVENT";
}
