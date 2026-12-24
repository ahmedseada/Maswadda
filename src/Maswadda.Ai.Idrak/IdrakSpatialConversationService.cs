using System.Text;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ai;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Idrak spatial conversation workflows:
/// Prompt-to-Spatial-Mind-Map Graph Generator via <c>JsonRepairs.Lenient</c> + <see cref="ChatJson"/> (L2.01),
/// Think-mode Reasoning Trace separation (L2.02), and Branching DAG Conversations via
/// <see cref="Conversation"/> + <see cref="ChatGenerator"/> prefix KV cache reuse (L2.03).
/// </summary>
public sealed class IdrakSpatialConversationService : IdrakAiServiceBase, ISpatialConversationPort, IDisposable
{
    private readonly SemaphoreSlim _branchGate = new(1, 1);
    private TextGenerator? _branchGenerator;
    private PretrainedModel? _branchModel;

    public IdrakSpatialConversationService(IdrakAiContext ai)
        : base(ai)
    {
        Ai.Host.ModelUnloaded += OnModelUnloaded;
    }

    /// <inheritdoc />
    public Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(string prompt, int maxNodes = 8, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return Task.FromResult(AiResult<MindMapGraphResult>.Fail("Enter a prompt to generate a mind map."));
        }

        int cappedNodes = Math.Clamp(maxNodes, 2, 16);
        return RunAsync(AiFeatureId.MindMap, null, async run =>
        {
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync().ConfigureAwait(false);
            run.Report(55, "Generating the graph");
            string system = """
                You design spatial mind-map graphs. Respond with ONLY valid JSON matching:
                {"nodes":[{"key":"root","title":"...","content":"...","accent":"#3B82F6","type":"Text"}],"edges":[{"from":"root","to":"n2","label":"..."}]}
                Keep titles concise (<= 6 words) and match the user's language (Arabic or English).
                """;
            system = Ai.Prompts.ComposeSystem(system, AiPromptKind.Structured).SystemPrompt;
            string raw = await GenerateAsync(lease.Model, lease.Name, system,
                $"Create a mind map with up to {cappedNodes} connected nodes for:\n{prompt.Trim()}", 768, 0.25f, run.Token).ConfigureAwait(false);
            MindMapGraphResult? parsed = RepairAndParseMindMapJson(raw, cappedNodes);
            return parsed is null
                ? AiResult<MindMapGraphResult>.Fail("The model did not produce a valid mind-map graph; try a shorter prompt.")
                : AiResult<MindMapGraphResult>.Ok(parsed);
        }, ct);
    }

    /// <inheritdoc />
    public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking = true,
        CancellationToken ct = default) =>
        GenerateBranchedReplyAsync(ancestorHistory, prompt, enableThinking, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking,
        IProgress<string>? preview,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return Task.FromResult(AiResult<BranchedReplyResult>.Fail("The branch prompt is empty."));
        }

        return RunAsync(AiFeatureId.BranchReply, null, async run =>
        {
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync().ConfigureAwait(false);
            PretrainedModel model = lease.Model;
            int ctx = Math.Min(IdrakModelHost.ContextLength, model.MaxPositions);
            return await WithGeneratorAsync(model, async generator =>
            {
                var chat = new ChatGenerator(generator, model.ChatTemplate ?? new ChatMLTemplate());
                List<ChatMessage> history =
                [
                    .. (ancestorHistory ?? [])
                        .Where(t => !string.IsNullOrWhiteSpace(t.Content))
                        .Select(t => new ChatMessage(
                            t.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant"
                                : t.Role.Equals("system", StringComparison.OrdinalIgnoreCase) ? "system" : "user",
                            t.Content,
                            t.Thinking))
                ];

                run.Report(55, "Continuing the thread");
                Conversation conversation = Conversation.For(chat)
                    .System(Ai.Prompts.ComposeSystem("You are a helpful spatial notebook assistant. Continue the thought thread clearly in the user's language (Arabic or English).").SystemPrompt)
                    .Messages(history)
                    .Think(enableThinking)
                    .Options(ReplyOptions(ctx, 512))
                    .Build();

                IAsyncEnumerable<ChatDelta> pieces = conversation.StreamAsync(prompt.Trim(), run.Token);
                if (IdrakChat.StartsInReasoning(chat, new ChatRequest([.. conversation.Messages], Think: enableThinking)))
                {
                    preview = null;
                }

                var written = new StringBuilder();
                await foreach (ChatDelta piece in pieces.ConfigureAwait(false))
                {
                    IdrakChat.Show(preview, written, piece.Content);
                }

                ConversationReply reply = conversation.LastReply!;
                double tokPerSec = reply.Stats?.TokensPerSecond ?? 0.0;
                if (reply.Stats is not null)
                {
                    Ai.Telemetry?.RecordGenerationMetrics(tokPerSec, lease.Name);
                }

                (string? reasoning, string answer) = SpatialGraphService.SplitReasoningTrace(reply.Message.Content, reply.Message.Thinking);
                if (string.IsNullOrWhiteSpace(answer) && !string.IsNullOrWhiteSpace(reasoning))
                {
                    (answer, reasoning) = (reasoning, null);
                }

                return string.IsNullOrWhiteSpace(answer)
                    ? AiResult<BranchedReplyResult>.Fail("The model returned an empty reply.")
                    : AiResult<BranchedReplyResult>.Ok(new BranchedReplyResult(answer, reasoning, tokPerSec));
            }, run.Token).ConfigureAwait(false);
        }, ct);
    }

    /// <summary>The sampling of a reply in a conversation.</summary>
    internal static GenerationOptions ReplyOptions(int context, int maxTokens) =>
        new() { Temperature = 0.35f, TopK = 25, TopP = 0.92f, NumPredict = maxTokens, NumCtx = context };

    /// <summary>
    /// Runs <paramref name="use"/> with the one generator kept per loaded model, one conversation at a time. Replies that share
    /// their first turns (sibling branches, the next message of a chat) reuse the KV cache of the common prefix, so only the new
    /// tokens are processed (L2.03).
    /// </summary>
    internal async Task<T> WithGeneratorAsync<T>(PretrainedModel model, Func<TextGenerator, Task<T>> use, CancellationToken ct)
    {
        await _branchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_branchGenerator is null || !ReferenceEquals(_branchModel, model))
            {
                _branchGenerator?.ReleaseCache();
                _branchGenerator = model.CreateGenerator();
                _branchModel = model;
            }

            return await use(_branchGenerator).ConfigureAwait(false);
        }
        finally
        {
            _branchGate.Release();
        }
    }

    private void OnModelUnloaded(string path)
    {
        if (_branchModel is null || !_branchGate.Wait(TimeSpan.FromSeconds(1)))
        {
            return;
        }

        try
        {
            _branchGenerator?.ReleaseCache();
            _branchGenerator = null;
            _branchModel = null;
        }
        finally
        {
            _branchGate.Release();
        }
    }

    public void Dispose()
    {
        Ai.Host.ModelUnloaded -= OnModelUnloaded;
        _branchGenerator?.ReleaseCache();
        _branchGenerator = null; // the container disposes this once per port it is registered under
        _branchGate.Dispose();
    }

    /// <summary>
    /// Repairs raw model JSON output using <see cref="JsonRepairs.Lenient"/> (<c>Idrak.Text.LenientJsonRepair</c>)
    /// and extracts a validated <see cref="MindMapGraphResult"/>.
    /// </summary>
    public static MindMapGraphResult? RepairAndParseMindMapJson(string rawText, int maxNodes = 12)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        JsonRepairResult? repaired = JsonRepairs.Parse(rawText);
        if (repaired?.Json is null)
        {
            return null;
        }

        if (repaired.Json is JsonArray arr)
        {
            // Wrap bare node array into {"nodes": [...]} automatically.
            var wrapped = new JsonObject { ["nodes"] = arr.DeepClone() };
            return SpatialGraphService.ExtractMindMapFromJsonNode(wrapped, repaired.Repaired, maxNodes);
        }

        return SpatialGraphService.ExtractMindMapFromJsonNode(repaired.Json, repaired.Repaired, maxNodes);
    }

    /// <summary>Serializes a conversation history using Idrak's <see cref="ChatJson.Transcript"/> format.</summary>
    public static JsonObject ExportTranscriptJson(
        IReadOnlyList<ConversationTurnInput> turns,
        bool? enableThinking = null)
    {
        var messages = turns
            .Select(t => new ChatMessage(t.Role, t.Content, t.Thinking))
            .ToArray();
        return ChatJson.Transcript(messages, think: enableThinking);
    }
}
