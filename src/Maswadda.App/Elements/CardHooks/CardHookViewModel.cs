using System.Globalization;
using System.Windows.Input;
using Maswadda.App.StagedWriting;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// The "When…" editor of one hook on a card: what happens, what it does, their settings, the sentence that says it, and the switch.
/// A new hook is stored once both are chosen, and is off until the switch is used.
/// </summary>
public sealed class CardHookViewModel : ObservableObject, IDisposable
{
    private readonly CanvasItemViewModel _card;
    private readonly bool _canRun;
    private readonly EventChoices _events;
    private readonly HookChoices _actions;
    private AutomationState _state = new(false, null, [], null, null, false);
    private IReadOnlyList<SentencePart> _whenParts = [];
    private IReadOnlyList<SentencePart> _thenParts = [];
    private IReadOnlyList<SentencePart> _checkParts = [];
    private bool _lacksLine;
    private int _linksRound;
    private int _isQueued;
    private bool _isDisposed;

    public CardHookViewModel(CanvasItemViewModel card, CardHook hook)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(hook);
        _card = card;
        Hook = hook.Ready();
        _canRun = card.HookEngine?.Runners.ContainsKey(card.ItemType) == true;
        _events = new EventChoices(card, "when", () => Hook.When, change => ChooseAsync(h => h with { When = change(h.When) }), OnError);
        _actions = new HookChoices(card, "when", () => Hook.Do, change => ChooseAsync(h => h with { Do = change(h.Do) }), OnError);
        EventPicker = new HookPickerViewModel("Choose what happens", EventRows, null, OnError);
        ActionPicker = new HookPickerViewModel("Choose what it does", ActionRows, null, OnError);
        EventCardPicker = new HookPickerViewModel("Choose the card", EventCardRows, EventCardsAsync, OnError);
        TargetPicker = new HookPickerViewModel("Choose the card", TargetRows, TargetCardsAsync, OnError);
        ToggleSwitchCommand = new AsyncRelayCommand(ToggleAsync, () => CanSwitch, OnError);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync, onError: OnError);
        AllowCommand = new RelayCommand(() => Answer(true), onError: OnError);
        NotNowCommand = new RelayCommand(() => Answer(false), onError: OnError);
        if (card.HookEngine is { } engine)
        {
            engine.Changed += OnEngineChanged;
        }

        Refresh();
        LinksReading = ReadLinksAsync();
    }

    /// <summary>Asks the window to close.</summary>
    public event Action? CloseRequested;

    public CardHook Hook { get; private set; }

    public HookPickerViewModel EventPicker { get; }

    public HookPickerViewModel ActionPicker { get; }

    /// <summary>Which card the event is about; hidden when there is nothing to choose.</summary>
    public HookPickerViewModel EventCardPicker { get; }

    /// <summary>Which card the action works on; hidden for one that needs none.</summary>
    public HookPickerViewModel TargetPicker { get; }

    public ICommand ToggleSwitchCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand AllowCommand { get; }

    public ICommand NotNowCommand { get; }

    /// <summary>Looking for the linked card, for tests.</summary>
    public Task LinksReading { get; private set; }

    /// <summary>What it is on: the card, or the task.</summary>
    public string On => Hook.Row ?? _card.Title;

    /// <summary>The settings of the event.</summary>
    public IReadOnlyList<SentencePart> WhenParts
    {
        get => _whenParts;
        private set => SetProperty(ref _whenParts, value);
    }

    /// <summary>The settings of the action.</summary>
    public IReadOnlyList<SentencePart> ThenParts
    {
        get => _thenParts;
        private set => SetProperty(ref _thenParts, value);
    }

    /// <summary>One word that opens the checks: every time, only if, or later.</summary>
    public IReadOnlyList<SentencePart> CheckParts
    {
        get => _checkParts;
        private set => SetProperty(ref _checkParts, value);
    }

    /// <summary>All of it in words; empty until both are chosen.</summary>
    public string Sentence => Hook.IsChosen ? _card.SentenceOf(Hook) : string.Empty;

    public bool IsChosen => Hook.IsChosen;

    public bool IsStored => _card.Hooks.Any(h => h.Id == Hook.Id);

    public bool IsOn => _state.IsOn;

    public bool CanSwitch => _card.CanHaveHooks && Hook.IsChosen && (IsOn || Hook.Missing is null);

    public string SwitchToolTip => IsOn ? "On. Click to switch it off" : "Off. Click to switch it on";

    public HookQuestion? Question => _state.Question;

    public bool IsAsking => Question is not null;

    public IReadOnlyList<HappenedLine> Lines { get; private set; } = [];

    /// <summary>One quiet line: what is missing, or how the end of an agent is known; empty when all is said.</summary>
    public string Note =>
        Hook.Missing is { } missing ? missing
        : IsGone(Hook.About, Hook.AboutCard) || IsGone(Hook.ActOn, Hook.ActOnCard) ? "The chosen card is not on this pad any more. Choose another one."
        : _state.Problem is { } problem ? problem
        : _lacksLine ? HookChoices.LineHint(Hook.Do.Action, _card.HookEngine)
        : !IsOn && _state.OffReason is { } reason ? reason
        : Hook.Do.Action == HookAction.CreateIssue ? "The Repository card must allow changes, in its right-click menu. You are asked before each issue."
        : Hook is { UsesModel: true, About: HookPlace.Pad } && Hook.When.Kind != EventKind.TimerEnds && Hook.When.Kind != EventKind.ReminderDue ? "What happens to private cards is left out: nothing of them goes to a model."
        : Hook.When.Kind == EventKind.AgentFinished ? TerminalAgentEnds.Note
        : string.Empty;

    /// <summary>A new hook for the card or one task of it, with nothing chosen; null where none can be.</summary>
    public static CardHook? New(CanvasItemViewModel card, string? row)
    {
        ArgumentNullException.ThrowIfNull(card);
        return CardHookOffers.CanHave(card.ItemType, row is not null) ? new CardHook { Row = row } : null;
    }

    public void Dispose()
    {
        _isDisposed = true;
        foreach (HookPickerViewModel picker in new[] { EventPicker, ActionPicker, EventCardPicker, TargetPicker })
        {
            picker.Dispose();
        }

        if (_card.HookEngine is { } engine)
        {
            engine.Changed -= OnEngineChanged;
        }
    }

    // ---------------------------------------------------------------- what can be chosen

    private bool IsRow => Hook.Row is not null;

    private IReadOnlyList<PickRow> EventRows()
    {
        List<PickRow> rows = [];
        foreach (IGrouping<string, HookEventOffer> group in CardHookOffers.Events(_card.ItemType, IsRow).Where(o => _card.HookEngine?.CanNotice(o.Kind) != false).GroupBy(o => o.Group))
        {
            rows.Add(PickRow.Heading(group.Key));
            rows.AddRange(group.Select(o => new PickRow($"{o.Kind}.{o.About}".ToLowerInvariant(), EventText(o), () => ChooseEventAsync(o))
            {
                IsChosen = Hook.When.Kind == o.Kind && (Hook.About == o.About || (Hook.About == HookPlace.Picked && o.About == HookPlace.Pad)),
                ToolTip = o.About == HookPlace.Own && CardHookOffers.IsAboutCards(o.Kind) && o.Kind != EventKind.AgentFinished ? null : EventChoices.ToolTipOf(o.Kind)
            }));
        }

        return rows;
    }

    private string EventText(HookEventOffer offer) => HookElementCore.Capital(offer.Kind is EventKind.AtTime or EventKind.Every
        ? EventChoices.MenuWords(offer.Kind)
        : new CardHook { When = new EventElementData { Kind = offer.Kind }, About = offer.About, Row = Hook.Row }.EventWords(_card.ItemType));

    private IReadOnlyList<PickRow> ActionRows()
    {
        List<PickRow> rows = [.. CardHookOffers.Actions(_card.ItemType, IsRow, Hook.When.Kind).Where(a => !HookElementCore.UsesModel(a)).Select(Row)];
        List<PickRow> model = [.. CardHookOffers.Actions(_card.ItemType, IsRow, Hook.When.Kind).Where(a => HookElementCore.UsesModel(a) && !IsAboutPrivate())
            .Select(a => Row(a) with { IsEnabled = _actions.IsAiOn, ToolTip = _actions.AiToolTip })];
        return model.Count == 0 ? rows : [.. rows, PickRow.Heading("With Your Model"), .. model];

        PickRow Row(HookAction action) => new($"{action}".ToLowerInvariant(), HookElementCore.Capital(With(Hook, action).ActionWords(_card.ItemType)), () => ChooseActionAsync(action))
        {
            IsChosen = Hook.Do.Action == action,
            ToolTip = action switch
            {
                HookAction.Run => "It asks before the first run and shows what will happen",
                HookAction.CreateIssue => "It asks before each one. The Repository card must allow changes. On Azure DevOps it is a work item",
                HookAction.TickWorked => "Only tasks that were given to the agent and are still the same, and only when it finished well",
                _ => null
            }
        };
    }

    /// <summary>The hook with this action where it most likely belongs: here, or on the linked card.</summary>
    private CardHook With(CardHook hook, HookAction action)
    {
        IReadOnlyList<HookPlace> places = CardHookOffers.Places(action, _card.ItemType, IsRow, _canRun);
        return hook with { Do = hook.Do with { Action = action }, ActOn = places.Count == 0 ? HookPlace.Own : places[0], ActOnCard = null, ActionIsOnLinked = false };
    }

    private IReadOnlyList<PickRow> EventCardRows() =>
    [
        new PickRow("any", HookElementCore.Capital(AnyWords()), () => ChooseAsync(h => h with { About = HookPlace.Pad, AboutCard = null })) { IsChosen = Hook.About == HookPlace.Pad }
    ];

    private string AnyWords() => Hook.When.Kind switch
    {
        EventKind.AgentFinished => "with any card of this pad",
        EventKind.TimerEnds => "any timer of this pad",
        EventKind.ReminderDue => "any reminder of this pad",
        EventKind.ListDone => "any other list",
        EventKind.PhaseStarted or EventKind.PhaseFinished => "any other Phases card",
        _ => "any other card"
    };

    private IReadOnlyList<PickRow> TargetRows() =>
    [
        .. CardHookOffers.Places(Hook.Do.Action, _card.ItemType, IsRow, _canRun).Where(p => p != HookPlace.Picked).Select(p => new PickRow(
            $"{p}".ToLowerInvariant(), HookElementCore.Capital((Hook with { ActOn = p }).TargetWords(_card.ItemType)), () => ChooseAsync(h => h with { ActOn = p, ActOnCard = null, ActionIsOnLinked = false }))
        {
            IsChosen = Hook.ActOn == p,
            ToolTip = p == HookPlace.Linked ? "The first card that a line from this card leads to and that fits" : null
        })
    ];

    private Task<IReadOnlyList<PickRow>> EventCardsAsync(CancellationToken ct)
    {
        (EventKind kind, bool usesModel) = (Hook.When.Kind, Hook.UsesModel);
        return CardRowsAsync(c => CardHookOffers.CanBeAbout(kind, c.ItemType, usesModel), Hook.AboutCard, id => ChooseAsync(h => h with { About = HookPlace.Picked, AboutCard = id }), ct);
    }

    private Task<IReadOnlyList<PickRow>> TargetCardsAsync(CancellationToken ct)
    {
        HookAction action = Hook.Do.Action;
        IReadOnlyDictionary<CanvasItemType, ICardRunner> runners = _card.HookEngine?.Runners ?? new Dictionary<CanvasItemType, ICardRunner>();
        return CardRowsAsync(c => HookActions.Fits(action, c, runners), Hook.ActOnCard, id => ChooseAsync(h => h with { ActOn = HookPlace.Picked, ActOnCard = id, ActionIsOnLinked = false }), ct);
    }

    private async Task<IReadOnlyList<PickRow>> CardRowsAsync(Func<CanvasItem, bool> fits, Guid? chosen, Func<Guid, Task> choose, CancellationToken ct)
    {
        Guid own = _card.Id;
        IReadOnlyList<CanvasItem> cards = _card.HookEngine is { } engine ? await engine.CardsAsync(_card.BoardId, c => c.Id != own && fits(c), ct).ConfigureAwait(false) : [];
        return cards.Count == 0 ? [] :
        [
            PickRow.Heading("Cards on This Pad"),
            .. cards.Select(c => new PickRow($"{c.Id:N}", c.Title, () => choose(c.Id)) { IsChosen = c.Id == chosen, Detail = ElementRegistry.Default.Get(c.ItemType).DisplayName })
        ];
    }

    // ---------------------------------------------------------------- choosing

    private async Task ChooseEventAsync(HookEventOffer offer)
    {
        EventElementData when = _events.Chosen(offer.Kind);
        CardHook next = Hook with { When = when, About = offer.About, AboutCard = null };
        bool asksAService = EventElementCore.IsRepository(offer.Kind) && !EventElementCore.IsRepository(Hook.When.Kind);
        bool ticksMore = next.Do.Action == HookAction.TickWorked && CardHookOffers.WhyNot(HookAction.TickWorked, _card.ItemType, offer.Kind) is not null;
        if (ticksMore)
        {
            // Without an agent there are no tasks it worked on: the task itself, or all of the list.
            next = next with { Do = next.Do with { Action = next.ActsOnRow is not null ? HookAction.Tick : HookAction.TickAll } };
        }

        if ((asksAService || ticksMore) && IsOn)
        {
            _card.HookEngine?.SwitchOff(Hook.KeyOn(_card.Id)); // only the user's own click starts asking a service, or something that does more than before
        }

        await ChooseAsync(_ => next);
    }

    private Task ChooseActionAsync(HookAction action) => ChooseAsync(h => h.Do.Action == action ? h : With(h, action));

    private async Task ChooseAsync(Func<CardHook, CardHook> change)
    {
        Hook = change(Hook).Ready();
        Refresh(isEdited: true);
        if (Hook.IsChosen)
        {
            await _card.SaveHookAsync(Hook);
            Refresh();
        }

        await (LinksReading = ReadLinksAsync());
    }

    private async Task ToggleAsync()
    {
        await _card.SwitchHookAsync(Hook, !IsOn);
        Refresh();
    }

    private async Task RemoveAsync()
    {
        if (IsStored)
        {
            await _card.RemoveHookAsync(Hook);
        }

        CloseRequested?.Invoke();
    }

    private void Answer(bool allow)
    {
        if (Question is { } question)
        {
            _card.HookEngine?.Answer(Hook.KeyOn(_card.Id), question.Fingerprint, allow);
            Refresh();
        }
    }

    private void Refresh() => Refresh(isEdited: false);

    /// <param name="isEdited">The user's change is not stored yet.</param>
    private void Refresh(bool isEdited)
    {
        if (_isDisposed)
        {
            return;
        }

        // Undo, an agent or another editor may have changed it, or taken it away.
        if (!isEdited && _card.Hooks.FirstOrDefault(h => h.Id == Hook.Id) is { } stored)
        {
            Hook = stored;
        }

        _state = _card.StateOf(Hook) ?? _state with { IsOn = false };
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Lines = [.. _state.History.Take(5).Select(h => new HappenedLine(h.Text, AutomationCardViewModel<EventElementCore>.Ago(now - h.At, h.At), h.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), h.Kind))];
        ShowChoices();
        foreach (string name in new[] { nameof(Sentence), nameof(IsChosen), nameof(IsStored), nameof(IsOn), nameof(CanSwitch), nameof(SwitchToolTip), nameof(Question), nameof(IsAsking), nameof(Lines), nameof(Note) })
        {
            OnPropertyChanged(name);
        }

        (ToggleSwitchCommand as INotifyCanExecute)?.NotifyCanExecuteChanged();
    }

    private void ShowChoices()
    {
        HookAction action = Hook.Do.Action;
        bool isEvent = Hook.When.Kind != EventKind.None, isAction = action != HookAction.None;
        Func<Guid, string?> name = _card.TitleOnPad;
        EventPicker.Show(!isEvent ? null : EventText(new HookEventOffer(string.Empty, Hook.When.Kind, Hook.About == HookPlace.Picked ? HookPlace.Pad : Hook.About)));
        ActionPicker.Show(isAction ? ShortWords(action) : null); // where it works is the next choice
        EventCardPicker.Show(
            HookElementCore.Capital(Hook.About == HookPlace.Picked ? $"“{name(Hook.AboutCard ?? Guid.Empty) ?? "…"}”" : AnyWords()),
            Hook.When.Kind != EventKind.CardAdded && Hook.About is HookPlace.Pad or HookPlace.Picked);
        bool isLinked = Hook.ActionIsOnLinked || Hook.ActOn == HookPlace.Linked;
        TargetPicker.Show(HookElementCore.Capital(isLinked ? "the linked card" : Hook.TargetWords(_card.ItemType, name)), HookElementCore.NeedsTarget(action));
        WhenParts = _events.Parts();
        ThenParts = action == HookAction.Colour ? [_actions.ColourPart()] : HookElementCore.TakesMessage(action) ? [new("with"), _actions.MessagePart()] : [];
        CheckParts = Hook.IsChosen ? [_actions.CheckPart(CardHookOffers.WhyNot(HookCheck.Ask, _card.ItemType) is not null || IsAboutPrivate())] : [];
    }

    private static string ShortWords(HookAction action) => action switch
    {
        HookAction.AddLine => "Add a line",
        HookAction.TickAll => "Tick all tasks",
        HookAction.UntickAll => "Untick all tasks",
        HookAction.TickWorked => "Tick what the agent worked on",
        HookAction.Move => "Bring here",
        HookAction.CreateIssue => "Create an issue",
        HookAction.Summarize => "Summarize it",
        HookAction.Translate => "Translate it",
        HookAction.Tag => "Write tags for it",
        _ => HookElementCore.Capital(HookElementCore.Words(action))
    };

    private bool IsAboutPrivate() =>
        Hook is { About: HookPlace.Picked, AboutCard: { } about } && (_card.Host as BoardViewModel)?.Items.FirstOrDefault(i => i.Id == about) is { } card && PrivateCards.Has(card.ItemType);

    private bool IsGone(HookPlace place, Guid? card) => place == HookPlace.Picked && (card is not { } id || _card.TitleOnPad(id) is null);

    /// <summary>Only a hook that works on the linked card needs a line.</summary>
    private async Task ReadLinksAsync()
    {
        int round = ++_linksRound;
        bool lacks = false;
        if ((Hook.ActionIsOnLinked || Hook.ActOn == HookPlace.Linked) && _card.HookEngine is { } engine)
        {
            (Guid pad, Guid card, Guid key, HookAction action) = (_card.BoardId, _card.Id, Hook.KeyOn(_card.Id), Hook.Do.Action);
            lacks = (await Task.Run(() => engine.LinksAsync(pad, card, action, default, key))).Target is null;
        }

        if (round == _linksRound && !_isDisposed && lacks != _lacksLine)
        {
            _lacksLine = lacks;
            OnPropertyChanged(nameof(Note));
        }
    }

    private void OnEngineChanged(Guid key)
    {
        if (key == Hook.KeyOn(_card.Id) && Interlocked.Exchange(ref _isQueued, 1) == 0)
        {
            _ = _card.OnWindowAsync(() =>
            {
                Interlocked.Exchange(ref _isQueued, 0);
                Refresh();
            });
        }
    }

    private void OnError(Exception ex) => _card.ReportHookProblem(ex);
}
