using System.Runtime.InteropServices;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;
using Maswadda.Infrastructure.Outlook;
using Maswadda.Tests.Elements;
using Xunit;

namespace Maswadda.Tests.Calendar;

/// <summary>The connection to classic Outlook, over plain objects. The real Outlook is never started or read here.</summary>
public sealed class ClassicOutlookCalendarTests
{
    private static readonly DateTime Day = new(2026, 12, 25);
    private readonly FakeOutlookProgram _program = new();

    private FakeOutlookFolder Folder => _program.Application.Space.Defaults[9];

    [Fact]
    public async Task Read_AsksInTheOrderOutlookNeeds_AndTrimsTheEdges()
    {
        Folder.Items.All.AddRange(
        [
            new() { Subject = "Yesterday", Start = Day.AddHours(-3), End = Day },
            new() { Subject = "Meeting\u202E\u0007", Start = Day.AddHours(10), End = Day.AddHours(11), Location = "Room", IsRecurring = true },
            new() { Subject = null, Start = Day, End = Day.AddDays(1), AllDayEvent = true },
            new() { Subject = "Next day", Start = Day.AddDays(1), End = Day.AddDays(1).AddHours(1) }
        ]);
        OutlookResult<IReadOnlyList<OutlookAppointment>> result = await Port().GetAppointmentsAsync(Day, Day.AddDays(1), mayStart: false);
        Assert.True(result.IsOk);
        Assert.Equal([new OutlookAppointment("Meeting", Day.AddHours(10), Day.AddHours(11), false, "Room", true), new OutlookAppointment("", Day, Day.AddDays(1), true, "", false)], result.Value!);
        Assert.Equal(["sort [Start]", "recurrences True"], Folder.Items.Calls.Take(2));
        Assert.StartsWith("filter [Start] < '", Folder.Items.Calls[2], StringComparison.Ordinal);
        Assert.False(Folder.Displayed);
        Assert.All(Folder.Items.All, a => Assert.Equal(0, a.Saves));
    }

    [Fact]
    public async Task Read_NeverStartsAClosedOutlook_WithoutTheUsersClick()
    {
        _program.IsRunning = false;
        Assert.Equal(OutlookState.NotRunning, (await Port().GetAppointmentsAsync(Day, Day.AddDays(1), mayStart: false)).State);
        Assert.Equal(0, _program.Connections);

        Assert.True((await Port().GetAppointmentsAsync(Day, Day.AddDays(1), mayStart: true)).IsOk);
        Assert.True(Folder.Displayed);
    }

    [Theory]
    [InlineData(unchecked((int)0x80040111), OutlookState.NoProfile)]
    [InlineData(unchecked((int)0x80004004), OutlookState.Refused)]
    [InlineData(unchecked((int)0x80004005), OutlookState.Failed)]
    public async Task Failures_BecomeAClearMessage(int code, OutlookState expected)
    {
        _program.Application.Space.FailWith = code;
        OutlookResult<IReadOnlyList<OutlookAppointment>> result = await Port().GetAppointmentsAsync(Day, Day.AddDays(1), false);
        Assert.Equal(expected, result.State);
        Assert.NotEmpty(result.Message);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task NotInstalled_IsToldWithoutATry()
    {
        _program.IsInstalled = false;
        Assert.Equal(OutlookState.NotInstalled, (await Port().AddAsync(new CalendarEvent(), TimeZoneInfo.Utc)).State);
        Assert.Equal(0, _program.Connections);
    }

    [Fact]
    public async Task ABusyOutlookIsTriedAgain_AndASilentOneIsLeftAfterTheLimit_WithoutASecondCall()
    {
        int tries = 0;
        _program.OnConnect = () => ++tries < 3 ? throw new COMException("busy", unchecked((int)0x80010001)) : _program.Application;
        Assert.True((await Port().GetAppointmentsAsync(Day, Day.AddDays(1), false)).IsOk);
        Assert.Equal(3, tries);

        using var release = new ManualResetEventSlim();
        ApartmentState? apartment = null;
        OutlookSession session = _program.Session();
        OutlookResult<bool> silent = await session.RunAsync<bool>(false, TimeSpan.FromMilliseconds(100), (_, _, _) =>
        {
            apartment = Thread.CurrentThread.GetApartmentState();
            release.Wait(TimeSpan.FromSeconds(30));
            return true;
        });
        Assert.Equal(OutlookState.TimedOut, silent.State);
        Assert.Equal(ApartmentState.STA, apartment);
        Assert.Equal(OutlookState.Busy, (await session.RunAsync<bool>(false, TimeSpan.FromSeconds(5), (_, _, _) => true)).State);
        release.Set();
        OutlookResult<bool> next = await session.RunAsync<bool>(false, TimeSpan.FromSeconds(5), (_, _, _) => true);
        for (int i = 0; i < 50 && next.State == OutlookState.Busy; i++)
        {
            await Task.Delay(20);
            next = await session.RunAsync<bool>(false, TimeSpan.FromSeconds(5), (_, _, _) => true);
        }

        Assert.True(next.IsOk);
    }

    [Fact]
    public async Task TwoCardsThatAskAtOnce_AreServedInTurn()
    {
        OutlookSession session = _program.Session(TimeSpan.FromSeconds(30));
        OutlookResult<int>[] results = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => session.RunAsync<int>(false, TimeSpan.FromSeconds(5), (_, _, _) =>
        {
            Thread.Sleep(10);
            return i;
        })));
        Assert.Equal([0, 1, 2], results.Select(r => r.Value));
        Assert.All(results, r => Assert.True(r.IsOk));
    }

    [Fact]
    public async Task Add_MakesOneSavedAppointment_WithItsRepeatAndAlert()
    {
        TimeZoneInfo cet = ReminderElementCoreTests.Cet;
        CalendarEvent happening = CalendarCoreTests.At("Stand-up", new DateTime(2026, 12, 25, 10, 0, 0), cet, 30, ReminderRepeat.Weekdays, alert: 15) with { Place = "Room" };
        Assert.True((await Port().AddAsync(happening, cet)).IsOk);
        FakeAppointment item = Assert.Single(_program.Application.Created);
        Assert.Equal(("Stand-up", new DateTime(2026, 12, 25, 10, 0, 0), new DateTime(2026, 12, 25, 10, 30, 0), "Room", true, 15, 1),
            (item.Subject!, item.Start, item.End, item.Location!, item.ReminderSet, item.ReminderMinutesBeforeStart, item.Saves));
        Assert.Equal((1, 62, true), (item.Pattern!.RecurrenceType, item.Pattern.DayOfWeekMask, item.Pattern.NoEndDate));

        await Port().AddAsync(CalendarCoreTests.AllDay("Trip", new DateOnly(2026, 12, 30), 2) with { AlertMinutesBefore = 0 }, cet);
        FakeAppointment trip = _program.Application.Created[1];
        Assert.Equal((true, new DateTime(2026, 12, 30), new DateTime(2027, 1, 1), false), (trip.AllDayEvent, trip.Start, trip.End, trip.ReminderSet));
        Assert.Null(trip.Pattern);
    }

    [Theory]
    [InlineData("en-US", "12/25/2026 2:05 PM")]
    [InlineData("en-GB", "25/12/2026 14:05")]
    public void FilterDate_FollowsWindowsSettings_WithoutSecondsOrHiddenSigns(string culture, string expected)
    {
        System.Globalization.CultureInfo before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture, useUserOverride: false);
            Assert.Equal(expected, ClassicOutlookCalendar.FilterDate(new DateTime(2026, 12, 25, 14, 5, 40)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    private ClassicOutlookCalendar Port() => new(_program.Session());
}
