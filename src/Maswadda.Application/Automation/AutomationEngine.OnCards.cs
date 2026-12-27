using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>Hooks that are on a card itself (<see cref="CardHook"/>), and the ends of agent runs. Everything after the event is the same as for a Hook card.</summary>
public sealed partial class AutomationEngine
{
    /// <summary>What an Event, a Hook or a hook on another card is now.</summary>
    /// <param name="Id">What its switch, its permission and its history are kept under.</param>
    /// <param name="Card">The card on the pad: the Hook card, or the card that <paramref name="OnCard"/> is on.</param>
    private sealed record HookAt(Guid Id, CanvasItem Card, CardHook? OnCard)
    {
        public string? Text => OnCard is null ? Card.TextContent : OnCard.Stored;

        public HookElementData Data => OnCard?.Do ?? HookElementCore.Load(Card.TextContent).Data;
    }

    /// <summary>Null when the card has this hook no more.</summary>
    private static HookAt? At(CardSwitch kept, CanvasItem card) =>
        kept.OnCard is null ? new HookAt(kept.CardId, card, null)
        : CardHook.Find(card, kept.CardId) is { } hook ? new HookAt(kept.CardId, card, hook)
        : null;

    private bool IsOn(HookAt at) => _parts.Switches.IsOn(at.Id, at.Card.BoardId, at.Text);

    /// <summary>The user's switch of a hook on <paramref name="card"/>, which is stored on it already.</summary>
    public Task SwitchOnAsync(CanvasItem card, CardHook hook, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(hook);
        return SwitchOnAsync(new HookAt(hook.KeyOn(card.Id), card, hook), ct);
    }

    /// <summary><see cref="Edited(CanvasItem)"/> for a hook on a card.</summary>
    public void Edited(CanvasItem card, CardHook hook)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(hook);
        Edited(new HookAt(hook.KeyOn(card.Id), card, hook));
    }

    public AutomationState StateOf(CanvasItem card, CardHook hook)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(hook);
        return StateOf(hook.KeyOn(card.Id), card.BoardId, hook.Stored);
    }

    /// <summary>What the action of a hook works on: the card it is on, or the one its line leads to.</summary>
    private async Task<HookLinks> TargetAsync(HookAt hook, CancellationToken ct)
    {
        HookAction action = hook.Data.Action;
        return hook.OnCard is not null && CardHook.IsOnItself(action, _runners.ContainsKey(hook.Card.ItemType))
            ? new HookLinks(0, HookActions.Fits(action, hook.Card, _runners) ? hook.Card : null, Guid.Empty)
            : await LinksAsync(hook.Card.BoardId, hook.Card.Id, action, ct, hook.Id).ConfigureAwait(false);
    }

    private void Arm(List<Armed> armed, HookAt at, bool isOpen)
    {
        EventElementData data = at.OnCard!.When;
        if (data.Kind != EventKind.None && CanNotice(data.Kind) && (isOpen || at.Data.WorksWhileClosed))
        {
            armed.Add(new Armed(at.Id, at.Card.BoardId, data, KeyOf(data), [at.Id]) { OnCard = at.Card.Id, Row = at.OnCard.Row });
        }
    }

    /// <summary>Hands over the ends of agent runs; the one who reports an end waits for nothing.</summary>
    private sealed class AgentEndings : IDisposable
    {
        private readonly AgentRuns _runs;
        private readonly Action<AgentRunEnd> _ended;

        public AgentEndings(AgentRuns runs, Action<AgentRunEnd> ended)
        {
            (_runs, _ended) = (runs, ended);
            runs.Ended += ended;
        }

        public void Dispose() => _runs.Ended -= _ended;
    }

    private Task AgentEndedAsync(AgentRunEnd end)
    {
        foreach (Armed armed in Matching(a => a.Data.Kind == EventKind.AgentFinished && a.PadId == end.Run.PadId && IsAbout(a)))
        {
            bool counts = armed.Data.AgentEnd switch
            {
                AgentEnds.Well => end.Result == AgentResult.Good,
                AgentEnds.NotWell => end.Result is AgentResult.Failed or AgentResult.Stopped,
                _ => true
            };
            if (counts)
            {
                Deliver(armed, end.Title, end.Why ?? string.Empty, [], end);
            }
            else
            {
                Note(armed.CardId, HappenedKind.Skipped, $"{end.Title}, so nothing was done{(end.Why is { } why ? $": {why}" : string.Empty)}");
            }
        }

        return Task.CompletedTask;

        bool IsAbout(Armed armed) => armed.OnCard is not { } card || (end.Run.WorkOn(card) is { } work && (armed.Row is null || work.Tasks.Any(t => t.Text == armed.Row)));
    }
}
