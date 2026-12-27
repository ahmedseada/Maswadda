using Maswadda.Application.CardGraph;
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
        CanvasItem? target = null;
        switch (hook.OnCard?.ActOn)
        {
            case HookPlace.Picked:
                target = hook.OnCard.ActOnCard is { } id ? await _parts.Items.GetByIdAsync(id, ct).ConfigureAwait(false) : null;
                break;
            case HookPlace.Own or HookPlace.WholeCard when HookElementCore.NeedsTarget(action) && action != HookAction.Move
                && (action != HookAction.Run || _runners.ContainsKey(hook.Card.ItemType)):
                target = hook.Card;
                break;
            default:
                return await LinksAsync(hook.Card.BoardId, hook.Card.Id, action, ct, hook.Id).ConfigureAwait(false);
        }

        return new HookLinks(0, target?.BoardId == hook.Card.BoardId && HookActions.Fits(action, target, _runners) ? target : null, Guid.Empty);
    }

    /// <summary>The cards of a pad, for the user to choose one: read in the background, a pad can hold thousands.</summary>
    public async Task<IReadOnlyList<CanvasItem>> CardsAsync(Guid padId, Func<CanvasItem, bool> fits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fits);
        return [.. (await _parts.Items.GetByBoardIdAsync(padId, ct).ConfigureAwait(false)).Where(fits).OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task ArmAsync(List<Armed> armed, HookAt at, bool isOpen)
    {
        CardHook hook = at.OnCard!;
        EventElementData data = hook.When;
        if (data.Kind == EventKind.None || !CanNotice(data.Kind) || (!isOpen && !at.Data.WorksWhileClosed) || (EventElementCore.IsRepository(data.Kind) && data.Repository.Length == 0))
        {
            return;
        }

        if (EventElementCore.IsProject(data.Kind) && data.Folder.Length == 0)
        {
            data = data with { Folder = await ProjectOfAsync(at.Card.BoardId).ConfigureAwait(false) };
        }

        armed.Add(new Armed(at.Id, at.Card.BoardId, data, KeyOf(data), [at.Id])
        {
            OnCard = at.Card.Id,
            About = hook.About switch { HookPlace.Own or HookPlace.WholeCard => at.Card.Id, HookPlace.Picked => hook.AboutCard ?? Guid.Empty, _ => null },
            Row = hook.About == HookPlace.Own ? hook.Row : null,
            LeavesOutPrivate = hook.UsesModel
        });
    }

    /// <summary>The words of the end can come from a private card, such as Agentic Code.</summary>
    private async Task<bool> IsForPrivateAsync(AgentRun run)
    {
        foreach (AgentWork work in run.For)
        {
            if (await _parts.Items.GetByIdAsync(work.CardId, _closing.Token).ConfigureAwait(false) is not { } card || PrivateCards.Has(card.ItemType))
            {
                return true; // a card that is gone cannot be told
            }
        }

        return false;
    }

    private async Task<string> ProjectOfAsync(Guid padId) =>
        (await _parts.Pads.GetByIdAsync(padId, _closing.Token).ConfigureAwait(false))?.ProjectFolder ?? string.Empty;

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

    private async Task AgentEndedAsync(AgentRunEnd end)
    {
        bool? isPrivate = null;
        foreach (Armed armed in Matching(a => a.Data.Kind == EventKind.AgentFinished && a.PadId == end.Run.PadId && IsAbout(a)))
        {
            bool counts = armed.Data.AgentEnd switch
            {
                AgentEnds.Well => end.Result == AgentResult.Good,
                AgentEnds.NotWell => end.Result is AgentResult.Failed or AgentResult.Stopped,
                _ => true
            };
            if (counts && armed.LeavesOutPrivate && (isPrivate ??= await IsForPrivateAsync(end.Run).ConfigureAwait(false)))
            {
                Note(armed.CardId, HappenedKind.Skipped, CardHookOffers.PrivateReason);
            }
            else if (counts)
            {
                Deliver(armed, end.Title, end.Why ?? string.Empty, [], end);
            }
            else
            {
                Note(armed.CardId, HappenedKind.Skipped, $"{end.Title}, so nothing was done{(end.Why is { } why ? $": {why}" : string.Empty)}");
            }
        }

        bool IsAbout(Armed armed) => armed.About is not { } card || (end.Run.WorkOn(card) is { } work && (armed.Row is null || work.Tasks.Any(t => t.Text == armed.Row)));
    }
}
