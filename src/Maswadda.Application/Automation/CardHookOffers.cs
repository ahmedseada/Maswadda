using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>One event that "When…" offers, under a short heading.</summary>
/// <param name="About">Whose event it is; <see cref="HookPlace.Own"/> for an event that is about no card.</param>
public sealed record HookEventOffer(string Group, EventKind Kind, HookPlace About);

/// <summary>
/// What "When…" offers on a card and on a task: everything the engine can do. What cannot work in a place is left out, and the
/// two <c>WhyNot</c> methods are the one list of these cases with their reasons.
/// </summary>
public static class CardHookOffers
{
    private const string OtherCards = "Other Cards on This Pad", Time = "Time", Files = "Files", Git = "Git and Repositories", Agents = "Agents", Idrak = "Idrak and MCP";

    private static readonly EventKind[] EventOrder =
    [
        EventKind.CardAdded, EventKind.CardChanged, EventKind.CardDeleted, EventKind.TaskTicked, EventKind.ListDone, EventKind.PhaseStarted, EventKind.PhaseFinished,
        EventKind.AtTime, EventKind.Every, EventKind.TimerEnds, EventKind.ReminderDue,
        EventKind.FileNew, EventKind.FileChanged,
        EventKind.Commit, EventKind.BranchChanged, EventKind.BuildFailed, EventKind.ReviewRequested, EventKind.NewIssue,
        EventKind.AgentFinished,
        EventKind.McpConnected, EventKind.MemoryRecovered, EventKind.MovedToProcessor, EventKind.DeviceFailed, EventKind.TrainingStarted, EventKind.TrainingFinished
    ];

    private static readonly HookAction[] ActionOrder =
    [
        HookAction.Notify, HookAction.AddCard, HookAction.AddLine, HookAction.Tick, HookAction.Untick, HookAction.TickAll, HookAction.UntickAll, HookAction.TickWorked,
        HookAction.Colour, HookAction.Move, HookAction.Run, HookAction.CreateIssue, HookAction.Summarize, HookAction.Translate, HookAction.Tag
    ];

    /// <summary>An Event and a Hook card are hooks themselves, and only the rows of a task list are tasks.</summary>
    public static bool CanHave(CanvasItemType type, bool isRow) =>
        type is not (CanvasItemType.Event or CanvasItemType.Hook) && (!isRow || type == CanvasItemType.TaskList);

    /// <summary>The event is something that a card does, so it can be this card, another one or any on the pad.</summary>
    public static bool IsAboutCards(EventKind kind) => kind is EventKind.CardAdded or EventKind.CardChanged or EventKind.CardDeleted or EventKind.TaskTicked or EventKind.ListDone
        or EventKind.PhaseStarted or EventKind.PhaseFinished or EventKind.TimerEnds or EventKind.ReminderDue or EventKind.AgentFinished;

    public static IReadOnlyList<HookEventOffer> Events(CanvasItemType type, bool isRow)
    {
        if (!CanHave(type, isRow))
        {
            return [];
        }

        HookPlace[] places = isRow ? [HookPlace.Own, HookPlace.WholeCard, HookPlace.Pad] : [HookPlace.Own, HookPlace.Pad];
        List<HookEventOffer> all = [];
        foreach (HookPlace place in places)
        {
            all.AddRange(EventOrder.Where(k => (IsAboutCards(k) || place == HookPlace.Pad) && WhyNot(k, place, type, isRow) is null)
                .Select(k => new HookEventOffer(GroupOf(k, place, isRow), k, IsAboutCards(k) ? place : HookPlace.Own)));
        }

        string[] order = [GroupOf(EventKind.CardChanged, HookPlace.Own, isRow), GroupOf(EventKind.CardChanged, HookPlace.WholeCard, isRow), OtherCards, Time, Files, Git, Agents, Idrak];
        return [.. all.OrderBy(o => Array.IndexOf(order, o.Group))];
    }

    /// <summary>Why an event is not offered; null when it is.</summary>
    /// <param name="about">For an event about cards: this card or task, the whole list, or the pad.</param>
    public static string? WhyNot(EventKind kind, HookPlace about, CanvasItemType type, bool isRow)
    {
        if (about is not (HookPlace.Own or HookPlace.WholeCard) || !IsAboutCards(kind))
        {
            return null;
        }

        bool isTask = isRow && about == HookPlace.Own;
        return kind switch
        {
            EventKind.CardAdded => "A hook is put on something that is there already; “a card is added” is offered for the pad",
            EventKind.CardDeleted => "The hook is deleted with it; “another card is deleted” is offered for the pad",
            EventKind.CardChanged when isTask => "A task is known by its words, so with other words it is another task; a change of its list is offered",
            EventKind.ListDone when isTask => "One task has no last task; that of its list is offered",
            EventKind.ListDone when type != CanvasItemType.TaskList => "Only a task list has a last task; other lists are offered for the pad",
            EventKind.PhaseStarted or EventKind.PhaseFinished when type != CanvasItemType.Phases => "Only a Phases card has phases; those of the pad are offered",
            EventKind.TimerEnds when type != CanvasItemType.Timer => "Only a timer ends; those of the pad are offered",
            EventKind.ReminderDue when type is not (CanvasItemType.Reminder or CanvasItemType.Calendar or CanvasItemType.Agenda) => "Only reminders and calendars have something due; those of the pad are offered",
            EventKind.AgentFinished when !AgentsGet(type) => "A private card is never given to an agent; the agents of the pad are offered",
            _ => null
        };
    }

    /// <summary>Whether a card of this type can be chosen as the one the event is about.</summary>
    public static bool CanBeAbout(EventKind kind, CanvasItemType type, bool usesModel) =>
        CanHave(type, isRow: false) && kind != EventKind.CardAdded && !(usesModel && PrivateCards.Has(type))
        && (kind == EventKind.CardDeleted || WhyNot(kind, HookPlace.Own, type, isRow: false) is null);

    /// <param name="kind">The chosen event, <see cref="EventKind.None"/> before one is chosen.</param>
    public static IReadOnlyList<HookAction> Actions(CanvasItemType type, bool isRow, EventKind kind) =>
        CanHave(type, isRow) ? [.. ActionOrder.Where(a => WhyNot(a, type, kind) is null)] : [];

    /// <summary>Why an action is not offered; null when it is.</summary>
    public static string? WhyNot(HookAction action, CanvasItemType type, EventKind kind) => action switch
    {
        HookAction.None => "It does nothing",
        HookAction.TickWorked when kind is not (EventKind.None or EventKind.AgentFinished) => "Only the end of an agent says which tasks were worked on",
        _ when HookElementCore.UsesModel(action) && PrivateCards.Has(type) => PrivateReason,
        _ => null
    };

    /// <summary>Why a check is not offered; null when it is.</summary>
    public static string? WhyNot(HookCheck check, CanvasItemType type) => check == HookCheck.Ask && PrivateCards.Has(type) ? PrivateReason : null;

    public const string PrivateReason = "Nothing of a private card goes to a model";

    /// <summary>Where an action can work, the likeliest first; empty for one that needs no card.</summary>
    public static IReadOnlyList<HookPlace> Places(HookAction action, CanvasItemType type, bool isRow, bool canRun)
    {
        if (!HookElementCore.NeedsTarget(action))
        {
            return [];
        }

        HookPlace whole = isRow ? HookPlace.WholeCard : HookPlace.Own;
        IReadOnlyList<HookPlace> here = action switch
        {
            HookAction.Tick or HookAction.Untick => isRow ? [HookPlace.Own, HookPlace.WholeCard] : [HookPlace.Own],
            HookAction.TickWorked => type != CanvasItemType.TaskList ? [] : isRow ? [HookPlace.Own, HookPlace.WholeCard] : [HookPlace.Own],
            HookAction.TickAll or HookAction.UntickAll => type == CanvasItemType.TaskList ? [whole] : [],
            HookAction.Colour => [whole],
            HookAction.AddLine or HookAction.Summarize or HookAction.Translate or HookAction.Tag => HookActions.TakesText(type) ? [whole] : [],
            HookAction.Run => canRun ? [whole] : [],
            HookAction.CreateIssue => type == CanvasItemType.Repository ? [whole] : [],
            _ => [] // a card cannot be brought beside itself
        };
        return [.. here, HookPlace.Linked, HookPlace.Picked];
    }

    private static bool AgentsGet(CanvasItemType type) => !PrivateCards.Has(type) || type is CanvasItemType.AgenticCode or CanvasItemType.Chat;

    private static string GroupOf(EventKind kind, HookPlace about, bool isRow) =>
        about == HookPlace.WholeCard ? "This List"
        : about == HookPlace.Own ? isRow ? "This Task" : "This Card"
        : kind == EventKind.AgentFinished ? Agents
        : kind is EventKind.AtTime or EventKind.Every or EventKind.TimerEnds or EventKind.ReminderDue ? Time
        : EventElementCore.IsFiles(kind) ? Files
        : EventElementCore.IsProject(kind) || EventElementCore.IsRepository(kind) ? Git
        : EventElementCore.IsIdrak(kind) ? Idrak
        : OtherCards;
}
