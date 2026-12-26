using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Elements;

/// <summary>A piece of the card's sentence: plain words, or words that open their choices.</summary>
public sealed record SentencePart(string Text, IReadOnlyList<ActionDescriptor>? Choices = null)
{
    public bool IsChoice => Choices is not null;
}

/// <summary>One line of the short history.</summary>
public sealed record HappenedLine(string Text, string When, string Moment, HappenedKind Kind);

/// <summary>What the Event and the Hook card share: the sentence, the switch, the last lines of the history.</summary>
public abstract class AutomationCardViewModel<TCore> : CoreElementViewModel<TCore>
    where TCore : class, IPersistedElementCore
{
    private static readonly TimeSpan RefreshPause = TimeSpan.FromMilliseconds(400);

    private readonly IDateTimeProvider _clock;
    private AutomationState _state = new(false, null, [], null, null, false);
    private IReadOnlyList<SentencePart> _sentence = [];
    private IReadOnlyList<HappenedLine> _lines = [];
    private IDisposable? _minutes;
    private string? _sentenceOf;
    private string? _savingText;
    private bool _couldSwitch;
    private bool _showsHistory;
    private int _isQueued;
    private long _refreshedAt;

    protected AutomationCardViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Engine = GetAppService<AutomationEngine>();
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        ToggleSwitchCommand = new AsyncRelayCommand(ToggleSwitchAsync, () => CanSwitch, OnError);
        ToggleHistoryCommand = new RelayCommand(() => ShowsHistory = !ShowsHistory, onError: OnError);
        if (Engine is not null)
        {
            Engine.Changed += OnEngineChanged;
        }
    }

    public ICommand ToggleSwitchCommand { get; }

    public ICommand ToggleHistoryCommand { get; }

    /// <summary>The words of the card; empty until something is chosen.</summary>
    public IReadOnlyList<SentencePart> Sentence
    {
        get => _sentence;
        private set => SetProperty(ref _sentence, value);
    }

    /// <summary>The choices behind the hint of an empty card.</summary>
    public abstract IReadOnlyList<ActionDescriptor> FirstChoices { get; }

    public abstract bool IsChosen { get; }

    public bool IsOn => _state.IsOn && !IsGuest;

    /// <summary>A guest can neither switch on nor run anything on the owner's computer.</summary>
    public bool CanSwitch => Engine is not null && IsChosen && !IsGuest;

    public string SwitchToolTip => IsGuest ? "Only the owner of the pad can switch this on" : IsOn ? "On. Click to switch it off" : "Off. Click to switch it on";

    public IReadOnlyList<HappenedLine> Lines
    {
        get => _lines;
        private set
        {
            if (SetProperty(ref _lines, value))
            {
                OnPropertyChanged(nameof(Last));
                OnPropertyChanged(nameof(Earlier));
                OnPropertyChanged(nameof(HasLast));
            }
        }
    }

    public HappenedLine? Last => Lines.Count > 0 ? Lines[0] : null;

    public IReadOnlyList<HappenedLine> Earlier => [.. Lines.Skip(1)];

    /// <summary>The last line shows only while nothing more important is to be said.</summary>
    public bool HasLast => Last is not null && Note.Length == 0;

    public bool ShowsHistory
    {
        get => _showsHistory;
        set => SetProperty(ref _showsHistory, value);
    }

    /// <summary>One quiet line under the sentence: what is missing or wrong; empty when all is well.</summary>
    public abstract string Note { get; }

    protected AutomationEngine? Engine { get; }

    protected AutomationState State => _state;

    /// <summary>The text of the card, also while a change of the user is still being saved.</summary>
    private string? Text => _savingText ?? Model.TextContent;

    protected bool IsGuest => (Host as BoardViewModel)?.IsGuestPad == true;

    protected abstract IReadOnlyList<SentencePart> CreateSentence();

    /// <summary>The card says how long ago something was, so it follows the clock.</summary>
    protected virtual bool SaysWhen => _state.History.Count > 0;

    /// <summary>Called about once a minute while <see cref="SaysWhen"/>, and after each refresh.</summary>
    protected virtual void OnMinute()
    {
    }

    /// <summary>How long ago, in the words of the history.</summary>
    protected string AgoOf(DateTimeOffset at) => Ago(_clock.UtcNow - at, at);

    /// <summary>Called when the engine has something new about this card, on the thread of the window.</summary>
    protected virtual void OnStateChanged(AutomationState before)
    {
    }

    /// <summary>
    /// Saves a change the user made in the card. A switched-on card stays on; <paramref name="switchOn"/> also switches on.
    /// </summary>
    protected async Task ChooseAsync(Action<TCore> change, bool switchOn = false)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (IsGuest)
        {
            return;
        }

        string? before = Text;
        change(ElementCore);
        string after = ElementCore.Save();
        Engine?.ExpectEdit(Id, BoardId, before, after);
        _savingText = after;
        RefreshAll();
        try
        {
            await PersistAsync();
        }
        finally
        {
            if (ReferenceEquals(_savingText, after))
            {
                _savingText = null;
            }
        }

        if (Engine is null)
        {
            return;
        }

        if (switchOn && !IsOn)
        {
            await Engine.SwitchOnAsync(Model);
        }
        else
        {
            Engine.Edited(Model);
        }

        RefreshAll();
    }

    protected ActionDescriptor Choice(string id, string label, Func<Task> choose, bool? isChecked = null, string? toolTip = null, bool isEnabled = true) =>
        new($"{Definition.Type}.{id}".ToLowerInvariant(), label, new AsyncRelayCommand(choose, onError: OnError)) { IsChecked = isChecked, ToolTip = toolTip, IsEnabled = isEnabled };

    protected void OnError(Exception ex) => Notifications.ReportCrash(Definition.DisplayName, ex);

    protected override void OnCoreReloaded() => RefreshAll();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor($"{Definition.Type}.switch".ToLowerInvariant(), IsOn ? "Switch Off" : "Switch On", ToggleSwitchCommand)
        {
            Group = ActionGroups.Element,
            Placement = ActionPlacement.MenuAndPalette,
            IsEnabled = CanSwitch,
            ToolTip = SwitchToolTip
        });
    }

    protected override void OnDisposing()
    {
        if (Engine is not null)
        {
            Engine.Changed -= OnEngineChanged;
        }

        _minutes?.Dispose();
        base.OnDisposing();
    }

    /// <summary>Everything the card shows, from what is in memory: nothing here waits.</summary>
    protected void RefreshAll()
    {
        if (IsDisposed)
        {
            return;
        }

        AutomationState before = _state;
        _state = Engine?.StateOf(Id, BoardId, Text) ?? before;
        IReadOnlyList<SentencePart> sentence = IsChosen ? CreateSentence() : [];
        if (_sentenceOf != Text || !sentence.Select(p => p.Text).SequenceEqual(Sentence.Select(p => p.Text)))
        {
            (_sentenceOf, Sentence) = (Text, sentence); // an event changes only the lines below it
            OnPropertyChanged(nameof(FirstChoices));
            OnPropertyChanged(nameof(IsChosen));
        }

        RefreshLines();
        OnStateChanged(before);
        if (before.IsOn != _state.IsOn || CanSwitch != _couldSwitch)
        {
            _couldSwitch = CanSwitch;
            OnPropertyChanged(nameof(IsOn));
            OnPropertyChanged(nameof(CanSwitch));
            OnPropertyChanged(nameof(SwitchToolTip));
            (ToggleSwitchCommand as INotifyCanExecute)?.NotifyCanExecuteChanged();
        }

        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasLast));
    }

    private void RefreshLines()
    {
        DateTimeOffset now = _clock.UtcNow;
        List<HappenedLine> lines = [.. _state.History.Select(h => new HappenedLine(h.Text, Ago(now - h.At, h.At), h.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), h.Kind))];
        if (!lines.SequenceEqual(Lines))
        {
            Lines = lines;
        }

        // "2 min ago" needs a minute hand, but only on a card that says it.
        OnMinute();
        if (SaysWhen)
        {
            _minutes ??= GetAppService<ScheduledAlertService>()?.SubscribeLive(RefreshLines, LiveTickRate.Minute);
        }
    }

    internal static string Ago(TimeSpan passed, DateTimeOffset at) => passed switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalMinutes: < 60 } => $"{(int)passed.TotalMinutes} min ago",
        { TotalHours: < 24 } => $"{(int)passed.TotalHours} h ago",
        _ => at.LocalDateTime.ToString("d MMM", CultureInfo.CurrentCulture)
    };

    private async Task ToggleSwitchAsync()
    {
        if (Engine is null || !CanSwitch)
        {
            return;
        }

        if (IsOn)
        {
            Engine.SwitchOff(Id);
        }
        else
        {
            await Engine.SwitchOnAsync(Model);
        }

        RefreshAll();
    }

    /// <summary>Many events in a row are one refresh, and typing and clicking go before it: a hundred cards may light up at once.</summary>
    private void OnEngineChanged(Guid cardId)
    {
        if (cardId == Id && Interlocked.Exchange(ref _isQueued, 1) == 0)
        {
            _ = Task.Run(RefreshSoonAsync);
        }
    }

    private async Task RefreshSoonAsync()
    {
        TimeSpan rest = RefreshPause - Stopwatch.GetElapsedTime(Interlocked.Read(ref _refreshedAt));
        if (rest > TimeSpan.Zero)
        {
            await Task.Delay(rest).ConfigureAwait(false);
        }

        await DeliveryBus.RunOnUiAsync(() =>
        {
            if (Dispatcher.FromThread(Thread.CurrentThread) is { } window)
            {
                _ = window.InvokeAsync(Refresh, DispatcherPriority.Background);
            }
            else
            {
                Refresh();
            }
        }).ConfigureAwait(false);

        void Refresh()
        {
            Interlocked.Exchange(ref _refreshedAt, Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _isQueued, 0);
            RefreshAll();
        }
    }
}
