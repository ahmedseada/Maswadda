using System.Windows.Threading;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>A one-shot UI-thread wake-up (the app's single scheduling timer); replaceable in tests.</summary>
public interface IUiWakeTimer : IDisposable
{
    /// <summary>Raised on the UI thread when the scheduled delay has passed.</summary>
    event EventHandler? Elapsed;

    /// <summary>(Re)schedules the single wake-up; the previous one is replaced.</summary>
    void Schedule(TimeSpan delay);

    void Stop();
}

/// <summary><see cref="IUiWakeTimer"/> on a WPF <see cref="DispatcherTimer"/>.</summary>
public sealed class DispatcherWakeTimer : IUiWakeTimer
{
    private readonly DispatcherTimer _timer;

    public DispatcherWakeTimer()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += OnTick;
    }

    public event EventHandler? Elapsed;

    public void Schedule(TimeSpan delay)
    {
        _timer.Stop();
        _timer.Interval = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _timer.Stop();
        Elapsed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Where a due alert's updated card content goes: storage, and the card itself when its pad is open.</summary>
public interface IScheduledAlertTarget
{
    Task ApplyAsync(ScheduledAlert alert, CancellationToken ct = default);
}

/// <summary>Saves the updated content (reminder marked fired, timer finished or moved on) and refreshes an open card.</summary>
public sealed class BoardScheduledAlertTarget : IScheduledAlertTarget
{
    private readonly ItemCaptureService _capture;
    private readonly BoardViewModel _board;
    private readonly IDateTimeProvider _clock;

    public BoardScheduledAlertTarget(ItemCaptureService capture, BoardViewModel board, IDateTimeProvider clock)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task ApplyAsync(ScheduledAlert alert, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        await _capture.UpdateModeContentAsync(alert.ItemId, alert.ItemType, alert.UpdatedTextContent, ct);
        CanvasItemViewModel? open = _board.Items.FirstOrDefault(i => i.Id == alert.ItemId);
        if (open is not null && !open.IsEditing)
        {
            ModeContent.Write(open.Model, alert.ItemType, alert.UpdatedTextContent, _clock.UtcNow);
            open.TextContent = open.Model.TextContent;
            open.RefreshMetadata();
        }
    }
}

/// <summary>How often a live subscriber (a card showing a running clock) wants to be refreshed.</summary>
public enum LiveTickRate
{
    /// <summary>Every second (running timers).</summary>
    Second = 0,

    /// <summary>At each minute boundary (relative "due in" texts).</summary>
    Minute = 1
}

/// <summary>
/// The app's ONE scheduler for Timer and Reminder alerts. It reads every Timer/Reminder card on every pad, lets
/// <see cref="ScheduledAlertPlanner"/> decide what is due, saves the updated content, notifies through the single
/// <see cref="IElementNotificationService"/> and sleeps until <see cref="ScheduledAlertPlan.NextWakeUtc"/>. The same
/// single timer drives the live clocks of visible cards (no per-card timers). Cards call <see cref="RequestCheck"/>
/// after the user changes a schedule; reminders that fell due while the app was closed are reported on the first check.
/// Nothing runs while there is nothing scheduled and no clock is visible.
/// </summary>
public sealed class ScheduledAlertService : IDisposable
{
    /// <summary>Upper bound of one sleep while an alert is pending, so sleep/resume and clock changes are caught.</summary>
    public static readonly TimeSpan MaxSleep = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(15);

    private readonly IScheduledElementQuery _query;
    private readonly IScheduledAlertTarget _target;
    private readonly IElementNotificationService _notifier;
    private readonly IDateTimeProvider _clock;
    private readonly IUiWakeTimer _timer;
    private readonly ILogger<ScheduledAlertService> _logger;
    private readonly List<Action> _secondSubscribers = [];
    private readonly List<Action> _minuteSubscribers = [];
    private DateTimeOffset _appStartedAtUtc;
    private DateTimeOffset _lastMinuteTick;
    private bool _checkPending;
    private bool _checking;
    private bool _disposed;

    private readonly Maswadda.Application.Variables.PadVariables? _variables;

    public ScheduledAlertService(
        IScheduledElementQuery query,
        IScheduledAlertTarget target,
        IElementNotificationService notifier,
        IDateTimeProvider clock,
        IUiWakeTimer timer,
        ILogger<ScheduledAlertService> logger,
        Maswadda.Application.Variables.PadVariables? variables = null)
    {
        _variables = variables;
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _timer = timer ?? throw new ArgumentNullException(nameof(timer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timer.Elapsed += OnTimerElapsed;
    }

    /// <summary>Raised after every check, so also soon after a reminder or an event changed: calendar cards read again.</summary>
    public event Action? Checked;

    /// <summary>Raised for every timer that ended and reminder that fell due, after the user was told (Event cards).</summary>
    public event Action<ScheduledAlert>? Alerted;

    /// <summary>True after <see cref="Start"/>.</summary>
    public bool IsStarted { get; private set; }

    /// <summary>When the next Timer/Reminder alert falls due (null when nothing is scheduled).</summary>
    public DateTimeOffset? NextAlertWakeUtc { get; private set; }

    /// <summary>When the scheduler will wake next (alerts or live clocks); null when it sleeps indefinitely.</summary>
    public TimeSpan? ScheduledDelay { get; private set; }

    /// <summary>Starts scheduling; the first check reports reminders missed while the app was closed.</summary>
    public void Start()
    {
        if (IsStarted || _disposed)
        {
            return;
        }

        IsStarted = true;
        _appStartedAtUtc = _clock.UtcNow;
        _lastMinuteTick = _appStartedAtUtc;
        RequestCheck();
    }

    /// <summary>Re-reads the schedule soon (a card started/paused a timer or changed a reminder).</summary>
    public void RequestCheck()
    {
        if (!IsStarted || _disposed)
        {
            return;
        }

        _checkPending = true;
        ScheduledDelay = TimeSpan.Zero;
        _timer.Schedule(TimeSpan.Zero);
    }

    /// <summary>Refreshes <paramref name="onTick"/> at <paramref name="rate"/> until the returned handle is disposed.</summary>
    public IDisposable SubscribeLive(Action onTick, LiveTickRate rate)
    {
        ArgumentNullException.ThrowIfNull(onTick);
        List<Action> list = rate == LiveTickRate.Second ? _secondSubscribers : _minuteSubscribers;
        list.Add(onTick);
        ScheduleNext();
        return new LiveSubscription(this, list, onTick);
    }

    /// <summary>Plans now: applies and announces every due alert and remembers the next wake time.</summary>
    public async Task CheckNowAsync(CancellationToken ct = default)
    {
        if (_checking)
        {
            _checkPending = true;
            return;
        }

        _checking = true;
        try
        {
            IReadOnlyList<ScheduledElementRecord> records = await _query.GetScheduledElementsAsync(ct);
            ScheduledAlertPlan plan = ScheduledAlertPlanner.Plan(records, _clock, IsStarted ? _appStartedAtUtc : null);
            foreach (ScheduledAlert alert in plan.DueNow)
            {
                try
                {
                    await _target.ApplyAsync(alert, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not save the alert state of card {ItemId}.", alert.ItemId);
                }

                _notifier.Notify(new ElementAlertNotification(
                    _variables?.Fill(alert.Title, alert.BoardId) ?? alert.Title,
                    _variables?.Fill(alert.Message, alert.BoardId) ?? alert.Message,
                    alert.BoardId,
                    alert.ItemId,
                    alert.ItemType,
                    alert.WasMissed,
                    alert.PlaySound));
                if (Alerted is { } alerted)
                {
                    SafeInvoke(() => alerted(alert));
                }
            }

            NextAlertWakeUtc = plan.NextWakeUtc;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Scheduled alerts could not be checked.");
        }
        finally
        {
            _checking = false;
        }

        if (Checked is { } changed)
        {
            SafeInvoke(changed);
        }
    }

    private async void OnTimerElapsed(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            DateTimeOffset now = _clock.UtcNow;
            bool alertDue = NextAlertWakeUtc is { } wake && now >= wake;
            if (_checkPending || alertDue)
            {
                _checkPending = false;
                await CheckNowAsync();
            }

            RaiseLiveTicks();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scheduled alert tick failed.");
        }
        finally
        {
            ScheduleNext();
        }
    }

    private void RaiseLiveTicks()
    {
        foreach (Action tick in _secondSubscribers.ToArray())
        {
            SafeInvoke(tick);
        }

        DateTimeOffset now = _clock.UtcNow;
        if (_minuteSubscribers.Count > 0 && TruncateToMinute(now) > TruncateToMinute(_lastMinuteTick))
        {
            _lastMinuteTick = now;
            foreach (Action tick in _minuteSubscribers.ToArray())
            {
                SafeInvoke(tick);
            }
        }
    }

    private void SafeInvoke(Action tick)
    {
        try
        {
            tick();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A live card refresh failed.");
        }
    }

    /// <summary>Sleeps until the earliest of: the next alert, the next second (running clocks), the next minute.</summary>
    private void ScheduleNext()
    {
        if (_disposed || !IsStarted)
        {
            return;
        }

        if (_checkPending)
        {
            ScheduledDelay = TimeSpan.Zero;
            _timer.Schedule(TimeSpan.Zero);
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        TimeSpan? delay = null;
        if (NextAlertWakeUtc is { } wake)
        {
            delay = Min(delay, Clamp(wake - now, MaxSleep));
        }

        if (_secondSubscribers.Count > 0)
        {
            delay = Min(delay, TimeSpan.FromMilliseconds(1000 - now.Millisecond));
        }

        if (_minuteSubscribers.Count > 0)
        {
            delay = Min(delay, TruncateToMinute(now).AddMinutes(1) - now);
        }

        ScheduledDelay = delay;
        if (delay is { } d)
        {
            _timer.Schedule(d < MinDelay ? MinDelay : d);
        }
        else
        {
            _timer.Stop();
        }
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan max) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value > max ? max : value;

    private static TimeSpan Min(TimeSpan? current, TimeSpan candidate) =>
        current is { } c && c < candidate ? c : candidate;

    private static DateTimeOffset TruncateToMinute(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, value.Offset);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Elapsed -= OnTimerElapsed;
        _timer.Stop();
        _secondSubscribers.Clear();
        _minuteSubscribers.Clear();
    }

    private sealed class LiveSubscription(ScheduledAlertService owner, List<Action> list, Action tick) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            list.Remove(tick);
            owner.ScheduleNext();
        }
    }
}
