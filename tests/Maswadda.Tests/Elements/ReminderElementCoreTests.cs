using Maswadda.Application.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class ReminderElementCoreTests
{
    /// <summary>UTC+1 with European DST (last Sunday of March 02:00 → last Sunday of October 03:00).</summary>
    internal static readonly TimeZoneInfo Cet = CreateCet();

    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 9, 2, 30, TimeSpan.Zero));

    [Fact]
    public void CreateNew_IsDueInAboutAnHourRoundedUpToFiveMinutes()
    {
        ReminderElementCore reminder = ReminderElementCore.CreateNew(" Stand-up ", _clock, Cet);
        Assert.Equal("Stand-up", reminder.Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 10, 5, 0, TimeSpan.Zero), reminder.Data.DueAtUtc);
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
        Assert.False(reminder.IsDue);
    }

    [Fact]
    public void Due_Fired_And_Overdue()
    {
        ReminderElementCore reminder = New(_clock.UtcNow.AddMinutes(30));
        Assert.Equal("Due in 30 min", reminder.DescribeDue());
        Assert.Equal(reminder.Data.DueAtUtc, reminder.NextDueUtc);

        _clock.Advance(TimeSpan.FromMinutes(30));
        Assert.True(reminder.IsDue);
        Assert.Equal("Due now", reminder.DescribeDue());

        reminder.MarkFired();
        Assert.Equal(ReminderStatus.Fired, reminder.Status);
        Assert.Equal(_clock.UtcNow, reminder.Data.FiredAtUtc);
        Assert.False(reminder.IsDue);
        Assert.True(reminder.IsOverdue);
        Assert.Null(reminder.NextDueUtc);

        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal("Overdue by 2 h", reminder.DescribeDue());
    }

    [Fact]
    public void Snooze_RearmsForLater()
    {
        ReminderElementCore reminder = New(_clock.UtcNow);
        reminder.MarkFired();
        reminder.Snooze(TimeSpan.FromMinutes(10));

        Assert.Equal(ReminderStatus.Pending, reminder.Status);
        Assert.True(reminder.IsSnoozed);
        Assert.False(reminder.IsDue);
        Assert.Equal(_clock.UtcNow.AddMinutes(10), reminder.EffectiveDueUtc);
        Assert.Equal("Snoozed until 10:12", reminder.DescribeDue());

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(reminder.IsDue);
    }

    [Theory]
    [InlineData("5m", 5)]
    [InlineData("15m", 15)]
    [InlineData("1h", 60)]
    public void SnoozeOptions_ResolveRelativeToNow(string key, int minutes)
    {
        ReminderElementCore reminder = New(_clock.UtcNow);
        Assert.Equal(_clock.UtcNow.AddMinutes(minutes), reminder.GetSnoozeTarget(key));
        Assert.Contains(ReminderElementCore.SnoozeOptions, o => o.Key == key);
    }

    [Fact]
    public void SnoozeTomorrow_IsNineInTheMorningLocalTime()
    {
        _clock.UtcNow = new DateTimeOffset(2026, 12, 23, 22, 30, 0, TimeSpan.Zero); // 23:30 in CET
        ReminderElementCore reminder = New(_clock.UtcNow);
        reminder.Snooze("tomorrow");
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero), reminder.EffectiveDueUtc);
        Assert.Throws<ArgumentException>(() => reminder.Snooze("someday"));
    }

    [Fact]
    public void MarkDone_CompletesAndReopenUndoes()
    {
        ReminderElementCore reminder = New(_clock.UtcNow.AddMinutes(-1));
        reminder.MarkDone();
        Assert.True(reminder.IsDone);
        Assert.False(reminder.IsDue);
        Assert.False(reminder.IsOverdue);
        Assert.Null(reminder.NextDueUtc);
        Assert.Equal("Done", reminder.DescribeDue());

        reminder.Reopen();
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
        Assert.True(reminder.IsDue);
    }

    [Fact]
    public void MarkDone_OnARepeatingReminder_MovesToTheNextOccurrenceAfterNow()
    {
        ReminderElementCore reminder = New(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero)); // 09:00 CET, 3 days ago
        reminder.SetRepeat(ReminderRepeat.Daily);
        reminder.MarkFired();
        reminder.MarkDone();

        Assert.Equal(ReminderStatus.Pending, reminder.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero), reminder.Data.DueAtUtc);
        Assert.Null(reminder.Data.FiredAtUtc);
    }

    [Fact]
    public void NextOccurrence_KeepsTheLocalTimeAcrossDst()
    {
        DateTimeOffset due = new(2027, 3, 27, 7, 0, 0, TimeSpan.Zero); // Sat 08:00 CET
        DateTimeOffset next = ReminderElementCore.NextOccurrence(due, ReminderRepeat.Daily, due, Cet);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 6, 0, 0, TimeSpan.Zero), next); // Sun 08:00 CEST
    }

    [Fact]
    public void NextOccurrence_WeekdaysSkipTheWeekend_MonthlyClampsTheDay()
    {
        DateTimeOffset friday = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero), ReminderElementCore.NextOccurrence(friday, ReminderRepeat.Weekdays, friday, Cet));

        DateTimeOffset jan31 = new(2027, 1, 31, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset feb = ReminderElementCore.NextOccurrence(jan31, ReminderRepeat.Monthly, jan31, Cet);
        Assert.Equal(new DateTimeOffset(2027, 2, 28, 8, 0, 0, TimeSpan.Zero), feb);
        DateTimeOffset march = ReminderElementCore.NextOccurrence(jan31, ReminderRepeat.Monthly, feb, Cet);
        Assert.Equal(new DateTimeOffset(2027, 3, 31, 7, 0, 0, TimeSpan.Zero), march); // 09:00 CEST

        DateTimeOffset weekly = ReminderElementCore.NextOccurrence(friday, ReminderRepeat.Weekly, friday.AddDays(8), Cet);
        Assert.Equal(friday.AddDays(14), weekly);
        Assert.Equal(friday, ReminderElementCore.NextOccurrence(friday, ReminderRepeat.None, friday.AddDays(8), Cet));
    }

    [Fact]
    public void WasMissedBefore_FlagsRemindersThatFellDueWhileClosed()
    {
        DateTimeOffset appStarted = _clock.UtcNow;
        Assert.True(New(appStarted.AddHours(-1)).WasMissedBefore(appStarted));
        Assert.False(New(appStarted.AddHours(1)).WasMissedBefore(appStarted));

        ReminderElementCore done = New(appStarted.AddHours(-1));
        done.MarkDone();
        Assert.False(done.WasMissedBefore(appStarted));
    }

    [Fact]
    public void Reschedule_RearmsAFiredReminder_LocalPickerTimeIsConverted()
    {
        ReminderElementCore reminder = New(_clock.UtcNow);
        reminder.MarkFired();
        reminder.RescheduleLocal(new DateTime(2026, 12, 31, 18, 30, 0));
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 17, 30, 0, TimeSpan.Zero), reminder.Data.DueAtUtc);
        Assert.Equal(new DateTime(2026, 12, 31, 18, 30, 0), reminder.DueLocal);
    }

    [Fact]
    public void Text_And_Markdown_UseLocalTime()
    {
        ReminderElementCore reminder = New(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero));
        reminder.SetText("Pay rent");
        Assert.Equal("Reminder: Pay rent - due Thu 24 Dec 2026 09:00", reminder.ToPlainText());
        Assert.Equal("## Money\n\n- [ ] Pay rent - due **Thu 24 Dec 2026 09:00**", reminder.ToMarkdown("Money"));
        Assert.Equal("Pay rent (was due Thu 24 Dec 2026 09:00 while Maswadda was closed)", reminder.BuildNotificationMessage(wasMissed: true));

        reminder.SetRepeat(ReminderRepeat.Weekly);
        reminder.MarkDone();
        Assert.Contains("(repeats weekly)", reminder.ToMarkdown("Money"), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveLoad_RoundTrips_AndLegacyTextBecomesTheReminderText()
    {
        ReminderElementCore reminder = New(_clock.UtcNow.AddDays(1));
        reminder.SetText("Renew passport");
        reminder.SetRepeat(ReminderRepeat.Monthly);
        reminder.Snooze(TimeSpan.FromMinutes(15));

        string json = reminder.Save();
        Assert.Contains("\"repeat\":\"Monthly\"", json, StringComparison.Ordinal);
        ReminderElementCore reloaded = ReminderElementCore.Load(json, _clock, Cet);
        Assert.Equal(reminder.Data, reloaded.Data);

        ReminderElementCore legacy = ReminderElementCore.Load("Call the bank", _clock, Cet);
        Assert.Equal("Call the bank", legacy.Text);
        Assert.NotEqual(default, legacy.Data.DueAtUtc);
    }

    private ReminderElementCore New(DateTimeOffset dueUtc) =>
        new(new ReminderElementData { Text = "Reminder", DueAtUtc = dueUtc }, _clock, Cet);

    private static TimeZoneInfo CreateCet()
    {
        TimeZoneInfo.TransitionTime start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday);
        TimeZoneInfo.TransitionTime end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday);
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone("Test/CET", TimeSpan.FromHours(1), "Test CET", "CET", "CEST", [rule]);
    }
}
