using System.Globalization;
using System.Text.Json.Serialization;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Elements;

/// <summary>What the Timer element counts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimerMode>))]
public enum TimerMode
{
    /// <summary>Alternating focus and break countdowns.</summary>
    Pomodoro = 0,

    /// <summary>A single countdown of a custom length.</summary>
    Countdown = 1,

    /// <summary>Counts up from zero.</summary>
    Stopwatch = 2
}

[JsonConverter(typeof(JsonStringEnumConverter<TimerStatus>))]
public enum TimerStatus
{
    Idle = 0,
    Running = 1,
    Paused = 2,
    Finished = 3
}

[JsonConverter(typeof(JsonStringEnumConverter<PomodoroPhase>))]
public enum PomodoroPhase
{
    Focus = 0,
    Break = 1
}

/// <summary>A timer preset shown in the card's preset menu.</summary>
public sealed record TimerPreset(string Key, string Label, TimerMode Mode, int FocusMinutes, int BreakMinutes);

/// <summary>
/// Persisted data of a Timer element. A running countdown stores its absolute end time and a running stopwatch its
/// start time, so the timer keeps counting across pad switches and app restarts.
/// </summary>
public sealed record TimerElementData
{
    public TimerMode Mode { get; init; } = TimerMode.Pomodoro;

    public int FocusSeconds { get; init; } = 25 * 60;

    public int BreakSeconds { get; init; } = 5 * 60;

    /// <summary>Length of a <see cref="TimerMode.Countdown"/>.</summary>
    public int CountdownSeconds { get; init; } = 10 * 60;

    public PomodoroPhase Phase { get; init; } = PomodoroPhase.Focus;

    public TimerStatus Status { get; init; } = TimerStatus.Idle;

    /// <summary>When the running countdown reaches zero.</summary>
    public DateTimeOffset? EndsAtUtc { get; init; }

    /// <summary>Time left while paused (countdown modes).</summary>
    public long RemainingMs { get; init; }

    /// <summary>When the current stopwatch run started.</summary>
    public DateTimeOffset? RunStartedAtUtc { get; init; }

    /// <summary>Stopwatch time accumulated before the current run.</summary>
    public long ElapsedMs { get; init; }

    public int CompletedFocusSessions { get; init; }

    /// <summary>Start the next Pomodoro phase automatically when one ends.</summary>
    public bool AutoStartNextPhase { get; init; }

    public bool PlaySound { get; init; } = true;

    public DateTimeOffset? LastFinishedAtUtc { get; init; }
}

/// <summary>Result of <see cref="TimerElementCore.Tick"/>: whether a countdown just ended and what to tell the user.</summary>
public sealed record TimerTickResult(bool JustFinished, bool FinishedWhileAway, DateTimeOffset? FinishedAtUtc, string? NotificationTitle, string? NotificationMessage)
{
    public static TimerTickResult None { get; } = new(false, false, null, null, null);
}

/// <summary>
/// Timer element core: Pomodoro (25/5, 50/10, custom), countdown and stopwatch with start/pause/reset. All time maths
/// uses the injected clock and stored absolute times, so a running timer survives switching pads and restarting.
/// </summary>
public sealed partial class TimerElementCore : ElementCoreBase<TimerElementData>
{
    public const int MaxDurationSeconds = 24 * 60 * 60;

    /// <summary>A countdown that ended more than this long before it was noticed is reported as finished while away.</summary>
    public static readonly TimeSpan AwayThreshold = TimeSpan.FromSeconds(5);

    private readonly IDateTimeProvider _clock;

    public TimerElementCore(TimerElementData? data, IDateTimeProvider clock)
        : base(data ?? new TimerElementData())
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public static TimerElementCore Load(string? stored, IDateTimeProvider clock) =>
        new(LoadData(stored, () => new TimerElementData()), clock);

    public static IReadOnlyList<TimerPreset> Presets { get; } =
    [
        new("pomodoro-25-5", "Pomodoro 25 / 5", TimerMode.Pomodoro, 25, 5),
        new("pomodoro-50-10", "Pomodoro 50 / 10", TimerMode.Pomodoro, 50, 10),
        new("countdown-10", "Countdown 10 min", TimerMode.Countdown, 10, 0),
        new("stopwatch", "Stopwatch", TimerMode.Stopwatch, 0, 0)
    ];

    public TimerMode Mode => Data.Mode;

    public TimerStatus Status => Data.Status;

    public bool IsRunning => Data.Status == TimerStatus.Running;

    /// <summary>Length of the current countdown phase (zero for the stopwatch).</summary>
    public TimeSpan CurrentDuration => TimeSpan.FromSeconds(Data.Mode switch
    {
        TimerMode.Pomodoro => Data.Phase == PomodoroPhase.Focus ? Data.FocusSeconds : Data.BreakSeconds,
        TimerMode.Countdown => Data.CountdownSeconds,
        _ => 0
    });

    /// <summary>Time left in the current countdown phase (zero for the stopwatch or once finished).</summary>
    public TimeSpan Remaining
    {
        get
        {
            if (Data.Mode == TimerMode.Stopwatch)
            {
                return TimeSpan.Zero;
            }

            return Data.Status switch
            {
                TimerStatus.Running when Data.EndsAtUtc is { } end => Max(TimeSpan.Zero, end - _clock.UtcNow),
                TimerStatus.Paused => TimeSpan.FromMilliseconds(Math.Max(0, Data.RemainingMs)),
                TimerStatus.Finished => TimeSpan.Zero,
                _ => CurrentDuration
            };
        }
    }

    /// <summary>Stopwatch time, or time spent in the current countdown phase.</summary>
    public TimeSpan Elapsed
    {
        get
        {
            if (Data.Mode != TimerMode.Stopwatch)
            {
                return Max(TimeSpan.Zero, CurrentDuration - Remaining);
            }

            TimeSpan accumulated = TimeSpan.FromMilliseconds(Math.Max(0, Data.ElapsedMs));
            return Data.Status == TimerStatus.Running && Data.RunStartedAtUtc is { } started
                ? accumulated + Max(TimeSpan.Zero, _clock.UtcNow - started)
                : accumulated;
        }
    }

    /// <summary>0..1 through the current countdown phase (0 for the stopwatch).</summary>
    public double Progress
    {
        get
        {
            double total = CurrentDuration.TotalMilliseconds;
            return total <= 0 ? 0 : Math.Clamp(1 - (Remaining.TotalMilliseconds / total), 0, 1);
        }
    }

    /// <summary>The big clock text: remaining time for countdowns, elapsed time for the stopwatch.</summary>
    public string DisplayText => FormatDuration(Data.Mode == TimerMode.Stopwatch ? Elapsed : Remaining);

    /// <summary>When the running countdown ends, for scheduling the finish notification.</summary>
    public DateTimeOffset? NextDueUtc => Data.Mode != TimerMode.Stopwatch && IsRunning ? Data.EndsAtUtc : null;

    public string PhaseLabel => Data.Mode switch
    {
        TimerMode.Pomodoro => Data.Phase == PomodoroPhase.Focus ? "Focus" : "Break",
        TimerMode.Countdown => "Countdown",
        _ => "Stopwatch"
    };

    public void ApplyPreset(string presetKey)
    {
        TimerPreset preset = Presets.FirstOrDefault(p => p.Key == presetKey)
            ?? throw new ArgumentException($"Unknown timer preset '{presetKey}'.", nameof(presetKey));
        Data = preset.Mode switch
        {
            TimerMode.Pomodoro => ResetState(Data with { Mode = TimerMode.Pomodoro, FocusSeconds = preset.FocusMinutes * 60, BreakSeconds = preset.BreakMinutes * 60 }),
            TimerMode.Countdown => ResetState(Data with { Mode = TimerMode.Countdown, CountdownSeconds = preset.FocusMinutes * 60 }),
            _ => ResetState(Data with { Mode = TimerMode.Stopwatch })
        };
    }

    /// <summary>Custom Pomodoro lengths; resets the timer.</summary>
    public void SetPomodoro(TimeSpan focus, TimeSpan breakLength) =>
        Data = ResetState(Data with { Mode = TimerMode.Pomodoro, FocusSeconds = ClampSeconds(focus), BreakSeconds = ClampSeconds(breakLength) });

    /// <summary>Custom countdown length; resets the timer.</summary>
    public void SetCountdown(TimeSpan duration) =>
        Data = ResetState(Data with { Mode = TimerMode.Countdown, CountdownSeconds = ClampSeconds(duration) });

    public void SetMode(TimerMode mode) => Data = ResetState(Data with { Mode = mode });

    public void SetAutoStartNextPhase(bool enabled) => Data = Data with { AutoStartNextPhase = enabled };

    public void SetPlaySound(bool enabled) => Data = Data with { PlaySound = enabled };

    /// <summary>Starts or resumes. A finished countdown restarts from its full length.</summary>
    public void Start()
    {
        DateTimeOffset now = _clock.UtcNow;
        if (IsRunning)
        {
            return;
        }

        if (Data.Mode == TimerMode.Stopwatch)
        {
            Data = Data with { Status = TimerStatus.Running, RunStartedAtUtc = now };
            return;
        }

        TimeSpan left = Data.Status == TimerStatus.Paused ? TimeSpan.FromMilliseconds(Math.Max(0, Data.RemainingMs)) : CurrentDuration;
        if (left <= TimeSpan.Zero)
        {
            left = CurrentDuration;
        }

        Data = Data with { Status = TimerStatus.Running, EndsAtUtc = now + left, RemainingMs = 0 };
    }

    public void Pause()
    {
        if (!IsRunning)
        {
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        Data = Data.Mode == TimerMode.Stopwatch
            ? Data with { Status = TimerStatus.Paused, ElapsedMs = (long)Elapsed.TotalMilliseconds, RunStartedAtUtc = null }
            : Data with { Status = TimerStatus.Paused, RemainingMs = (long)Max(TimeSpan.Zero, (Data.EndsAtUtc ?? now) - now).TotalMilliseconds, EndsAtUtc = null };
    }

    public void ToggleStartPause()
    {
        if (IsRunning)
        {
            Pause();
        }
        else
        {
            Start();
        }
    }

    /// <summary>Stops and returns to the full length (or zero for the stopwatch). A Pomodoro goes back to Focus.</summary>
    public void Reset() => Data = ResetState(Data) with { Phase = PomodoroPhase.Focus };

    /// <summary>Skips to the next Pomodoro phase without counting the current one.</summary>
    public void SkipPhase()
    {
        if (Data.Mode != TimerMode.Pomodoro)
        {
            return;
        }

        bool wasRunning = IsRunning;
        Data = ResetState(Data with { Phase = Data.Phase == PomodoroPhase.Focus ? PomodoroPhase.Break : PomodoroPhase.Focus });
        if (wasRunning)
        {
            Start();
        }
    }

    /// <summary>
    /// Call on every UI tick and once after loading. When a running countdown has reached zero it finishes (a Pomodoro
    /// moves to its next phase, starting it when auto-start is on, catching up phases that ended while the app was closed).
    /// </summary>
    public TimerTickResult Tick()
    {
        if (Data.Mode == TimerMode.Stopwatch || !IsRunning || Data.EndsAtUtc is not { } end)
        {
            return TimerTickResult.None;
        }

        DateTimeOffset now = _clock.UtcNow;
        if (now < end)
        {
            return TimerTickResult.None;
        }

        bool away = now - end > AwayThreshold;
        string title;
        string message;
        if (Data.Mode == TimerMode.Countdown)
        {
            Data = Data with { Status = TimerStatus.Finished, EndsAtUtc = null, RemainingMs = 0, LastFinishedAtUtc = end };
            title = "Timer finished";
            message = $"{FormatDuration(CurrentDuration)} countdown is up.";
        }
        else
        {
            PomodoroPhase finished = Data.Phase;
            AdvancePomodoro(end, now);
            title = finished == PomodoroPhase.Focus ? "Focus session finished" : "Break is over";
            message = finished == PomodoroPhase.Focus
                ? $"Time for a {FormatMinutes(Data.BreakSeconds)} break."
                : $"Ready for the next {FormatMinutes(Data.FocusSeconds)} focus session.";
        }

        if (away)
        {
            message += $" (Finished at {end.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)} while Maswadda was closed or busy.)";
        }

        return new TimerTickResult(true, away, end, title, message);
    }

    /// <summary>"mm:ss", or "h:mm:ss" from one hour.</summary>
    public static string FormatDuration(TimeSpan span)
    {
        TimeSpan safe = span < TimeSpan.Zero ? TimeSpan.Zero : span;
        long totalSeconds = (long)Math.Ceiling(safe.TotalSeconds - 1e-9);
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{seconds:00}");
    }

    public override string ToPlainText()
    {
        string state = Data.Status switch
        {
            TimerStatus.Running => "running",
            TimerStatus.Paused => "paused",
            TimerStatus.Finished => "finished",
            _ => "ready"
        };
        string clock = Data.Mode == TimerMode.Stopwatch ? $"{DisplayText} elapsed" : $"{DisplayText} left";
        return $"{DescribeMode()} - {PhaseLabel}: {clock} ({state})";
    }

    public override string ToMarkdown(string title)
    {
        string body = $"- **Mode:** {DescribeMode()}\n- **{PhaseLabel}:** {(Data.Mode == TimerMode.Stopwatch ? $"{DisplayText} elapsed" : $"{DisplayText} left")}\n- **Status:** {Data.Status}";
        if (Data.Mode == TimerMode.Pomodoro)
        {
            body += $"\n- **Completed focus sessions:** {Data.CompletedFocusSessions}";
        }

        return MarkdownBlocks.Heading(title) + body;
    }

    private string DescribeMode() => Data.Mode switch
    {
        TimerMode.Pomodoro => $"Pomodoro {FormatMinutes(Data.FocusSeconds)} / {FormatMinutes(Data.BreakSeconds)}",
        TimerMode.Countdown => $"Countdown {FormatDuration(TimeSpan.FromSeconds(Data.CountdownSeconds))}",
        _ => "Stopwatch"
    };

    private void AdvancePomodoro(DateTimeOffset phaseEnd, DateTimeOffset now)
    {
        DateTimeOffset end = phaseEnd;
        TimerElementData next = Data;
        do
        {
            next = NextPhase(next) with { LastFinishedAtUtc = end };
            if (!next.AutoStartNextPhase)
            {
                Data = next with { Status = TimerStatus.Idle, EndsAtUtc = null, RemainingMs = 0 };
                return;
            }

            int seconds = Math.Max(1, next.Phase == PomodoroPhase.Focus ? next.FocusSeconds : next.BreakSeconds);
            end += TimeSpan.FromSeconds(seconds);
            next = next with { Status = TimerStatus.Running, EndsAtUtc = end };
        }
        while (end <= now);

        Data = next;
    }

    private static TimerElementData NextPhase(TimerElementData data) => data.Phase == PomodoroPhase.Focus
        ? data with { Phase = PomodoroPhase.Break, CompletedFocusSessions = data.CompletedFocusSessions + 1 }
        : data with { Phase = PomodoroPhase.Focus };

    private static TimerElementData ResetState(TimerElementData data) =>
        data with { Status = TimerStatus.Idle, EndsAtUtc = null, RemainingMs = 0, RunStartedAtUtc = null, ElapsedMs = 0 };

    private static int ClampSeconds(TimeSpan span) =>
        (int)Math.Clamp(Math.Round(span.TotalSeconds), 1, MaxDurationSeconds);

    private static string FormatMinutes(int seconds) =>
        seconds % 60 == 0 ? $"{seconds / 60} min" : FormatDuration(TimeSpan.FromSeconds(seconds));

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
