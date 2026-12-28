using System.Globalization;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.ProjectFolders;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Event: notices one kind of thing and lights up. A line to a Hook lets something happen then.</summary>
public sealed class EventElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Event;
    public override string DisplayName => "Event";
    public override IReadOnlyList<string> OtherNames => ["trigger", "when", "watch", "notice", "build failed", "review", "new issue", "watcher", "حدث", "عند", "مراقبة"];
    public override string Description => "Lights up when something happens: on this pad, at a time, in a folder, in your project, in a repository on the web, or in Idrak";
    public override string BadgeText => "EVENT";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementEvent";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 44;
    public override Size DefaultSize => new(300, 112);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Automation/AutomationCards.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => EventElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new EventElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new EventElementViewModel(this, model, services);
}

public sealed class EventElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
    : AutomationCardViewModel<EventElementCore>(definition, model, services)
{
    /// <summary>How long the card stays lit after an event.</summary>
    private static readonly TimeSpan LitFor = TimeSpan.FromSeconds(8);

    private EventChoices? _choices;
    private bool _isLit;
    private int _litRound;

    public override bool IsChosen => ElementCore.IsChosen;

    public bool IsLit
    {
        get => _isLit;
        private set => SetProperty(ref _isLit, value);
    }

    public override IReadOnlyList<ActionDescriptor> FirstChoices => Kinds();

    /// <summary>"Looked 2 min ago"; empty for cards that need not look.</summary>
    public string LookedText => IsOn && State.LookedAt is { } at ? $"Looked {AgoOf(at)}" : string.Empty;

    public bool IsLooking => IsOn && State.IsLooking;

    /// <summary>Asks git where a folder came from; tests replace it.</summary>
    public Func<string, Task<GitResult<string>>> ReadOrigin
    {
        get => Choices.ReadOrigin;
        set => Choices.ReadOrigin = value;
    }

    private EventChoices Choices => _choices ??= new EventChoices(this, "event", () => ElementCore.Data, change => ChooseAsync(core => core.Set(change(core.Data))), OnError);

    protected override bool SaysWhen => base.SaysWhen || State.LookedAt is not null;

    public override string Note
    {
        get
        {
            EventElementData data = ElementCore.Data;
            return !IsChosen ? string.Empty
                : Engine?.CanNotice(data.Kind) == false ? "This can't be noticed here."
                : EventElementCore.IsFiles(data.Kind) && data.Folder.Length == 0 ? "Choose the folder."
                : EventElementCore.IsRepository(data.Kind) && data.Repository.Length == 0 ? "Choose the repository."
                : !IsOn ? State.OffReason ?? "Off"
                : State.Problem ?? string.Empty;
        }
    }

    protected override IReadOnlyList<SentencePart> CreateSentence() =>
        [new("When"), new(EventElementCore.Words(ElementCore.Data.Kind, ElementCore.Repository?.Words), Kinds()), .. Choices.Parts()];

    protected override void OnStateChanged(AutomationState before)
    {
        if (State.History.Count > 0 && State.IsOn && (before.History.Count == 0 || !ReferenceEquals(before.History[0], State.History[0])) && before.IsOn)
        {
            _ = LightUpAsync();
        }
    }

    protected override void OnMinute()
    {
        OnPropertyChanged(nameof(LookedText));
        OnPropertyChanged(nameof(IsLooking));
    }

    protected override void OnDisposing()
    {
        _litRound++;
        base.OnDisposing();
    }

    private async Task LightUpAsync()
    {
        int round = ++_litRound;
        IsLit = true;
        await Task.Delay(LitFor);
        if (round == _litRound && !IsDisposed)
        {
            IsLit = false;
        }
    }

    private IReadOnlyList<ActionDescriptor> Kinds()
    {
        return
        [
            Group("On This Pad", EventKind.CardAdded, EventKind.CardChanged, EventKind.CardDeleted, EventKind.TaskTicked, EventKind.ListDone, EventKind.PhaseStarted, EventKind.PhaseFinished),
            Group("At a Time", EventKind.AtTime, EventKind.Every, EventKind.TimerEnds, EventKind.ReminderDue),
            Group("From an Agent", EventKind.AgentFinished),
            Group("In a Folder", EventKind.FileNew, EventKind.FileChanged),
            Group("In a Project", EventKind.Commit, EventKind.BranchChanged),
            Group("In a Repository", EventKind.BuildFailed, EventKind.ReviewRequested, EventKind.NewIssue),
            Group("In Idrak", EventKind.MemoryRecovered, EventKind.MovedToProcessor, EventKind.DeviceFailed, EventKind.McpConnected, EventKind.TrainingStarted, EventKind.TrainingFinished)
        ];

        ActionDescriptor Group(string label, params EventKind[] kinds) => new($"event.group.{kinds[0]}".ToLowerInvariant(), label)
        {
            Children = [.. kinds.Select(k => Choice($"kind.{k}", HookElementCore.Capital(EventChoices.MenuWords(k)), () => ChooseKindAsync(k), ElementCore.Data.Kind == k, EventChoices.ToolTipOf(k), Engine?.CanNotice(k) != false))]
        };
    }

    private async Task ChooseKindAsync(EventKind kind)
    {
        bool isFirst = !IsChosen, isRepository = EventElementCore.IsRepository(kind);
        EventElementData next = Choices.Chosen(kind);

        // Only the user's own click on the switch starts asking a service: not a new card, and not a card that was on for something else.
        if (isRepository && !EventElementCore.IsRepository(ElementCore.Data.Kind) && IsOn)
        {
            Engine?.SwitchOff(Id);
        }

        await ChooseAsync(core => core.Set(next), switchOn: isFirst && !isRepository);
    }
}
