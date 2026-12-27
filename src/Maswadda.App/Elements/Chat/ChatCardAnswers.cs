using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>One answer being written for a Chat card.</summary>
public sealed class ChatAnswer(ChatTurnData turn, IUiDeliveryBus bus, ChatAgentRun? agent)
{
    internal CancellationTokenSource Stopped { get; } = new();

    public Guid TurnId => turn.Id;

    /// <summary>The answer so far.</summary>
    public AnswerPreview Preview { get; } = new(turn.Question, bus, _ => { });

    /// <summary>The agent at work, when the message went to it.</summary>
    public ChatAgentRun? Agent => agent;

    /// <summary>The turn as it ended; null while the answer is written.</summary>
    public ChatTurnData? Finished { get; private set; }

    /// <summary>Raised once, when <see cref="Finished"/> is set.</summary>
    internal event Action<AiResult<ChatCardReply>>? Ended;

    internal void Finish(AiResult<ChatCardReply> result)
    {
        Finished = Stopped.IsCancellationRequested
            ? turn with { Answer = Preview.HasText ? Preview.Text : null, Reasoning = Preview.Reasoning.HasText ? Preview.Reasoning.Text : null, Notice = agent?.EndedBecause ?? "Stopped.", Stopped = true }
            : result.Value is { } reply
                ? turn with
                {
                    Answer = reply.Answer,
                    Reasoning = reply.Reasoning,
                    Notice = reply.Notice,
                    Sources = [.. reply.Sources.Select(s => new ChatSourceData(s.Number, s.ItemId, s.IsCited))]
                }
                : turn with { Notice = result.Message };
        if (agent is not null)
        {
            Finished = Finished with
            {
                ByAgent = true,
                Steps = [.. agent.Steps],
                Elsewhere = [.. agent.Elsewhere.Select(f => new ChatElsewhereData(f.Pad.Id, f.Card, f.Title, f.Pad.Title))],
                Sources = [.. agent.Changed.Concat(Finished.Sources.Select(s => s.ItemId)).Distinct().Select((id, i) => new ChatSourceData(i + 1, id, agent.Changed.Contains(id)))]
            };
        }

        Ended?.Invoke(result);
    }
}

/// <summary>
/// The answers of all Chat cards. They outlive the card on the screen: when another pad is open, the answer goes into the
/// stored card; when the card is deleted, it waits here until an undo brings the card back. All members are
/// for the UI thread.
/// </summary>
public sealed class ChatCardAnswers(
    IChatCardPort port, ICanvasItemRepository items, IDateTimeProvider clock, IUiDeliveryBus bus, INotificationCenter notifications,
    IPadAgentPort? agents = null, AgentRuns? runs = null) : IDisposable
{
    // More than one while the card is open as an app too.
    private readonly Dictionary<Guid, List<ChatElementViewModel>> _open = [];
    private readonly Dictionary<Guid, ChatAnswer> _answers = [];
    private readonly Dictionary<Guid, string> _drafts = [];
    private readonly Dictionary<Guid, List<ChatClear>> _clears = [];
    private readonly SemaphoreSlim _saving = new(1, 1);

    internal ChatAgentRun NewAgent(BoardViewModel board, Guid card, AgentNumbers numbers) => new(board, card, numbers, bus, clock);

    /// <summary>The message being typed on a card; kept until the app closes.</summary>
    public string DraftOf(Guid card) => _drafts.GetValueOrDefault(card, string.Empty);

    public void KeepDraft(Guid card, string draft) => _drafts[card] = draft;

    /// <summary>The clears of a card, for their undo; kept until the app closes, like the undo itself.</summary>
    internal List<ChatClear> ClearsOf(Guid card) => _clears.TryGetValue(card, out List<ChatClear>? clears) ? clears : _clears[card] = [];

    /// <summary>The card is on the screen now. Returns its answer that is being written, or that ended while it was away.</summary>
    internal ChatAnswer? Attach(ChatElementViewModel card)
    {
        if (!_open.TryGetValue(card.Id, out List<ChatElementViewModel>? views))
        {
            _open[card.Id] = views = [];
        }

        views.Add(card);
        return _answers.GetValueOrDefault(card.Id);
    }

    internal void Detach(ChatElementViewModel card)
    {
        if (_open.TryGetValue(card.Id, out List<ChatElementViewModel>? views) && views.Remove(card))
        {
            if (views.Count == 0)
            {
                _open.Remove(card.Id);
            }

            if (_answers.GetValueOrDefault(card.Id) is { Finished: null, Agent: { } agent } && (views.Count == 0 || agent.WorksOn(card.Host)))
            {
                // It works on the open pad only, and nobody could answer its questions.
                agent.EndBecause("The pad or this card was closed, so the agent stopped. The changes you accepted stay.");
                Stop(card.Id);
            }
        }
    }

    internal ChatAnswer Start(Guid card, ChatTurnData turn, ChatCardRequest request)
    {
        var answer = new ChatAnswer(turn, bus, null);
        _answers[card] = answer;
        _ = RunAsync(card, answer, () => port.ReplyAsync(request, answer.Preview, answer.Stopped.Token));
        return answer;
    }

    /// <summary>The same with the agent, which may also change the pad of <paramref name="desk"/>.</summary>
    internal ChatAnswer Start(Guid card, ChatTurnData turn, PadAgentRequest request, ChatAgentRun desk)
    {
        var answer = new ChatAnswer(turn, bus, desk);
        _answers[card] = answer;
        if (runs is not null)
        {
            // Cards that are only mentioned were not given as tasks to do, so none of their rows is named.
            AgentRun run = runs.Begin(request.BoardId, "The pad agent", [.. request.Mentioned.Prepend(card).Distinct().Select(AgentWork.On)]);
            answer.Ended += result => runs.End(run, answer.Finished!.Stopped ? AgentResult.Stopped : result.IsSuccess ? AgentResult.Good : AgentResult.Failed, answer.Finished.Stopped || !result.IsSuccess ? answer.Finished.Notice : null);
        }

        _ = RunAsync(card, answer, async () =>
        {
            AiResult<PadAgentReply> result = agents is null
                ? AiResult<PadAgentReply>.Fail("The agent is not available in this build.")
                : await agents.RunAsync(request, desk, answer.Preview, answer.Stopped.Token).ConfigureAwait(false);
            desk.Elsewhere = result.Value?.Elsewhere ?? [];
            return result.To(r => new ChatCardReply(r.Answer, r.Reasoning, r.Notice, [.. r.Read.Select((id, i) => new ChatCardSource(i + 1, id, false))]));
        });
        return answer;
    }

    /// <summary>The same card in other windows shows the answer too.</summary>
    internal void ShowInOthers(ChatElementViewModel asker)
    {
        foreach (ChatElementViewModel other in OthersOf(asker))
        {
            other.Resume(_answers.GetValueOrDefault(asker.Id));
        }
    }

    /// <summary>Ends the answer; what is written of it stays.</summary>
    internal void Stop(Guid card)
    {
        if (_answers.GetValueOrDefault(card) is { } answer)
        {
            answer.Preview.Close();
            answer.Stopped.Cancel();
        }
    }

    /// <summary>Ends the answer and drops it.</summary>
    internal void Forget(Guid card)
    {
        Stop(card);
        _answers.Remove(card);
    }

    /// <summary>Saves the conversation as the card's text. It is no step of the pad's undo.</summary>
    internal void Save(ChatElementViewModel card, string text)
    {
        foreach (ChatElementViewModel other in OthersOf(card))
        {
            other.TakeSaved(text, _answers.GetValueOrDefault(card.Id));
        }

        _ = GuardAsync(() => ChangeAsync(card.Id, _ => text));
    }

    private List<ChatElementViewModel> OthersOf(ChatElementViewModel card) => _open.TryGetValue(card.Id, out List<ChatElementViewModel>? views) ? [.. views.Where(v => v != card)] : [];

    public void Dispose()
    {
        foreach (ChatAnswer answer in _answers.Values)
        {
            answer.Stopped.Cancel();
        }
    }

    private async Task RunAsync(Guid card, ChatAnswer answer, Func<Task<AiResult<ChatCardReply>>> ask)
    {
        AiResult<ChatCardReply> result;
        try
        {
            result = await Task.Run(ask).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = AiResult<ChatCardReply>.Fail($"The chat stopped: {ex.Message}");
        }

        await GuardAsync(async () =>
        {
            bool shown = false;
            await bus.RunOnUiAsync(() =>
            {
                answer.Finish(result);
                shown = GiveToCard(card, answer);
            }).ConfigureAwait(false);
            if (shown || !await ChangeAsync(card, text => WithAnswer(text, answer.Finished!)).ConfigureAwait(false))
            {
                return;
            }

            // The pad may have been opened while the card was saved: the view then still has the old text.
            await bus.RunOnUiAsync(() =>
            {
                if (!GiveToCard(card, answer) && _answers.GetValueOrDefault(card) == answer)
                {
                    _answers.Remove(card);
                }
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    // True when nothing is left to do: the card has it, or it was forgotten.
    private bool GiveToCard(Guid card, ChatAnswer answer)
    {
        if (_answers.GetValueOrDefault(card) != answer)
        {
            return true;
        }

        if (_open.GetValueOrDefault(card)?.FirstOrDefault() is not { } view)
        {
            return false;
        }

        _answers.Remove(card);
        view.Finish(answer.Finished!);
        return true;
    }

    private static string? WithAnswer(string? text, ChatTurnData finished)
    {
        ChatElementCore chat = ChatElementCore.Load(text);
        return chat.Finish(finished) ? chat.Save() : null;
    }

    // One after another, so an older text never replaces a newer one. False when the card is not stored (deleted).
    private async Task<bool> ChangeAsync(Guid card, Func<string?, string?> change)
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            return await CardWrites.OneByOneAsync(items, async () =>
            {
                if (await items.GetByIdAsync(card).ConfigureAwait(false) is not { } item)
                {
                    return false;
                }

                if (change(item.TextContent) is { } text)
                {
                    item.UpdateText(text, clock.UtcNow);
                    await items.SaveAsync(item).ConfigureAwait(false);
                }

                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            _saving.Release();
        }
    }

    private async Task GuardAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            notifications.ReportCrash("Save Chat", ex);
        }
    }
}
