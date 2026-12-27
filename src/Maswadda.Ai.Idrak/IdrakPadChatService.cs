using System.Text;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="IPadChatPort"/> on Idrak's <see cref="Conversation"/> and <see cref="ChatGenerator"/>, with the generator that
/// the threads on the canvas keep (<see cref="IdrakSpatialConversationService"/>), so the start of a conversation is read once.
/// </summary>
public sealed class IdrakPadChatService(IdrakAiContext ai, IdrakSpatialConversationService threads) : IdrakAiServiceBase(ai), IPadChatPort
{
    // Named, not "the user's language": the small models take the language of the cards or of the turns before for it.
    private static string Instructions(string prompt) =>
        $"You are a helpful assistant beside the user's notebook. Answer clearly in {(ScriptDriftGuard.IsPrimarilyArabic(prompt) ? "Arabic" : "English")}.";

    /// <inheritdoc />
    public Task<AiResult<PadChatReply>> ReplyAsync(PadChatRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Task.FromResult(AiResult<PadChatReply>.Fail("Type a message first."));
        }

        if (IdrakChatCardService.IsGone(request.ModelPath))
        {
            return Task.FromResult(AiResult<PadChatReply>.Fail(IdrakChatCardService.ModelGone));
        }

        return RunAsync(AiFeatureId.PadChat, null, async run =>
        {
            ChatModelSettings own = ChatModelChoices.Of(Settings, request.ModelPath ?? run.RequireModel().Path);
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(request.ModelPath, chosen: own.Load).ConfigureAwait(false);
            int context = Math.Min(own.Load.Context ?? IdrakModelHost.ContextLength, lease.Model.MaxPositions);
            return await threads.WithGeneratorAsync(lease.Model, async generator =>
            {
                var chat = new ChatGenerator(generator, lease.Model.ChatTemplate ?? new ChatMLTemplate());
                FittedChat fitted = Fit(chat, Ai.Prompts.ComposeSystem(Instructions(request.Prompt)).SystemPrompt, request, context);
                run.Report(55, "Answering");
                ConversationReply reply = await AskAsync(
                    chat, fitted, request.Think, IdrakChatModelSettingsService.With(ReplyOptions(context, fitted.ReplyTokens), own.Answers), preview, run.Token)
                    .ConfigureAwait(false);
                if (reply.Stats is { } stats)
                {
                    Ai.Telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, lease.Name);
                }

                return ToReply(reply, fitted.Notice);
            }, run.Token).ConfigureAwait(false);
        }, ct, hasOwnModel: request.ModelPath is not null);
    }

    /// <summary>How a chat answers when the user chose nothing.</summary>
    internal static GenerationOptions ReplyOptions(int context, int room) => IdrakSpatialConversationService.ReplyOptions(context, room) with { RepeatStop = 4 };

    /// <summary>What is sent: the system message with the cards, the turns that fit, and the new message.</summary>
    /// <param name="ReplyTokens">The room that is left for the reply.</param>
    public sealed record FittedChat(IReadOnlyList<ChatMessage> Messages, string Prompt, int ReplyTokens, string? Notice);

    /// <summary>
    /// Makes the chat fit <paramref name="context"/> tokens, counted by the model's own template and tokenizer: the cards are cut
    /// at their share, then the oldest turns go. Idrak would cut the start of the prompt, which holds the cards.
    /// </summary>
    public static FittedChat Fit(ChatGenerator chat, string system, PadChatRequest request, int context)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(request);
        ITokenizer tokenizer = chat.Generator.Tokenizer;
        int minReply = context / 4;
        var notices = new List<string>();
        if (request.Cards.Count > 0)
        {
            string cards = string.Join("\n\n---\n\n", request.Cards);
            string read = IdrakChat.FitPrompt(tokenizer, string.Empty, cards, (int)(context * IPadChatPort.CardsShare), 0);
            if (read != cards)
            {
                notices.Add("The selected cards are longer than the model can read at once: it saw only the first part of them.");
            }

            system += "\n\nThe cards the user selected:\n\n" + read;
        }

        string prompt = IdrakChat.FitPrompt(tokenizer, system, request.Prompt.Trim(), context, minReply);
        if (prompt != request.Prompt.Trim())
        {
            notices.Add("Your message is longer than the model can read at once: it saw only the first part of it.");
        }

        List<ChatMessage> turns =
            [.. request.History.Select(t => new ChatMessage(t.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user", t.Content))];
        int Used() => tokenizer.Encode(chat.RenderPrompt(new ChatRequest(
            [new ChatMessage("system", system), .. turns, new ChatMessage("user", prompt)], Think: request.Think))).Count;

        int used = Used();
        bool dropped = false;
        while (used > context - minReply && turns.Count > 0)
        {
            // A question goes together with its answer.
            turns.RemoveAt(0);
            while (turns.Count > 0 && turns[0].Role == "assistant")
            {
                turns.RemoveAt(0);
            }

            dropped = true;
            used = Used();
        }

        if (dropped)
        {
            notices.Add("The model cannot hold the whole conversation: it no longer saw the oldest messages.");
        }

        return new FittedChat([new ChatMessage("system", system), .. turns], prompt, Math.Max(minReply, context - used), notices.Count == 0 ? null : string.Join(' ', notices));
    }

    /// <summary>Streams the reply of <paramref name="model"/> to the fitted chat.</summary>
    public static async Task<ConversationReply> AskAsync(
        IChatModel model, FittedChat chat, bool think, GenerationOptions options, IProgress<string>? preview, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(chat);
        Conversation conversation = Conversation.For(model).Messages(chat.Messages).Think(think).Options(options).Build();
        IAsyncEnumerable<ChatDelta> pieces = conversation.StreamAsync(chat.Prompt, ct);
        var shown = new LiveAnswer(
            preview, model is ChatGenerator generator && IdrakChat.StartsInReasoning(generator, new ChatRequest([.. conversation.Messages], Think: think)));
        await foreach (ChatDelta piece in pieces.ConfigureAwait(false))
        {
            shown.Add(piece);
        }

        return conversation.LastReply!;
    }

    /// <summary>The reply with its reasoning apart; one without an answer is a failure.</summary>
    public static AiResult<PadChatReply> ToReply(ConversationReply reply, string? notice)
    {
        ArgumentNullException.ThrowIfNull(reply);
        (string? reasoning, string answer) = SpatialGraphService.SplitReasoningTrace(reply.Message.Content, reply.Message.Thinking);
        if (string.IsNullOrWhiteSpace(answer))
        {
            return AiResult<PadChatReply>.Fail(string.IsNullOrWhiteSpace(reasoning)
                ? "The model returned an empty reply."
                : "The model only reasoned and gave no answer. Try again, or turn off Settings → AI & Models → “Show reasoning cards”.");
        }

        string? ending = reply.DoneReason switch
        {
            "length" => "The answer stops early: the model had no room for more.",
            "repetition" => "The model began to repeat itself and was stopped.",
            _ => null
        };
        string all = string.Join(' ', new[] { notice, ending }.OfType<string>());
        return AiResult<PadChatReply>.Ok(new PadChatReply(answer, reasoning, all.Length == 0 ? null : all));
    }
}
