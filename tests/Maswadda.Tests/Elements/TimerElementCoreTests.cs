using Maswadda.Application.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class TimerElementCoreTests
{
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Default_IsAnIdlePomodoro25By5()
    {
        TimerElementCore timer = new(null, _clock);
        Assert.Equal(TimerMode.Pomodoro, timer.Mode);
        Assert.Equal(TimerStatus.Idle, timer.Status);
        Assert.Equal(TimeSpan.FromMinutes(25), timer.Remaining);
        Assert.Equal("25:00", timer.DisplayText);
        Assert.Equal("Focus", timer.PhaseLabel);
        Assert.Null(timer.NextDueUtc);
    }

    [Fact]
    public void Start_StoresTheEndTime_RemainingFollowsTheClock()
    {
        TimerElementCore timer = new(null, _clock);
        timer.Start();
        Assert.Equal(_clock.UtcNow.AddMinutes(25), timer.Data.EndsAtUtc);
        Assert.Equal(timer.Data.EndsAtUtc, timer.NextDueUtc);

        _clock.Advance(TimeSpan.FromSeconds(61.5));
        Assert.Equal("23:59", timer.DisplayText);
        Assert.InRange(timer.Progress, 0.04, 0.042);
    }

    [Fact]
    public void PauseAndResume_KeepTheRemainingTime()
    {
        TimerElementCore timer = new(null, _clock);
        timer.Start();
        _clock.Advance(TimeSpan.FromMinutes(10));
        timer.Pause();
        Assert.Equal(TimerStatus.Paused, timer.Status);
        Assert.Null(timer.Data.EndsAtUtc);

        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(TimeSpan.FromMinutes(15), timer.Remaining);

        timer.ToggleStartPause();
        Assert.True(timer.IsRunning);
        Assert.Equal(_clock.UtcNow.AddMinutes(15), timer.Data.EndsAtUtc);
    }

    [Fact]
    public void RunningTimer_SurvivesSaveAndReload()
    {
        TimerElementCore timer = new(null, _clock);
        timer.SetCountdown(TimeSpan.FromMinutes(3));
        timer.Start();
        string stored = timer.Save();

        _clock.Advance(TimeSpan.FromMinutes(1));
        TimerElementCore reloaded = TimerElementCore.Load(stored, _clock);
        Assert.True(reloaded.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(2), reloaded.Remaining);
        Assert.Equal(TimerTickResult.None, reloaded.Tick());
    }

    [Fact]
    public void Countdown_FinishesOnTick_AndRestartsFromFullLength()
    {
        TimerElementCore timer = new(null, _clock);
        timer.ApplyPreset("countdown-10");
        timer.Start();
        _clock.Advance(TimeSpan.FromMinutes(10));

        TimerTickResult tick = timer.Tick();
        Assert.True(tick.JustFinished);
        Assert.False(tick.FinishedWhileAway);
        Assert.Equal("Timer finished", tick.NotificationTitle);
        Assert.Equal(TimerStatus.Finished, timer.Status);
        Assert.Equal(TimeSpan.Zero, timer.Remaining);
        Assert.Equal(TimerTickResult.None, timer.Tick());

        timer.Start();
        Assert.Equal(TimeSpan.FromMinutes(10), timer.Remaining);
    }

    [Fact]
    public void Countdown_ThatEndedWhileClosed_IsReportedAsMissed()
    {
        TimerElementCore timer = new(null, _clock);
        timer.SetCountdown(TimeSpan.FromMinutes(5));
        timer.Start();
        string stored = timer.Save();

        _clock.Advance(TimeSpan.FromHours(3));
        TimerElementCore reloaded = TimerElementCore.Load(stored, _clock);
        TimerTickResult tick = reloaded.Tick();
        Assert.True(tick.JustFinished);
        Assert.True(tick.FinishedWhileAway);
        Assert.Equal(_clock.UtcNow.AddHours(-3).AddMinutes(5), tick.FinishedAtUtc);
        Assert.Contains("while Maswadda was closed", tick.NotificationMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Pomodoro_FocusEnd_MovesToBreakAndCountsTheSession()
    {
        TimerElementCore timer = new(null, _clock);
        timer.Start();
        _clock.Advance(TimeSpan.FromMinutes(25));

        TimerTickResult tick = timer.Tick();
        Assert.Equal("Focus session finished", tick.NotificationTitle);
        Assert.Equal("Time for a 5 min break.", tick.NotificationMessage);
        Assert.Equal(PomodoroPhase.Break, timer.Data.Phase);
        Assert.Equal(1, timer.Data.CompletedFocusSessions);
        Assert.Equal(TimerStatus.Idle, timer.Status);
        Assert.Equal(TimeSpan.FromMinutes(5), timer.Remaining);
        Assert.Equal("Break", timer.PhaseLabel);
    }

    [Fact]
    public void Pomodoro_WithAutoStart_CatchesUpPhasesThatEndedWhileAway()
    {
        TimerElementCore timer = new(null, _clock);
        timer.SetPomodoro(TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5));
        timer.SetAutoStartNextPhase(true);
        timer.Start();

        // 25 focus + 5 break + 25 focus = 55 min; at 62 min the second break (ends at 60) is over too.
        _clock.Advance(TimeSpan.FromMinutes(62));
        TimerTickResult tick = timer.Tick();
        Assert.True(tick.JustFinished);
        Assert.True(timer.IsRunning);
        Assert.Equal(PomodoroPhase.Focus, timer.Data.Phase);
        Assert.Equal(2, timer.Data.CompletedFocusSessions);
        Assert.Equal(_clock.UtcNow.AddMinutes(-62).AddMinutes(85), timer.Data.EndsAtUtc);
    }

    [Fact]
    public void Stopwatch_AccumulatesAcrossPauses()
    {
        TimerElementCore timer = new(null, _clock);
        timer.ApplyPreset("stopwatch");
        Assert.Equal("00:00", timer.DisplayText);
        timer.Start();
        _clock.Advance(TimeSpan.FromSeconds(90));
        timer.Pause();
        _clock.Advance(TimeSpan.FromMinutes(30));
        timer.Start();
        _clock.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromMinutes(2), timer.Elapsed);
        Assert.Equal("02:00", timer.DisplayText);
        Assert.Null(timer.NextDueUtc);
        Assert.Equal(TimerTickResult.None, timer.Tick());

        TimerElementCore reloaded = TimerElementCore.Load(timer.Save(), _clock);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(3), reloaded.Elapsed);
    }

    [Fact]
    public void Reset_And_SkipPhase()
    {
        TimerElementCore timer = new(null, _clock);
        timer.ApplyPreset("pomodoro-50-10");
        timer.Start();
        _clock.Advance(TimeSpan.FromMinutes(7));
        timer.SkipPhase();
        Assert.Equal(PomodoroPhase.Break, timer.Data.Phase);
        Assert.True(timer.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(10), timer.Remaining);
        Assert.Equal(0, timer.Data.CompletedFocusSessions);

        timer.Reset();
        Assert.Equal(TimerStatus.Idle, timer.Status);
        Assert.Equal(PomodoroPhase.Focus, timer.Data.Phase);
        Assert.Equal(TimeSpan.FromMinutes(50), timer.Remaining);
        Assert.Throws<ArgumentException>(() => timer.ApplyPreset("nope"));
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(0.2, "00:01")]
    [InlineData(59, "00:59")]
    [InlineData(1500, "25:00")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-5, "00:00")]
    public void FormatDuration_RoundsUpPartialSeconds(double seconds, string expected) =>
        Assert.Equal(expected, TimerElementCore.FormatDuration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Text_DescribesModePhaseAndState()
    {
        TimerElementCore timer = new(null, _clock);
        Assert.Equal("Pomodoro 25 min / 5 min - Focus: 25:00 left (ready)", timer.ToPlainText());
        timer.Start();
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(
            "## Deep work\n\n- **Mode:** Pomodoro 25 min / 5 min\n- **Focus:** 20:00 left\n- **Status:** Running\n- **Completed focus sessions:** 0",
            timer.ToMarkdown("Deep work"));
    }
}
