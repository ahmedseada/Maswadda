using System.Globalization;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.StagedWriting;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// The "When…" editor of one hook on a card: a sentence whose words open their choices, and a switch. A new hook is stored with
/// the first choice or with the switch, and is off until the switch is used.
/// </summary>
public sealed class CardHookViewModel : ObservableObject, IDisposable
{
    private static readonly (string Name, string Hex)[] Colours =
        [("Green", "#DCFCE7"), ("Yellow", "#FEF3C7"), ("Blue", "#DBEAFE"), ("Pink", "#FCE7F3"), ("Dark", "#1E293B")];

    private static readonly int[] MinuteChoices = [5, 10, 15, 30, 60, 120, 240, 1440];

    private readonly CanvasItemViewModel _card;
    private readonly bool _canRun;
    private AutomationState _state = new(false, null, [], null, null, false);
    private IReadOnlyList<SentencePart> _when = [];
    private IReadOnlyList<SentencePart> _then = [];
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
        _canRun = CanRun(card);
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

    public ICommand ToggleSwitchCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand AllowCommand { get; }

    public ICommand NotNowCommand { get; }

    /// <summary>Looking for the linked card, for tests.</summary>
    public Task LinksReading { get; private set; }

    /// <summary>What it is on: the card, or the task.</summary>
    public string On => Hook.Row ?? _card.Title;

    public IReadOnlyList<SentencePart> When
    {
        get => _when;
        private set => SetProperty(ref _when, value);
    }

    public IReadOnlyList<SentencePart> Then
    {
        get => _then;
        private set => SetProperty(ref _then, value);
    }

    public bool IsStored => _card.Hooks.Any(h => h.Id == Hook.Id);

    public bool IsOn => _state.IsOn;

    public bool CanSwitch => _card.CanHaveHooks;

    public string SwitchToolTip => IsOn ? "On. Click to switch it off" : "Off. Click to switch it on";

    public HookQuestion? Question => _state.Question;

    public bool IsAsking => Question is not null;

    public IReadOnlyList<HappenedLine> Lines { get; private set; } = [];

    /// <summary>One quiet line: what is missing, or how the end of an agent is known; empty when all is said.</summary>
    public string Note =>
        _state.Problem is { } problem ? problem
        : _lacksLine ? $"Draw a line from this card to a card that runs: {RunnableNames()}."
        : !IsOn && _state.OffReason is { } reason ? reason
        : Hook.When.Kind == EventKind.AgentFinished ? TerminalAgentEnds.Note
        : string.Empty;

    public static CardHook? Suggest(CanvasItemViewModel card, string? row)
    {
        ArgumentNullException.ThrowIfNull(card);
        return CardHook.Suggest(card.ItemType, row, CanRun(card));
    }

    public void Dispose()
    {
        _isDisposed = true;
        if (_card.HookEngine is { } engine)
        {
            engine.Changed -= OnEngineChanged;
        }
    }

    private static bool CanRun(CanvasItemViewModel card) => card.HookEngine?.Runners.ContainsKey(card.ItemType) == true;

    private string RunnableNames() => string.Join(", ", (_card.HookEngine?.Runners.Keys ?? []).Select(t => ElementRegistry.Default.Get(t).DisplayName).Order());

    private async Task ChooseAsync(Func<CardHook, CardHook> change)
    {
        CardHook next = change(Hook);
        IReadOnlyList<HookAction> actions = CardHook.Actions(_card.ItemType, next.Row is not null, next.When.Kind);
        if (!actions.Contains(next.Do.Action))
        {
            next = next with { Do = next.Do with { Action = actions[0] } }; // the tasks of an agent, for an event without one
        }

        Hook = (next with { ActionIsOnLinked = next.Do.Action == HookAction.Run && !_canRun }).Ready();
        Refresh();
        await _card.SaveHookAsync(Hook);
        Refresh();
        await (LinksReading = ReadLinksAsync());
    }

    private Task SetWhenAsync(Func<EventElementData, EventElementData> change) => ChooseAsync(h => h with { When = change(h.When) });

    private Task SetDoAsync(Func<HookElementData, HookElementData> change) => ChooseAsync(h => h with { Do = change(h.Do) });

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

    private void Refresh()
    {
        if (_isDisposed)
        {
            return;
        }

        // Undo, an agent or another editor may have changed it, or taken it away.
        if (_card.Hooks.FirstOrDefault(h => h.Id == Hook.Id) is { } stored)
        {
            Hook = stored;
        }

        _state = _card.StateOf(Hook) ?? _state with { IsOn = false };
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Lines = [.. _state.History.Take(5).Select(h => new HappenedLine(h.Text, AutomationCardViewModel<EventElementCore>.Ago(now - h.At, h.At), h.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), h.Kind))];
        When = WhenParts();
        Then = ThenParts();
        foreach (string name in new[] { nameof(IsStored), nameof(IsOn), nameof(SwitchToolTip), nameof(Question), nameof(IsAsking), nameof(Lines), nameof(Note) })
        {
            OnPropertyChanged(name);
        }
    }

    private List<SentencePart> WhenParts()
    {
        EventElementData when = Hook.When;
        bool isRow = Hook.Row is not null;
        List<SentencePart> parts =
        [
            new("When"),
            new(Hook.EventWords, [.. CardHook.Events(_card.ItemType, isRow, _canRun).Where(k => _card.HookEngine?.CanNotice(k) != false)
                .Select(k => Choice($"event.{k}", MenuWords(k, isRow), () => SetWhenAsync(w => w with { Kind = k }), when.Kind == k))])
        ];
        if (when.Kind == EventKind.AgentFinished)
        {
            parts.Add(new(Hook.Detail, [.. Enum.GetValues<AgentEnds>().Select(e => Choice($"end.{e}", HookElementCore.Capital(EventElementCore.Words(e)), () => SetWhenAsync(w => w with { AgentEnd = e }), when.AgentEnd == e))]));
        }
        else if (when.Kind == EventKind.Every)
        {
            parts.Add(new(Hook.Detail, [.. MinuteChoices.Select(m => Choice($"every.{m}", EventElementCore.Span(m), () => SetWhenAsync(w => w with { Minutes = m }), when.Minutes == m))]));
        }
        else if (when.Kind == EventKind.AtTime)
        {
            parts.Add(new(Hook.Detail,
            [
                .. new[] { 7, 8, 9, 12, 15, 17, 20 }.Select(h => Choice($"at.{h}", $"{h:00}:00", () => SetWhenAsync(w => w with { At = new TimeOnly(h, 0) }), when.At == new TimeOnly(h, 0))),
                Choice("at.own", "Other…", AskTimeAsync)
            ]));
        }

        return parts;
    }

    private List<SentencePart> ThenParts()
    {
        bool isRow = Hook.Row is not null;
        List<SentencePart> parts =
        [
            new(CardHook.Words(Hook.Do.Action, isRow, Hook.ActionIsOnLinked), [.. CardHook.Actions(_card.ItemType, isRow, Hook.When.Kind)
                .Select(a => Choice($"do.{a}", HookElementCore.Capital(CardHook.Words(a, isRow, !_canRun)), () => SetDoAsync(d => d with { Action = a }), Hook.Do.Action == a,
                    a == HookAction.Run ? "It asks before the first run and shows what will happen" : null))])
        ];
        if (Hook.Do.Action == HookAction.Colour)
        {
            string name = Colours.FirstOrDefault(c => c.Hex.Equals(Hook.Do.Colour, StringComparison.OrdinalIgnoreCase)).Name?.ToLowerInvariant() ?? Hook.Do.Colour;
            parts.Add(new(name, [.. Colours.Select(c => Choice($"colour.{c.Name}", c.Name, () => SetDoAsync(d => d with { Colour = c.Hex }), c.Hex.Equals(Hook.Do.Colour, StringComparison.OrdinalIgnoreCase)))]));
        }

        return parts;
    }

    private static string MenuWords(EventKind kind, bool isRow) => kind switch
    {
        EventKind.AtTime => "At a time of day",
        EventKind.Every => "Every few minutes or hours",
        _ => HookElementCore.Capital(CardHook.Words(kind, isRow))
    };

    private async Task AskTimeAsync()
    {
        if (_card.Host is not null && await _card.Host.PromptAsync("At", "Which time of day? For example 14:30", Hook.Detail) is { } typed
            && (TimeOnly.TryParse(typed, CultureInfo.CurrentCulture, out TimeOnly at) || TimeOnly.TryParse(typed, CultureInfo.InvariantCulture, out at)))
        {
            await SetWhenAsync(w => w with { At = at });
        }
    }

    private ActionDescriptor Choice(string id, string label, Func<Task> choose, bool? isChecked = null, string? toolTip = null) =>
        new($"when.{id}".ToLowerInvariant(), label, new AsyncRelayCommand(choose, onError: OnError)) { IsChecked = isChecked, ToolTip = toolTip };

    /// <summary>Only a hook that runs another card needs a line.</summary>
    private async Task ReadLinksAsync()
    {
        int round = ++_linksRound;
        bool lacks = false;
        if (Hook.ActionIsOnLinked && _card.HookEngine is { } engine)
        {
            (Guid pad, Guid card, Guid key) = (_card.BoardId, _card.Id, Hook.KeyOn(_card.Id));
            lacks = (await Task.Run(() => engine.LinksAsync(pad, card, HookAction.Run, default, key))).Target is null;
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
