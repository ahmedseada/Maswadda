using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Timer and Reminder screens with a fake clock on the app's single scheduler: the one wake timer, live clock ticks,
/// finish/missed notifications through the ONE notification service, Snooze and Done.
/// </summary>
public sealed class ScheduledElementAlertTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaAlertTests_{Guid.NewGuid():N}");
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeWakeTimer _wake = new();
    private readonly RecordingElementNotifier _notifier = new();
    private readonly List<CanvasItemViewModel> _cards = [];
    private readonly ScheduledAlertService _scheduler;
    private readonly Guid _boardId = Guid.NewGuid();

    public ScheduledElementAlertTests()
    {
        Directory.CreateDirectory(_tempRoot);
        CardTarget target = new(_cards);
        _scheduler = new ScheduledAlertService(target, target, _notifier, _clock, _wake, NullLogger<ScheduledAlertService>.Instance);
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        foreach (CanvasItemViewModel card in _cards)
        {
            card.Dispose();
        }

        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void Timer_StartsCountsDownAndAnnouncesTheFinish_OnTheSingleSchedulerTimer()
    {
        TimerElementViewModel timer = CreateTimer();
        _scheduler.Start();
        _wake.Fire();
        Assert.Null(_scheduler.NextAlertWakeUtc);
        Assert.Null(_scheduler.ScheduledDelay);

        timer.StartPauseCommand.Execute(null);
        DateTimeOffset end = _clock.UtcNow.AddMinutes(25);
        Assert.True(timer.IsRunning);
        Assert.Equal(end, TimerElementCore.Load(timer.TextContent, _clock).NextDueUtc);
        Assert.Equal(TimeSpan.Zero, _wake.LastDelay);

        _wake.Fire();
        Assert.Equal(end, _scheduler.NextAlertWakeUtc);
        Assert.True(_wake.LastDelay <= TimeSpan.FromSeconds(1), "A running clock is refreshed every second.");

        _clock.Advance(TimeSpan.FromMinutes(10));
        _wake.Fire();
        Assert.Equal("15:00", timer.DisplayText);
        Assert.Empty(_notifier.Notifications);

        _clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        _wake.Fire();
        ElementAlertNotification finished = Assert.Single(_notifier.Notifications);
        Assert.Equal(CanvasItemType.Timer, finished.ItemType);
        Assert.Contains("Focus session finished", finished.Title);
        Assert.False(finished.WasMissed);
        Assert.False(timer.IsRunning);
        Assert.Equal("Break", timer.PhaseLabel);
        Assert.Equal(1, timer.CompletedFocusSessions);
        Assert.Null(_scheduler.ScheduledDelay);
    }

    [Fact]
    public void Timer_FinishedWhileTheAppWasClosed_IsAnnouncedAsMissed()
    {
        TimerElementViewModel timer = CreateTimer();
        timer.ApplyPresetCommand.Execute("countdown-10");
        timer.StartPauseCommand.Execute(null);

        _clock.Advance(TimeSpan.FromHours(2));
        _scheduler.Start();
        _wake.Fire();

        ElementAlertNotification alert = Assert.Single(_notifier.Notifications);
        Assert.True(alert.WasMissed);
        Assert.Contains("while Maswadda was closed", alert.Message);
        Assert.True(timer.IsFinished);
    }

    [Fact]
    public async Task Reminder_MissedOnStartup_ThenSnoozedAndDone_ThroughTheSameNotificationService()
    {
        ReminderElementViewModel reminder = CreateReminder();
        reminder.Text = "Call Sam";
        await reminder.RescheduleAsync(_clock.UtcNow.UtcDateTime.AddHours(-2));
        TimerElementViewModel timer = CreateTimer();
        timer.ApplyPresetCommand.Execute("countdown-10");
        timer.StartPauseCommand.Execute(null);

        _scheduler.Start();
        _wake.Fire();

        ElementAlertNotification missed = Assert.Single(_notifier.Notifications);
        Assert.Equal(CanvasItemType.Reminder, missed.ItemType);
        Assert.True(missed.WasMissed);
        Assert.Contains("Call Sam", missed.Message);
        Assert.Contains("while Maswadda was closed", missed.Message);
        Assert.Equal(ReminderStatus.Fired, reminder.Status);
        Assert.True(reminder.CanSnooze);

        reminder.SnoozeCommand.Execute("15m");
        Assert.True(reminder.IsSnoozed);
        _wake.Fire();
        Assert.Equal(_clock.UtcNow.AddMinutes(10), _scheduler.NextAlertWakeUtc);

        // The timer's finish and the snoozed reminder go through the same notification service.
        _clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        _wake.Fire();
        Assert.Equal(2, _notifier.Notifications.Count);
        Assert.Equal(CanvasItemType.Timer, _notifier.Notifications[^1].ItemType);
        Assert.False(_notifier.Notifications[^1].WasMissed);
        Assert.Equal(_clock.UtcNow.AddMinutes(5).AddSeconds(-1), _scheduler.NextAlertWakeUtc);

        _clock.Advance(TimeSpan.FromMinutes(5));
        _wake.Fire();
        Assert.Equal(3, _notifier.Notifications.Count);
        Assert.Equal(CanvasItemType.Reminder, _notifier.Notifications[^1].ItemType);
        Assert.False(_notifier.Notifications[^1].WasMissed);

        reminder.DoneCommand.Execute(null);
        Assert.True(reminder.IsDone);
        _wake.Fire();
        Assert.Null(_scheduler.NextAlertWakeUtc);
        Assert.Equal(3, _notifier.Notifications.Count);
    }

    [Fact]
    public async Task Reminder_EditsDateTimeAndRepeat_AndDoneMovesARepeatToItsNextTime()
    {
        ReminderElementViewModel reminder = CreateReminder();
        reminder.DueDate = new DateTime(2026, 12, 24);
        reminder.DueTimeText = "9:30 pm";
        Assert.Equal("21:30", reminder.DueTimeText);
        Assert.Equal(new DateTime(2026, 12, 24), reminder.DueDate);
        reminder.DueTimeText = "later";
        Assert.True(reminder.HasTimeError);

        reminder.Repeat = ReminderRepeat.Daily;
        await reminder.RescheduleAsync(new DateTime(2026, 12, 23, 8, 0, 0));
        reminder.DoneCommand.Execute(null);

        ReminderElementCore saved = ReminderElementCore.Load(reminder.TextContent, _clock, TimeZoneInfo.Utc);
        Assert.False(saved.IsDone);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero), saved.Data.DueAtUtc);
        Assert.True(ReminderElementViewModel.TryParseTime("0930", out TimeSpan t) && t == new TimeSpan(9, 30, 0));
    }

    [Fact]
    public void Scheduler_LiveTicks_UseTheOneTimer_AndItSleepsWhenNothingIsScheduled()
    {
        _scheduler.Start();
        _wake.Fire();
        int minuteTicks = 0;
        IDisposable minute = _scheduler.SubscribeLive(() => minuteTicks++, LiveTickRate.Minute);
        Assert.Equal(TimeSpan.FromMinutes(1), _scheduler.ScheduledDelay);

        _clock.Advance(TimeSpan.FromMinutes(1));
        _wake.Fire();
        Assert.Equal(1, minuteTicks);

        minute.Dispose();
        Assert.Null(_scheduler.ScheduledDelay);
        Assert.True(_wake.Stopped);
    }

    [Fact]
    public void NotificationService_PublishesAnInAppToast_ForEveryAlert()
    {
        RecordingNotificationCenter center = new();
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        using TrayBalloonNotifier tray = new(NullLogger<TrayBalloonNotifier>.Instance);
        ElementNotificationService notifications = new(center, tray, services, NullLogger<ElementNotificationService>.Instance);

        notifications.Notify(new ElementAlertNotification("Timer: Focus session finished", "Time for a break.", _boardId, Guid.NewGuid(), CanvasItemType.Timer, false, PlaySound: false));
        notifications.Notify(new ElementAlertNotification("Reminder", "Call Sam", _boardId, Guid.NewGuid(), CanvasItemType.Reminder, true, PlaySound: false));

        Assert.Equal(["Timer: Focus session finished", "Reminder"], center.Published);
    }

    private TimerElementViewModel CreateTimer()
    {
        TimerElementViewModel timer = Assert.IsType<TimerElementViewModel>(Create(CanvasItemType.Timer, "Focus"));
        timer.UseClock(_clock, _scheduler);
        return timer;
    }

    private ReminderElementViewModel CreateReminder()
    {
        ReminderElementViewModel reminder = Assert.IsType<ReminderElementViewModel>(Create(CanvasItemType.Reminder, "Reminder"));
        reminder.UseClock(_clock, TimeZoneInfo.Utc, _scheduler);
        return reminder;
    }

    private CanvasItemViewModel Create(CanvasItemType type, string title)
    {
        CanvasItemViewModel vm = TestElements.Create(
            CanvasItem.Create(_boardId, type, title, CanvasRect.Create(0, 0, 300, 240), StorageMode.Inline, _clock.UtcNow),
            new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault")),
            new InlineUiDeliveryBus(),
            new RecordingNotificationCenter());
        _cards.Add(vm);
        return vm;
    }

    /// <summary>Storage stand-in: the cards' current text is "the database", and alerts update the cards.</summary>
    private sealed class CardTarget(List<CanvasItemViewModel> cards) : IScheduledElementQuery, IScheduledAlertTarget
    {
        public Task<IReadOnlyList<ScheduledElementRecord>> GetScheduledElementsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ScheduledElementRecord>>(cards
                .Where(c => c.ItemType is CanvasItemType.Timer or CanvasItemType.Reminder)
                .Select(c => new ScheduledElementRecord(c.Id, c.BoardId, c.ItemType, c.Title, c.TextContent))
                .ToList());

        public Task ApplyAsync(ScheduledAlert alert, CancellationToken ct = default)
        {
            CanvasItemViewModel card = cards.Single(c => c.Id == alert.ItemId);
            card.Model.UpdateText(alert.UpdatedTextContent, DateTimeOffset.UtcNow);
            card.TextContent = alert.UpdatedTextContent;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingElementNotifier : IElementNotificationService
    {
        public List<ElementAlertNotification> Notifications { get; } = [];

        public void Notify(ElementAlertNotification notification) => Notifications.Add(notification);
    }

    private sealed class FakeWakeTimer : IUiWakeTimer
    {
        public event EventHandler? Elapsed;

        public TimeSpan? LastDelay { get; private set; }

        public bool Stopped { get; private set; }

        public void Schedule(TimeSpan delay)
        {
            LastDelay = delay;
            Stopped = false;
        }

        public void Stop()
        {
            Stopped = true;
            LastDelay = null;
        }

        public void Fire() => Elapsed?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
        }
    }
}
