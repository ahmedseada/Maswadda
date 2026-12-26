using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Timer: Pomodoro, countdown or stopwatch with a live clock and a finish notification.</summary>
public sealed class TimerElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Timer;
    public override string DisplayName => "Date & Time";
    public override IReadOnlyList<CanvasItemType> Modes => TimerElementViewModel.TimeModes;
    public override string ModeName => "Timer";
    public override string NewTitle => ModeName;
    public override string BadgeText => "TIMER";
    public override IReadOnlyList<string> OtherNames => ["timer", "date", "time", "التاريخ والوقت", "تاريخ", "وقت", "pomodoro", "countdown", "stopwatch", "clock", "مؤقت", "ساعة"];
    public override string Description => "Pomodoro, countdown or stopwatch: presets, start/pause/reset/skip, a notification when time is up";
    public override string BadgeColor => "#DC2626";
    public override string IconKey => "IconElementTimer";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(280, 250);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Timer/TimerElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TimerElementCore.Load(storedText, ElementAppServicesRegistration.SystemClock);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TimerElementViewModel(this, model, services);
}

/// <summary>
/// Timer element over <see cref="TimerElementCore"/>. Running timers store absolute times, so they keep counting across
/// pads and restarts. The clock face refreshes from the app's single <see cref="ScheduledAlertService"/> timer (no
/// per-card timers), and the finish (or a finish missed while the app was closed) is announced by that service through
/// the one notification service shared with Reminder. The notification only informs; the card shows the next step.
/// </summary>
public sealed class TimerElementViewModel : CanvasItemViewModel
{
    /// <summary>The modes of the Date &amp; Time element. What runs or waits in one goes on while another is shown.</summary>
    public static IReadOnlyList<CanvasItemType> TimeModes { get; } = [CanvasItemType.Timer, CanvasItemType.Reminder, CanvasItemType.Calendar, CanvasItemType.Agenda];

    private IDateTimeProvider _clock;
    private ScheduledAlertService? _scheduler;
    private bool _schedulerOverridden;
    private TimerElementCore _timer;
    private IDisposable? _live;
    private bool _writing;

    public TimerElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        _timer = TimerElementCore.Load(model.TextContent, _clock);
        Action<Exception> onError = ex => Notifications.ReportCrash("Timer", ex);
        StartPauseCommand = new AsyncRelayCommand(() => ChangeAsync(() => _timer.ToggleStartPause()), onError: onError);
        ResetCommand = new AsyncRelayCommand(() => ChangeAsync(() => _timer.Reset()), onError: onError);
        SkipCommand = new AsyncRelayCommand(() => ChangeAsync(() => _timer.SkipPhase()), () => _timer.Mode == TimerMode.Pomodoro, onError);
        ApplyPresetCommand = new AsyncRelayCommand<string>(key => ChangeAsync(() => _timer.ApplyPreset(key ?? string.Empty)), onError: onError);
        CustomCountdownCommand = new AsyncRelayCommand(CustomCountdownAsync, onError: onError);
        CustomPomodoroCommand = new AsyncRelayCommand(CustomPomodoroAsync, onError: onError);
        ToggleAutoStartCommand = new AsyncRelayCommand(() => ChangeAsync(() => _timer.SetAutoStartNextPhase(!_timer.Data.AutoStartNextPhase)), onError: onError);
        ToggleSoundCommand = new AsyncRelayCommand(() => ChangeAsync(() => _timer.SetPlaySound(!_timer.Data.PlaySound)), onError: onError);
    }

    public ICommand StartPauseCommand { get; }
    public ICommand ResetCommand { get; }

    /// <summary>Skips to the next Pomodoro phase (focus ↔ break) without counting the current one.</summary>
    public ICommand SkipCommand { get; }

    /// <summary>Applies a preset (parameter: its key, see <see cref="TimerElementCore.Presets"/>).</summary>
    public ICommand ApplyPresetCommand { get; }

    public ICommand CustomCountdownCommand { get; }
    public ICommand CustomPomodoroCommand { get; }
    public ICommand ToggleAutoStartCommand { get; }
    public ICommand ToggleSoundCommand { get; }

    public IReadOnlyList<TimerPreset> Presets => TimerElementCore.Presets;

    /// <summary>A preset picked in the body's preset box (applies it, then resets).</summary>
    public TimerPreset? SelectedPreset
    {
        get => null;
        set
        {
            if (value is not null)
            {
                ApplyPresetCommand.Execute(value.Key);
            }

            OnPropertyChanged();
        }
    }

    public string DisplayText => _timer.DisplayText;
    public string PhaseLabel => _timer.PhaseLabel;
    public double Progress => _timer.Mode == TimerMode.Stopwatch ? (_timer.IsRunning ? 1 : 0) : _timer.Progress;
    public bool IsRunning => _timer.IsRunning;
    public bool IsFinished => _timer.Status == TimerStatus.Finished;
    public bool IsPomodoro => _timer.Mode == TimerMode.Pomodoro;
    public int CompletedFocusSessions => _timer.Data.CompletedFocusSessions;
    public bool AutoStartNextPhase => _timer.Data.AutoStartNextPhase;
    public bool PlaySound => _timer.Data.PlaySound;

    public string StartPauseLabel => _timer.Status switch
    {
        TimerStatus.Running => "Pause",
        TimerStatus.Paused => "Resume",
        TimerStatus.Finished => "Restart",
        _ => "Start"
    };

    public string StatusLabel => _timer.Status switch
    {
        TimerStatus.Running => _timer.Mode == TimerMode.Stopwatch ? "Running" : $"Ends at {_timer.NextDueUtc?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}",
        TimerStatus.Paused => "Paused",
        TimerStatus.Finished => "Time is up",
        _ => "Ready"
    };

    public string ModeLabel => _timer.Mode switch
    {
        TimerMode.Pomodoro => $"Pomodoro {_timer.Data.FocusSeconds / 60} / {_timer.Data.BreakSeconds / 60}",
        TimerMode.Countdown => $"Countdown {TimerElementCore.FormatDuration(TimeSpan.FromSeconds(_timer.Data.CountdownSeconds))}",
        _ => "Stopwatch"
    };

    public string SessionsLabel => IsPomodoro ? $"{CompletedFocusSessions} focus session{(CompletedFocusSessions == 1 ? string.Empty : "s")} done" : string.Empty;

    protected override IElementCore? Core => _timer;

    private ScheduledAlertService? Scheduler => _schedulerOverridden ? _scheduler : _scheduler ??= GetAppService<ScheduledAlertService>();

    /// <summary>Uses another clock and scheduler (tests with a fake clock); reloads the timer from its stored data.</summary>
    public void UseClock(IDateTimeProvider clock, ScheduledAlertService? scheduler = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _scheduler = scheduler;
        _schedulerOverridden = true;
        ReloadTimer();
    }

    /// <summary>Re-reads the clock (called every second by the app's single timer while running).</summary>
    public void RefreshClock()
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StatusLabel));
    }

    protected override void LoadElementData() => ReloadTimer();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_writing)
        {
            ReloadTimer();
        }
    }

    /// <summary>Saves this element's own timer (built with the injected clock) instead of the definition's core.</summary>
    protected override void WriteElementData()
    {
        _writing = true;
        try
        {
            TextContent = _timer.Save();
        }
        finally
        {
            _writing = false;
        }
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        new("timer.startPause", StartPauseLabel, StartPauseCommand);

    protected override string ContentName => "its time and its count of sessions";

    protected override string? ClearNote => IsRunning ? "It runs now and is stopped." : null;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add("timer.startPause", StartPauseLabel, StartPauseCommand, ActionGroups.Element, 0, Everywhere);
        actions.Add("timer.reset", "Reset Timer", ResetCommand, ActionGroups.Element, 10, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette);
        if (IsPomodoro)
        {
            actions.Add("timer.skip", "Skip to Next Phase", SkipCommand, ActionGroups.Element, 20, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette);
        }

        actions.Add(new ActionDescriptor("timer.presets", "Timer Preset")
        {
            Group = ActionGroups.Element,
            Order = 30,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            Children =
            [
                .. Presets.Select(p => new ActionDescriptor($"timer.preset.{p.Key}", p.Label, ApplyPresetCommand, p.Key)),
                new ActionDescriptor("timer.preset.customCountdown", "Custom Countdown…", CustomCountdownCommand),
                new ActionDescriptor("timer.preset.customPomodoro", "Custom Pomodoro…", CustomPomodoroCommand)
            ]
        });
        actions.Add(new ActionDescriptor("timer.autoStart", "Start Next Phase Automatically", ToggleAutoStartCommand)
        {
            Group = ActionGroups.Element,
            Order = 40,
            Placement = ActionPlacement.ContextMenu,
            IsChecked = AutoStartNextPhase,
            ToolTip = "When a Pomodoro phase ends, start the next one right away"
        });
        actions.Add(new ActionDescriptor("timer.sound", "Play Sound When Done", ToggleSoundCommand)
        {
            Group = ActionGroups.Element,
            Order = 50,
            Placement = ActionPlacement.ContextMenu,
            IsChecked = PlaySound
        });
    }

    protected override void OnDisposing()
    {
        _live?.Dispose();
        _live = null;
        base.OnDisposing();
    }

    private async Task ChangeAsync(Action change)
    {
        change();
        NotifyAll();
        await CommitEditsAsync();
        Scheduler?.RequestCheck();
    }

    private async Task CustomCountdownAsync()
    {
        if (Host is null)
        {
            return;
        }

        string? text = await Host.PromptAsync("Custom Countdown", "Minutes (for example 15, or 1:30 for 1 h 30 min):",
            (_timer.Data.CountdownSeconds / 60).ToString(CultureInfo.InvariantCulture));
        if (TryParseMinutes(text, out TimeSpan duration))
        {
            await ChangeAsync(() => _timer.SetCountdown(duration));
        }
    }

    private async Task CustomPomodoroAsync()
    {
        if (Host is null)
        {
            return;
        }

        string? text = await Host.PromptAsync("Custom Pomodoro", "Focus / break minutes (for example 45/15):",
            $"{_timer.Data.FocusSeconds / 60}/{_timer.Data.BreakSeconds / 60}");
        string[] parts = (text ?? string.Empty).Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && TryParseMinutes(parts[0], out TimeSpan focus) && TryParseMinutes(parts[1], out TimeSpan rest))
        {
            await ChangeAsync(() => _timer.SetPomodoro(focus, rest));
        }
        else if (text is not null)
        {
            Notifications.Publish("Custom Pomodoro", "Type the focus and break minutes separated by a slash, for example 45/15.", ToastSeverity.Warning);
        }
    }

    /// <summary>"15" = 15 minutes, "1:30" = 1 hour 30 minutes, "2.5" = 2 min 30 s.</summary>
    public static bool TryParseMinutes(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        string value = text?.Trim() ?? string.Empty;
        if (value.Contains(':'))
        {
            string[] hm = value.Split(':');
            if (hm.Length == 2 && int.TryParse(hm[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
                int.TryParse(hm[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && h >= 0 && m is >= 0 and < 60)
            {
                duration = new TimeSpan(h, m, 0);
            }
        }
        else if (double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes) && double.IsFinite(minutes))
        {
            duration = TimeSpan.FromMinutes(Math.Clamp(minutes, 0, TimerElementCore.MaxDurationSeconds / 60.0));
        }

        return duration > TimeSpan.Zero;
    }

    private void ReloadTimer()
    {
        _timer = TimerElementCore.Load(TextContent, _clock);
        NotifyAll();
    }

    private void UpdateLiveSubscription()
    {
        if (_timer.IsRunning && !IsDisposed)
        {
            _live ??= Scheduler?.SubscribeLive(RefreshClock, LiveTickRate.Second);
        }
        else
        {
            _live?.Dispose();
            _live = null;
        }
    }

    private void NotifyAll()
    {
        UpdateLiveSubscription();
        RefreshClock();
        OnPropertyChanged(nameof(PhaseLabel));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(IsPomodoro));
        OnPropertyChanged(nameof(CompletedFocusSessions));
        OnPropertyChanged(nameof(SessionsLabel));
        OnPropertyChanged(nameof(StartPauseLabel));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(AutoStartNextPhase));
        OnPropertyChanged(nameof(PlaySound));
        (SkipCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }
}

/// <summary>Turns a 0..1 progress into the arc of the timer's progress ring (parameter: the ring diameter).</summary>
public sealed class TimerProgressRingConverter : IValueConverter
{
    public static TimerProgressRingConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double progress = value is double p && double.IsFinite(p) ? Math.Clamp(p, 0, 1) : 0;
        double size = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 100;
        double radius = (size / 2) - 4;
        Point center = new(size / 2, size / 2);
        if (progress <= 0)
        {
            return Geometry.Empty;
        }

        if (progress >= 0.9999)
        {
            return new EllipseGeometry(center, radius, radius);
        }

        double angle = progress * 2 * Math.PI;
        Point start = new(center.X, center.Y - radius);
        Point end = new(center.X + (radius * Math.Sin(angle)), center.Y - (radius * Math.Cos(angle)));
        PathFigure figure = new() { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, isStroked: true));
        PathGeometry geometry = new([figure]);
        geometry.Freeze();
        return geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
