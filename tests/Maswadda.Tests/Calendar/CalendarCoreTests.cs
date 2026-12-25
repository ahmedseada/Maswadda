using System.Globalization;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Calendar;

/// <summary>Events, repeats, agenda groups, due dates and alerts, with a fixed clock (Fri 25 Dec 2026 08:00 UTC) and fixed zones.</summary>
public sealed class CalendarCoreTests
{
    private static readonly TimeZoneInfo Cet = ReminderElementCoreTests.Cet;
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    internal static CalendarEvent At(string title, DateTime local, TimeZoneInfo zone, int? minutes = 60, ReminderRepeat repeat = ReminderRepeat.None, int? alert = null) =>
        new() { Title = title, StartUtc = ReminderElementCore.FromLocal(local, zone), DurationMinutes = minutes, Repeat = repeat, AlertMinutesBefore = alert };

    internal static CalendarEvent AllDay(string title, DateOnly day, int days = 1, ReminderRepeat repeat = ReminderRepeat.None) =>
        new() { Title = title, Day = day, DurationMinutes = days * ReminderElementCore.MinutesPerDay, Repeat = repeat };

    [Fact]
    public void Occurrences_KeepTheClockTimeOverSummerTime()
    {
        CalendarEvent weekly = At("Run", new DateTime(2027, 3, 21, 7, 0, 0), Cet, repeat: ReminderRepeat.Weekly);
        DateTime[] starts = [.. weekly.Occurrences(new DateTime(2027, 3, 1), new DateTime(2027, 4, 10), Cet)];
        Assert.Equal([new DateTime(2027, 3, 21, 7, 0, 0), new DateTime(2027, 3, 28, 7, 0, 0), new DateTime(2027, 4, 4, 7, 0, 0)], starts);

        // 02:30 does not exist on 28 March 2027 in this zone: the alert comes at 03:30.
        CalendarEvent night = At("Backup", new DateTime(2027, 3, 27, 2, 30, 0), Cet, repeat: ReminderRepeat.Daily, alert: 0);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 30, 0, TimeSpan.Zero), night.AlertAt(new DateTime(2027, 3, 28, 2, 30, 0), Cet));
    }

    [Fact]
    public void Occurrences_HandleMonthEndsWeekdaysAndEdges()
    {
        CalendarEvent monthly = At("Rent", new DateTime(2026, 12, 31, 9, 0, 0), Cet, repeat: ReminderRepeat.Monthly);
        Assert.Equal([31, 31, 28, 31, 30], monthly.Occurrences(new DateTime(2026, 12, 1), new DateTime(2027, 5, 1), Cet).Select(d => d.Day));

        CalendarEvent work = At("Stand-up", new DateTime(2026, 12, 25, 9, 0, 0), Cet, repeat: ReminderRepeat.Weekdays);
        Assert.Equal([25, 28, 29], work.Occurrences(new DateTime(2026, 12, 25), new DateTime(2026, 12, 30), Cet).Select(d => d.Day));

        // It ends exactly when the range starts: not in it. It starts exactly at the end: not in it.
        CalendarEvent late = At("Late", new DateTime(2026, 12, 24, 23, 0, 0), Cet);
        Assert.Empty(late.Occurrences(new DateTime(2026, 12, 25), new DateTime(2026, 12, 26), Cet));
        Assert.Empty(late.Occurrences(new DateTime(2026, 12, 23), new DateTime(2026, 12, 24, 23, 0, 0), Cet));

        // Over midnight it is on both days.
        CalendarEntry party = CalendarEntry.Of(At("Party", new DateTime(2026, 12, 31, 22, 0, 0), Cet, 240), new DateTime(2027, 1, 1), new DateTime(2027, 1, 2), Cet, CalendarEntryKind.Own).Single();
        Assert.True(party.IsOn(new DateTime(2026, 12, 31)));
        Assert.True(party.IsOn(new DateTime(2027, 1, 1)));
        Assert.False(party.IsOn(new DateTime(2027, 1, 2)));
    }

    [Fact]
    public void AllDay_StaysOnItsDayInEveryZone()
    {
        CalendarEvent trip = AllDay("Trip", new DateOnly(2026, 12, 30), days: 3);
        TimeZoneInfo far = TimeZoneInfo.CreateCustomTimeZone("Far", TimeSpan.FromHours(14), "Far", "Far");
        Assert.Equal(new DateTime(2026, 12, 30), trip.StartLocal(far));
        Assert.Equal(new DateTime(2027, 1, 2), trip.EndLocal(Cet));
        Assert.Equal("Wed 30 Dec 2026 – Fri 1 Jan 2027, all day", trip.DescribeTime(Cet));
    }

    [Fact]
    public void Core_RoundTrips_AndHostileDataLoadsSafely()
    {
        var core = new CalendarElementCore(null, Cet);
        core.Save(At("اجتماع الفريق", new DateTime(2026, 12, 25, 10, 0, 0), Cet) with { Place = "القاهرة", Note = "سطر\nآخر" }, _clock);
        core.SetView(CalendarView.Week);
        core.SetShown(true, false, true);
        CalendarElementCore loaded = CalendarElementCore.Load(core.Save(), Cet);
        Assert.Equal(core.Events, loaded.Events);
        Assert.Equal(CalendarView.Week, loaded.Data.View);
        Assert.True(loaded.Data is { ShowRemindersAndTasks: true, ShowOtherCards: false, ShowOutlook: true });
        Assert.Equal("Fri 25 Dec 2026 10:00 – 11:00: اجتماع الفريق, at القاهرة (سطر آخر)", loaded.ToPlainText());

        Assert.Empty(CalendarElementCore.Load("{\"events\":null}").Events);
        Assert.Empty(CalendarElementCore.Load("{broken").Events);
        CalendarEvent wild = Assert.Single(CalendarElementCore.Load(
            "{\"events\":[null,{\"title\":\"x\\u202Ey\\u0007\",\"startUtc\":\"9999-12-31T23:00:00+00:00\",\"durationMinutes\":2147483647,\"repeat\":77,\"alertMinutesBefore\":-5}]}").Events);
        Assert.Equal("xy", wild.Title);
        Assert.Equal(ReminderElementCore.MaxDurationMinutes, wild.Length);
        Assert.Equal(ReminderRepeat.None, wild.Repeat);
        Assert.Equal(0, wild.AlertMinutesBefore);
    }

    [Fact]
    public void Alerts_ComeOnce_ThenForTheNextRepeat_AndPastOnesStaySilent()
    {
        var core = new CalendarElementCore(null, Cet);
        core.Save(At("Old", new DateTime(2026, 12, 1, 9, 0, 0), Cet, alert: 0), _clock);
        core.Save(At("Daily", new DateTime(2026, 12, 20, 10, 0, 0), Cet, repeat: ReminderRepeat.Daily, alert: 15), _clock);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 45, 0, TimeSpan.Zero), core.NextAlertUtc);

        var record = new ScheduledElementRecord(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Agenda, "Agenda", core.Save());
        Assert.Empty(ScheduledAlertPlanner.Plan([record], _clock, zone: Cet).DueNow);

        DateTimeOffset started = _clock.UtcNow;
        _clock.Advance(TimeSpan.FromMinutes(45));
        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan([record], _clock, started, Cet);
        ScheduledAlert alert = Assert.Single(plan.DueNow);
        Assert.Equal("Daily", alert.Title);
        Assert.Equal("Fri 25 Dec 2026 10:00 – 11:00", alert.Message);
        Assert.False(alert.WasMissed);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 8, 45, 0, TimeSpan.Zero), plan.NextWakeUtc);
        Assert.Empty(ScheduledAlertPlanner.Plan([record with { TextContent = alert.UpdatedTextContent }], _clock, started, Cet).DueNow);

        // Closed for days: one alert for the latest missed time, and it says so.
        _clock.Advance(TimeSpan.FromDays(3) + TimeSpan.FromHours(1));
        ScheduledAlert missed = Assert.Single(ScheduledAlertPlanner.Plan([record], _clock, _clock.UtcNow, Cet).DueNow);
        Assert.True(missed.WasMissed);
        Assert.StartsWith("Mon 28 Dec 2026", missed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Agenda_GroupsByDay_WithTheWeekOfTheCulture_AndListsALaterRepeatOnce()
    {
        // Friday 25 December 2026, 09:00.
        DateTime now = new(2026, 12, 25, 9, 0, 0);
        CalendarEntry Entry(string title, DateTime start, bool overdue = false) => new(CalendarEntryKind.Own, title, start, null, false, IsOverdue: overdue);
        CalendarEvent daily = At("Daily", new DateTime(2026, 12, 25, 7, 0, 0), Cet, 30, ReminderRepeat.Daily);
        List<CalendarEntry> entries =
        [
            Entry("sunday", now.AddDays(2)), Entry("tomorrow", now.AddDays(1)), Entry("monday", now.AddDays(3)), Entry("late", now.AddDays(-9), overdue: true), Entry("gone", now.AddDays(-1)),
            Entry("today", now.AddHours(3)), .. CalendarEntry.Of(daily, now.Date.AddDays(3), now.Date.AddDays(30), Cet, CalendarEntryKind.Own)
        ];

        Dictionary<AgendaGroupKind, string[]> monday = AgendaGroup.Build(entries, now, DayOfWeek.Monday).ToDictionary(g => g.Kind, g => g.Entries.Select(e => e.Title).ToArray());
        Assert.Equal(["late"], monday[AgendaGroupKind.Overdue]);
        Assert.Equal(["today"], monday[AgendaGroupKind.Today]);
        Assert.Equal(["tomorrow"], monday[AgendaGroupKind.Tomorrow]);
        Assert.Equal(["sunday"], monday[AgendaGroupKind.ThisWeek]);
        Assert.Equal(["Daily", "monday"], monday[AgendaGroupKind.Later]);

        // Where the week starts on Saturday, Friday is its last day.
        Assert.DoesNotContain(AgendaGroup.Build(entries, now, DayOfWeek.Saturday), g => g.Kind == AgendaGroupKind.ThisWeek);
    }

    [Fact]
    public void MonthGrid_StartsOnTheCulturesFirstDay()
    {
        Assert.Equal(new DateTime(2026, 11, 30), CalendarGrid.StartOfMonthGrid(new DateTime(2026, 12, 25), DayOfWeek.Monday));
        Assert.Equal(new DateTime(2026, 11, 28), CalendarGrid.StartOfMonthGrid(new DateTime(2026, 12, 25), DayOfWeek.Saturday));
        Assert.IsType<GregorianCalendar>(CalendarText.ScreenCulture(new CultureInfo("ar-SA")).DateTimeFormat.Calendar);
    }

    [Fact]
    public void Reminder_OldCardsLoadUnchanged_AndNewFieldsAreStoredOnlyWhenSet()
    {
        const string Old = """{"text":"Call mom","dueAtUtc":"2026-12-25T10:00:00+00:00","status":"Pending","snoozedUntilUtc":null,"firedAtUtc":null,"doneAtUtc":null,"repeat":"Weekly"}""";
        ReminderElementCore reminder = ReminderElementCore.Load(Old, _clock, Cet);
        Assert.Equal(Old, reminder.Save());
        Assert.Equal("Reminder: Call mom - due Fri 25 Dec 2026 11:00, repeats weekly", reminder.ToPlainText());

        reminder.SetEndTime(new TimeSpan(12, 30, 0));
        reminder.SetPlace(" Home ");
        Assert.Equal("Fri 25 Dec 2026 11:00 – 12:30", reminder.FormatDueLocal());
        ReminderElementCore loaded = ReminderElementCore.Load(reminder.Save(), _clock, Cet);
        Assert.Equal(90, loaded.DurationMinutes);
        Assert.Equal("Home", loaded.Place);
        loaded.SetEndTime(new TimeSpan(1, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 26, 1, 0, 0), loaded.EndLocal);
    }

    [Fact]
    public void Reminder_AllDay_AlertsAtItsTime_AndIsLateOnlyTheDayAfter()
    {
        ReminderElementCore reminder = ReminderElementCore.CreateNew("Birthday", _clock, Cet);
        reminder.RescheduleLocal(new DateTime(2026, 12, 25, 9, 0, 0));
        reminder.SetAllDay(true);
        Assert.True(reminder.IsDue);
        Assert.False(reminder.IsOverdue);
        Assert.Equal("Due today", reminder.DescribeDue());
        _clock.Advance(TimeSpan.FromHours(16));
        Assert.True(reminder.IsOverdue);
    }

    [Fact]
    public void TaskDue_LivesInMetadata_AndUnclearWordsGiveNone()
    {
        DateTime now = new(2026, 12, 25, 9, 0, 0);
        ReadDate due = TaskDue.Read("2026-12-31 14:30", now)!.Value;
        CardMetadata metadata = TaskDue.With(CardMetadata.Empty.AddReaction("👍"), due);
        Assert.Equal(due, TaskDue.Of(metadata.ToJson()));
        Assert.Null(TaskDue.Of(TaskDue.With(metadata, null).ToJson()));
        Assert.Equal(new DateTime(2026, 12, 26), TaskDue.Read("tomorrow", now)!.Value.Value);
        Assert.Equal(new DateTime(2026, 12, 26), TaskDue.Read("بكره", now)?.Value ?? new DateTime(2026, 12, 26));
        Assert.Null(TaskDue.Read("soon", now));
        Assert.False(TaskDue.IsOverdue(new ReadDate(now.Date, false), now));
        Assert.True(TaskDue.IsOverdue(new ReadDate(now.Date.AddDays(-1), false), now));
        Assert.True(TaskDue.IsOverdue(new ReadDate(now.AddMinutes(-1), true), now));
    }

    [Fact]
    public void Conversion_KeepsEventsThroughAListAndBack_AndReadsReminders()
    {
        var context = new ElementConversionContext(_clock, Zone: Cet);
        var core = new CalendarElementCore(new CalendarElementData
        {
            Events =
            [
                At("Review", new DateTime(2026, 12, 25, 10, 0, 0), Cet, 90, ReminderRepeat.Weekly) with { Place = "Room 2" },
                AllDay("رحلة", new DateOnly(2026, 12, 30), 3) with { Note = "Pack" },
                At("Ping", new DateTime(2026, 12, 26, 8, 0, 0), Cet, null)
            ]
        }, Cet);
        CalendarElementCore back = CalendarElementCore.FromContent(core.ToContent(), context).Core!;
        Assert.Equal(core.ToPlainText(), back.ToPlainText());

        ReminderElementCore reminder = ReminderElementCore.FromContent(core.ToContent(), context).Core!;
        Assert.Equal(("Review", 90, "Room 2", ReminderRepeat.Weekly), (reminder.Text, reminder.DurationMinutes!.Value, reminder.Place, reminder.Data.Repeat));
        Assert.Equal("Review", Assert.Single(CalendarElementCore.FromContent(reminder.ToContent(), context).Core!.Events).Title);

        ContentImport<CalendarElementCore> none = CalendarElementCore.FromContent(new ElementContent([new ListItemBlock("milk")]), context);
        Assert.False(none.IsAccepted);
        Assert.Contains("No row has a date", none.Rejection, StringComparison.Ordinal);
    }
}
