using System.Text;
using Idrak.Abstraction.Devices;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak.PadAgent;

/// <summary>
/// <see cref="IPadAgentPort"/> (R5): Idrak's <see cref="Conversation"/> asks the model, runs the tools it calls
/// (<see cref="PadAgentTools"/>) and asks again, until the model answers. Cards are found by the one card index
/// (<see cref="IdrakHybridSearchService"/>).
/// </summary>
public sealed class IdrakPadAgentService(IdrakAiContext ai, IdrakHybridSearchService search) : IdrakAiServiceBase(ai), IPadAgentPort
{
    public const string Preparing = "Preparing the model for this computer. This is done once for each model and can take minutes.";

    // As measured (R5). The reply may be longer when a long card must be written anew.
    private const int MaxToolRounds = 6;
    private const int Hits = 12;

    /// <inheritdoc />
    public Task<AiResult<PadAgentReply>> RunAsync(PadAgentRequest request, IPadAgentDesk desk, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(desk);
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return Task.FromResult(AiResult<PadAgentReply>.Fail("Type a request first."));
        }

        if (request.ModelPath is { } own && !Directory.Exists(own) && !File.Exists(own))
        {
            return Task.FromResult(AiResult<PadAgentReply>.Fail(IdrakChatCardService.ModelGone));
        }

        return RunAsync(AiFeatureId.PadAgent, null, async run =>
        {
            desk.Report("Loading the model…");
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(request.ModelPath).ConfigureAwait(false);
            desk.Report(null);
            int context = Math.Min(IdrakModelHost.ContextLength, lease.Model.MaxPositions);

            // Its own generator: the shared one of the chats would be held while the user decides.
            TextGenerator generator = lease.Model.CreateGenerator();
            using var watching = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
            Task watch = WatchPreparingAsync(desk, watching.Token);
            try
            {
                run.Report(55, "Working on the pad");
                var chat = new ChatGenerator(generator, lease.Model.ChatTemplate ?? new ChatMLTemplate());
                return await AskAsync(
                    chat, chat, Ai.Prompts.ComposeSystem(PadAgentTools.System).SystemPrompt, request, desk, FindAsync, context, preview, run.Token,
                    speed => Ai.Telemetry?.RecordGenerationMetrics(speed, lease.Name)).ConfigureAwait(false);
            }
            finally
            {
                await watching.CancelAsync().ConfigureAwait(false);
                await watch.ConfigureAwait(false);
                generator.ReleaseCache();
            }
        }, ct, hasOwnModel: request.ModelPath is not null);

        async Task<IReadOnlyList<Guid>> FindAsync(string query, int top, CancellationToken token) =>
            [.. (await search.SearchPassagesAsync(query, Hits, token, request.BoardId).ConfigureAwait(false)).Hits.Select(h => h.ItemId).Distinct()];
    }

    /// <summary>Runs one request with <paramref name="model"/>; <paramref name="chat"/> counts the tokens.</summary>
    public static async Task<AiResult<PadAgentReply>> AskAsync(
        IChatModel model, ChatGenerator chat, string system, PadAgentRequest request, IPadAgentDesk desk, Func<string, int, CancellationToken, Task<IReadOnlyList<Guid>>> find,
        int context, IProgress<string>? preview, CancellationToken ct, Action<double>? speed = null)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(request);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tools = new PadAgentTools(desk, find, (text, tokens) => IdrakChat.FitPrompt(chat.Generator.Tokenizer, string.Empty, text, tokens, 0), context / 4, stop);
        string prompt = await PromptAsync(tools, request, ct).ConfigureAwait(false);

        // Half of the context stays free for the tools' definitions, what they answer, and the reply.
        IdrakPadChatService.FittedChat fitted = IdrakPadChatService.Fit(chat, system, new PadChatRequest([], request.History, prompt, request.Think), context / 2);
        Conversation conversation = Conversation.For(model).Messages(fitted.Messages).Tools(tools.Registry()).MaxToolRounds(MaxToolRounds)
            .Think(request.Think).Options(ReplyOptions(request.Think, context)).Build();
        var written = new StringBuilder();
        try
        {
            if (IdrakChat.StartsInReasoning(chat, new ChatRequest([.. fitted.Messages, new ChatMessage("user", fitted.Prompt)], Think: request.Think)))
            {
                preview = null;
            }

            await foreach (ChatDelta piece in conversation.StreamAsync(fitted.Prompt, stop.Token).ConfigureAwait(false))
            {
                IdrakChat.Show(preview, written, piece.Content);
            }
        }
        catch (OperationCanceledException) when (tools.EndedBecause is not null && !ct.IsCancellationRequested)
        {
            return Ok(Stopped(), null, tools.EndedBecause);
        }

        ConversationReply reply = conversation.LastReply!;
        if (reply.Stats is { } stats)
        {
            speed?.Invoke(stats.TokensPerSecond);
        }

        AiResult<PadChatReply> read = IdrakPadChatService.ToReply(reply, fitted.Notice);
        string? unfinished = reply.ToolLimitReached ? $"The agent stops after {MaxToolRounds} steps. Ask again to go on." : null;
        return read.Value is { } answer ? Ok(answer.Answer, answer.Reasoning, Join(answer.Notice, unfinished))
            : tools.Made > 0 || unfinished is not null ? Ok(tools.Made > 0 ? Said("Done.", "تم.") : Stopped(), reply.Message.Thinking, Join(fitted.Notice, unfinished))
            : AiResult<PadAgentReply>.Fail(read.Message!);

        AiResult<PadAgentReply> Ok(string text, string? reasoning, string? notice) =>
            AiResult<PadAgentReply>.Ok(new PadAgentReply(text, string.IsNullOrWhiteSpace(reasoning) ? null : reasoning, notice, [.. tools.Shown]));

        string Stopped() => Said("I stopped here.", "توقفت هنا.");

        string Said(string english, string arabic) => ScriptDriftGuard.IsPrimarilyArabic(request.Question) ? arabic : english;
    }

    // The chosen cards first, as measured; a card the user wrote as “Title” is named with @, as it was chosen.
    private static async Task<string> PromptAsync(PadAgentTools tools, PadAgentRequest request, CancellationToken ct)
    {
        string question = request.Question.Trim();
        string mentioned = await tools.ShowAsync(request.Mentioned, ct).ConfigureAwait(false);
        string again = await tools.ShowAsync([.. request.Again.Except(request.Mentioned)], ct).ConfigureAwait(false);
        string cards = (mentioned.Length == 0 ? string.Empty : $"Mentioned cards:\n{mentioned}\n\n") + (again.Length == 0 ? string.Empty : $"Cards of the last request:\n{again}\n\n");
        foreach (string title in tools.TitlesOf(request.Mentioned))
        {
            question = question.Replace($"“{title}”", $"@{title}", StringComparison.Ordinal);
        }

        return cards.Length == 0 ? question : $"{cards}The user's request: {question}";
    }

    // Greedy when it answers at once; Qwen's advice for reasoning, with a fixed seed. No repeat penalty: an edit must copy text.
    private static GenerationOptions ReplyOptions(bool think, int context) => think
        ? new() { Temperature = 0.6f, TopK = 20, TopP = 0.95f, RepeatPenalty = 1f, Seed = 1, NumPredict = Math.Max(1536, context / 4), NumCtx = context, SlideContext = false, RepeatStop = 6 }
        : new() { Temperature = 0f, TopK = 1, TopP = 1f, RepeatPenalty = 1f, NumPredict = Math.Max(512, context / 4), NumCtx = context, SlideContext = false, RepeatStop = 6 };

    private static string? Join(params string?[] notices) => string.Join(' ', notices.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } all ? all : null;

    // Idrak counts the measurements it makes of a new model on this computer; while the count moves, that is what takes the time.
    private static async Task WatchPreparingAsync(IPadAgentDesk desk, CancellationToken ct)
    {
        long before = Backend.TuningMeasurements;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                long now = Backend.TuningMeasurements;
                desk.Report(now == before ? null : Preparing);
                before = now;
            }
        }
        catch (OperationCanceledException)
        {
            desk.Report(null);
        }
    }
}
