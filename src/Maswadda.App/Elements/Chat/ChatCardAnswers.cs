using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>One answer being written for a Chat card.</summary>
public sealed class ChatAnswer(ChatTurnData turn, IUiDeliveryBus bus)
{
    internal CancellationTokenSource Stopped { get; } = new();

    public Guid TurnId => turn.Id;

    /// <summary>The answer so far.</summary>
    public AnswerPreview Preview { get; } = new(turn.Question, bus, _ => { });

    /// <summary>The turn as it ended; null while the answer is written.</summary>
    public ChatTurnData? Finished { get; private set; }

    internal void Finish(AiResult<ChatCardReply> result)
    {
        Finished = Stopped.IsCancellationRequested
            ? turn with { Answer = Preview.HasText ? Preview.Text : null, Notice = "Stopped.", Stopped = true }
            : result.Value is { } reply
                ? turn with
                {
                    Answer = reply.Answer,
                    Reasoning = reply.Reasoning,
                    Notice = reply.Notice,
                    Sources = [.. reply.Sources.Select(s => new ChatSourceData(s.Number, s.ItemId, s.IsCited))]
                }
                : turn with { Notice = result.Message };
    }
}

/// <summary>
/// The answers of all Chat cards. They outlive the card on the screen: when another pad is open, the answer goes into the
/// stored card; when the card is deleted, it waits here until an undo brings the card back. All members are
/// for the UI thread.
/// </summary>
public sealed class ChatCardAnswers(
    IChatCardPort port, ICanvasItemRepository items, IDateTimeProvider clock, IUiDeliveryBus bus, INotificationCenter notifications) : IDisposable
{
    private readonly Dictionary<Guid, ChatElementViewModel> _open = [];
    private readonly Dictionary<Guid, ChatAnswer> _answers = [];
    private readonly Dictionary<Guid, string> _drafts = [];
    private readonly SemaphoreSlim _saving = new(1, 1);

    /// <summary>The message being typed on a card; kept until the app closes.</summary>
    public string DraftOf(Guid card) => _drafts.GetValueOrDefault(card, string.Empty);

    public void KeepDraft(Guid card, string draft) => _drafts[card] = draft;

    /// <summary>The card is on the screen now. Returns its answer that is being written, or that ended while it was away.</summary>
    internal ChatAnswer? Attach(ChatElementViewModel card)
    {
        _open[card.Id] = card;
        return _answers.GetValueOrDefault(card.Id);
    }

    internal void Detach(ChatElementViewModel card)
    {
        if (_open.GetValueOrDefault(card.Id) == card)
        {
            _open.Remove(card.Id);
        }
    }

    internal ChatAnswer Start(Guid card, ChatTurnData turn, ChatCardRequest request)
    {
        var answer = new ChatAnswer(turn, bus);
        _answers[card] = answer;
        _ = RunAsync(card, answer, request);
        return answer;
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
    internal void Save(Guid card, string text) => _ = GuardAsync(() => ChangeAsync(card, _ => text));

    public void Dispose()
    {
        foreach (ChatAnswer answer in _answers.Values)
        {
            answer.Stopped.Cancel();
        }
    }

    private async Task RunAsync(Guid card, ChatAnswer answer, ChatCardRequest request)
    {
        AiResult<ChatCardReply> result;
        try
        {
            result = await Task.Run(() => port.ReplyAsync(request, answer.Preview, answer.Stopped.Token)).ConfigureAwait(false);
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

        if (!_open.TryGetValue(card, out ChatElementViewModel? view))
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
