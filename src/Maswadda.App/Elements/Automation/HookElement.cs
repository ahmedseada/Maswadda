using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Hook: does one thing when an event reaches it. Event → Hook → the card it works on, by the lines of the pad.</summary>
public sealed class HookElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Hook;
    public override string DisplayName => "Hook";
    public override IReadOnlyList<string> OtherNames => ["action", "automation", "rule", "then", "do", "خطاف", "إجراء", "أتمتة"];
    public override string Description => "Does one thing when a linked Event sees something: a notification, a line in a card, a summary, running a card, or a new issue in a repository";
    public override string BadgeText => "HOOK";
    public override string BadgeColor => "#6D28D9";
    public override string IconKey => "IconElementHook";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 46;
    public override Size DefaultSize => new(320, 124);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => null; // in AutomationCards.xaml, with the Event card

    public override IPersistedElementCore? LoadCore(string? storedText) => HookElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new HookElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new HookElementViewModel(this, model, services);
}

public sealed class HookElementViewModel : AutomationCardViewModel<HookElementCore>
{
    private readonly HookChoices _choices;
    private readonly ICanvasChangeHistory? _history;
    private HookLinks? _links;
    private int _linksRound;
    private RepositoryElementViewModel? _repository;

    public HookElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AllowCommand = new RelayCommand(() => Answer(true), onError: OnError);
        NotNowCommand = new RelayCommand(() => Answer(false), onError: OnError);
        _choices = new HookChoices(this, "hook", () => ElementCore.Data, SetAsync, OnError);
        _history = GetAppService<ICanvasChangeHistory>();
        if (_history is not null)
        {
            _history.Changed += OnPadChanged;
        }
    }

    public ICommand AllowCommand { get; }

    public ICommand NotNowCommand { get; }

    public override bool IsChosen => ElementCore.IsChosen;

    public override IReadOnlyList<ActionDescriptor> FirstChoices => ActionChoices();

    /// <summary>What it asks before it runs a card; null when it asks nothing.</summary>
    public HookQuestion? Question => IsGuest ? null : State.Question;

    public bool IsAsking => Question is not null;

    public bool IsWorking => State.IsWorking;

    public override string Note
    {
        get
        {
            if (!IsChosen || IsAsking)
            {
                return string.Empty;
            }

            bool needsTarget = HookElementCore.NeedsTarget(ElementCore.Data.Action);
            return IsWorking ? "Working…"
                : _links is { Events: 0 } ? "Draw a line from an Event to this card."
                : needsTarget && _links is { Target: null } ? HookChoices.LineHint(ElementCore.Data.Action, Engine)
                : !IsOn ? State.OffReason ?? "Off"
                : ElementCore.Data.Action == HookAction.CreateIssue && _repository is { HasRepository: true, IsControlOn: false } ? "Allow changes in the right-click menu of the Repository card."
                : string.Empty;
        }
    }

    protected override IReadOnlyList<SentencePart> CreateSentence()
    {
        HookElementData data = ElementCore.Data;
        List<SentencePart> parts = [new(HookElementCore.Capital(HookElementCore.Words(data.Action)), ActionChoices())];
        if (HookElementCore.NeedsTarget(data.Action))
        {
            parts.Add(new(_links?.Target is { } target ? $"“{target.Title}”" : "the linked card"));
        }

        if (data.Action == HookAction.Colour)
        {
            parts.Add(_choices.ColourPart());
        }

        parts.Add(_choices.CheckPart());
        return parts;
    }

    protected override void OnStateChanged(AutomationState before)
    {
        OnPropertyChanged(nameof(Question));
        OnPropertyChanged(nameof(IsAsking));
        OnPropertyChanged(nameof(IsWorking));
        if (_links is null || before.IsOn != State.IsOn)
        {
            _ = ReadLinksAsync();
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("hook.closed", "Works While the Pad Is Closed", new AsyncRelayCommand(
            () => ChooseAsync(core => core.Set(core.Data with { WorksWhileClosed = !core.Data.WorksWhileClosed })), onError: OnError))
        {
            Group = ActionGroups.Element,
            Order = 1,
            Placement = ActionPlacement.ContextMenu,
            IsChecked = ElementCore.Data.WorksWhileClosed,
            IsEnabled = !IsGuest,
            ToolTip = "On: it works as long as Maswadda runs and the pad exists, also when the pad is not open in a tab. Off: only while the pad is open. "
                + "Nothing is watched when Maswadda is closed, and what happened meanwhile is not caught up."
        });
    }

    protected override void OnDisposing()
    {
        if (_history is not null)
        {
            _history.Changed -= OnPadChanged;
        }

        Follow(null);
        base.OnDisposing();
    }

    private void Answer(bool allow)
    {
        if (Question is { } question && !IsGuest)
        {
            Engine?.Answer(Id, question.Fingerprint, allow);
            RefreshAll();
        }
    }

    /// <summary>A line of this card or a card at its other end changed.</summary>
    private void OnPadChanged(CanvasChangeEvent step)
    {
        CanvasChangeSet change = step.Change;
        Guid? target = _links?.Target?.Id;
        if (change.ConnectionsBefore.Concat(change.ConnectionsAfter).Any(l => l.SourceItemId == Id || l.TargetItemId == Id)
            || (target is not null && change.ItemsBefore.Any(i => i.Id == target)) || change.ItemsBefore.Any(i => i.Id == Id))
        {
            _ = DeliveryBus.RunOnUiAsync(ReadLinksAsync);
        }
    }

    private async Task ReadLinksAsync()
    {
        if (Engine is null || IsDisposed || !IsChosen)
        {
            return;
        }

        int round = ++_linksRound;
        try
        {
            (Guid pad, Guid card, HookAction action) = (BoardId, Id, ElementCore.Data.Action);
            HookLinks links = await Task.Run(async () =>
            {
                await Engine.WhenTakenAsync(); // a line the user just drew counts once the engine has seen it
                return await Engine.LinksAsync(pad, card, action);
            });
            if (round == _linksRound && !IsDisposed)
            {
                _links = links;
                Follow(action == HookAction.CreateIssue && links.Target is { } target
                    ? (Host as BoardViewModel)?.Items.OfType<RepositoryElementViewModel>().FirstOrDefault(c => c.Id == target.Id) : null);
                RefreshAll();
            }
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    /// <summary>Whether changes are allowed is only in the memory of the Repository card.</summary>
    private void Follow(RepositoryElementViewModel? card)
    {
        if (ReferenceEquals(card, _repository))
        {
            return;
        }

        if (_repository is not null)
        {
            _repository.PropertyChanged -= OnRepositoryChanged;
        }

        _repository = card;
        if (card is not null)
        {
            card.PropertyChanged += OnRepositoryChanged;
        }
    }

    private void OnRepositoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RepositoryElementViewModel.IsControlOn))
        {
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(HasLast));
        }
    }

    private async Task SetAsync(Func<HookElementData, HookElementData> change)
    {
        await ChooseAsync(core => core.Set(change(core.Data))); // a new hook stays off: only its switch switches it on
        await ReadLinksAsync();
    }

    private IReadOnlyList<ActionDescriptor> ActionChoices()
    {
        return
        [
            One(HookAction.Notify, "Show a Notification"),
            One(HookAction.AddCard, "Add a Card"),
            One(HookAction.AddLine, "Add a Line to the Linked Card"),
            One(HookAction.Tick, "Tick the Linked Card"),
            One(HookAction.Untick, "Untick the Linked Card"),
            One(HookAction.TickAll, "Tick All Tasks of the Linked List"),
            One(HookAction.UntickAll, "Untick All Tasks of the Linked List"),
            One(HookAction.TickWorked, "Tick the Tasks the Agent Worked On in the Linked List", "Only tasks that were given to the agent and are still the same, and only when it finished well"),
            One(HookAction.Colour, "Colour the Linked Card"),
            One(HookAction.Move, "Bring the Linked Card Here"),
            One(HookAction.Run, "Run the Linked Card", "It asks before the first run and shows what will happen"),
            One(HookAction.CreateIssue, "Create an Issue in the Linked Repository", "It asks before each one, here on the card. The Repository card must allow changes. On Azure DevOps it is a work item"),
            new("hook.do.model", "With Your Model")
            {
                RequiresAi = true,
                IsEnabled = _choices.IsAiOn,
                ToolTip = _choices.AiToolTip,
                Children =
                [
                    One(HookAction.Summarize, "Summarize into the Linked Card"),
                    One(HookAction.Translate, "Translate into the Linked Card"),
                    One(HookAction.Tag, "Write Tags into the Linked Card")
                ]
            }
        ];

        ActionDescriptor One(HookAction action, string label, string? toolTip = null) =>
            Choice($"do.{action}", label, () => SetAsync(d => d with { Action = action }), ElementCore.Data.Action == action, toolTip);
    }

}
