using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class ScheduledAlertPlannerTests
{
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
    private readonly Guid _board = Guid.NewGuid();

    [Fact]
    public void DueReminder_ProducesAnAlertAndAFiredStateToSave()
    {
        ScheduledElementRecord record = Reminder("Call Sam", _clock.UtcNow.AddMinutes(-1));
        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan([record], _clock, appStartedAtUtc: _clock.UtcNow.AddHours(-1), ReminderElementCoreTests.Cet);

        ScheduledAlert alert = Assert.Single(plan.DueNow);
        Assert.Equal(record.ItemId, alert.ItemId);
        Assert.Equal(_board, alert.BoardId);
        Assert.Equal("Call Sam", alert.Message);
        Assert.False(alert.WasMissed);
        Assert.True(alert.PlaySound);
        Assert.Equal(ReminderStatus.Fired, ReminderElementCore.Load(alert.UpdatedTextContent, _clock).Status);
        Assert.Null(plan.NextWakeUtc);

        // Saving the updated content stops the alert from repeating.
        ScheduledAlertPlan again = ScheduledAlertPlanner.Plan([record with { TextContent = alert.UpdatedTextContent }], _clock);
        Assert.Empty(again.DueNow);
    }

    [Fact]
    public void ReminderDueBeforeStartup_IsReportedAsMissed()
    {
        DateTimeOffset started = _clock.UtcNow.AddMinutes(-2);
        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan([Reminder("Backup", _clock.UtcNow.AddDays(-1))], _clock, started, ReminderElementCoreTests.Cet);
        ScheduledAlert alert = Assert.Single(plan.DueNow);
        Assert.True(alert.WasMissed);
        Assert.Contains("while Maswadda was closed", alert.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FutureItems_SetTheNextWakeTime_ToTheEarliest()
    {
        TimerElementCore timer = new(null, _clock);
        timer.SetCountdown(TimeSpan.FromMinutes(20));
        timer.Start();

        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan(
            [
                Reminder("Later", _clock.UtcNow.AddHours(2)),
                new ScheduledElementRecord(Guid.NewGuid(), _board, CanvasItemType.Timer, "Tea", timer.Save()),
                Reminder("Done already", _clock.UtcNow.AddMinutes(5), done: true),
                new ScheduledElementRecord(Guid.NewGuid(), _board, CanvasItemType.Text, "Note", "ignored")
            ],
            _clock);

        Assert.Empty(plan.DueNow);
        Assert.Equal(_clock.UtcNow.AddMinutes(20), plan.NextWakeUtc);
    }

    [Fact]
    public void FinishedTimer_ProducesAnAlertWithItsSoundSetting()
    {
        TimerElementCore timer = new(null, _clock);
        timer.SetCountdown(TimeSpan.FromMinutes(1));
        timer.SetPlaySound(false);
        timer.Start();
        ScheduledElementRecord record = new(Guid.NewGuid(), _board, CanvasItemType.Timer, "Eggs", timer.Save());

        _clock.Advance(TimeSpan.FromMinutes(1));
        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan([record], _clock);

        ScheduledAlert alert = Assert.Single(plan.DueNow);
        Assert.Equal("Eggs: Timer finished", alert.Title);
        Assert.False(alert.PlaySound);
        Assert.Equal(TimerStatus.Finished, TimerElementCore.Load(alert.UpdatedTextContent, _clock).Status);
    }

    [Fact]
    public void Alerts_AreOrderedByDueTime()
    {
        ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan(
            [Reminder("second", _clock.UtcNow.AddMinutes(-1)), Reminder("first", _clock.UtcNow.AddMinutes(-30))],
            _clock);
        Assert.Equal(["first", "second"], plan.DueNow.Select(a => a.Message));
    }

    private ScheduledElementRecord Reminder(string text, DateTimeOffset dueUtc, bool done = false)
    {
        ReminderElementCore core = new(new ReminderElementData { Text = text, DueAtUtc = dueUtc }, _clock, ReminderElementCoreTests.Cet);
        if (done)
        {
            core.MarkDone();
        }

        return new ScheduledElementRecord(Guid.NewGuid(), _board, CanvasItemType.Reminder, text, core.Save());
    }
}
