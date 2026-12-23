using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Idrak spatial conversation workflows:
/// Prompt-to-Spatial-Mind-Map Graph Generator via <c>JsonRepairs.Lenient</c> + <see cref="ChatJson"/> (L2.01),
/// Think-mode Reasoning Trace separation (L2.02), and Branching DAG Conversations via
/// <see cref="Conversation"/> + <see cref="ChatGenerator"/> prefix KV cache reuse (L2.03).
/// </summary>
public sealed class IdrakSpatialConversationService : ISpatialConversationPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakSpatialConversationService> _logger;
    private readonly IHardwareTelemetryPort? _telemetry;
    private readonly IAiPromptComposer _prompts;
    private readonly SemaphoreSlim _branchGate = new(1, 1);
    private TextGenerator? _branchGenerator;
    private PretrainedModel? _branchModel;
    private int _branchContext;

    public IdrakSpatialConversationService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakSpatialConversationService> logger,
        IHardwareTelemetryPort? telemetry = null,
        IAiPromptComposer? prompts = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _telemetry = telemetry;
        _prompts = prompts ?? AiPromptComposer.WithoutPersona;
    }

    /// <inheritdoc />
    public async Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(
        string prompt,
        int maxNodes = 8,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return AiResult<MindMapGraphResult>.Fail("Please enter a prompt to generate a mind map.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<MindMapGraphResult>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindTinyChatModel();
        if (modelInfo is null)
        {
            return AiResult<MindMapGraphResult>.NotConfigured("Idrak (no tiny local chat model, about 1B parameters or less, found)");
        }

        int cappedNodes = Math.Clamp(maxNodes, 2, 16);
        using IOperationHandle op = _operations.Begin("Idrak Mind-Map Generator", modelInfo.Name, 10);
        try
        {
            op.Report(25, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost
                .GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct)
                .ConfigureAwait(false);

            op.Report(55, "Generating spatial graph JSON");
            int ctx = Math.Min(4096, model.MaxPositions);
            TextGenerator generator = model.CreateGenerator(contextLength: ctx);
            generator.KeepCache = false;

            var chat = new ChatGenerator(generator, model.ChatTemplate ?? new ChatMLTemplate());
            string system = """
                You design spatial mind-map graphs. Respond with ONLY valid JSON matching:
                {"nodes":[{"key":"root","title":"...","content":"...","accent":"#3B82F6","type":"Text"}],"edges":[{"from":"root","to":"n2","label":"..."}]}
                Keep titles concise (<= 6 words) and match the user's language (Arabic or English).
                """;
            string user = $"Create a mind map with up to {cappedNodes} connected nodes for:\n{prompt.Trim()}";

            // Pad persona (L3.26): structured, so the JSON format above still wins over the persona's hints.
            system = _prompts.ComposeSystem(system, AiPromptKind.Structured).SystemPrompt;
            ChatMessage[] messages = [new("system", system), new("user", user)];

            Conversation conversation = Conversation.For(chat)
                .Messages(messages)
                .Think(false)
                .Options(new GenerationOptions
                {
                    Temperature = 0.25f,
                    TopK = 20,
                    TopP = 0.9f,
                    NumPredict = 1024,
                    NumCtx = ctx
                })
                .Build();

            ConversationReply reply = await conversation.ContinueAsync(ct).ConfigureAwait(false);
            if (reply.Stats is not null)
            {
                _telemetry?.RecordGenerationMetrics(reply.Stats.TokensPerSecond, modelInfo.Name);
            }

            MindMapGraphResult? parsed = RepairAndParseMindMapJson(reply.Message.Content, cappedNodes);
            if (parsed is null)
            {
                op.Fail("Could not parse mind-map JSON");
                return AiResult<MindMapGraphResult>.Fail("Model did not produce a valid mind-map JSON graph.");
            }

            op.Complete($"Generated {parsed.Nodes.Count} nodes, {parsed.Edges.Count} edges");
            return AiResult<MindMapGraphResult>.Ok(parsed);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Mind-map generation cancelled");
            return AiResult<MindMapGraphResult>.Fail("Mind-map generation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak GenerateMindMapGraphAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<MindMapGraphResult>.Fail($"Mind-map generation failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return AiResult<BranchedReplyResult>.Fail("Branch prompt cannot be empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiResult<BranchedReplyResult>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindTinyChatModel();
        if (modelInfo is null)
        {
            return AiResult<BranchedReplyResult>.NotConfigured("Idrak (no tiny local chat model, about 1B parameters or less, found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Branch Conversation", modelInfo.Name, 10);
        try
        {
            op.Report(25, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost
                .GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct)
                .ConfigureAwait(false);

            int ctx = Math.Min(8192, model.MaxPositions);
            await _branchGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // One generator kept across branch requests (KeepCache): sibling branches share their ancestor turns, so the
                // KV cache of that common prefix is reused and only each new branch's tokens are processed (L2.03).
                if (_branchGenerator is null || !ReferenceEquals(_branchModel, model) || _branchContext != ctx)
                {
                    _branchGenerator?.ReleaseCache();
                    _branchGenerator = model.CreateGenerator(contextLength: ctx);
                    _branchGenerator.KeepCache = true;
                    _branchModel = model;
                    _branchContext = ctx;
                }

                var chat = new ChatGenerator(_branchGenerator, model.ChatTemplate ?? new ChatMLTemplate());
                var history = new List<ChatMessage>();
                if (ancestorHistory is { Count: > 0 })
                {
                    foreach (ConversationTurnInput turn in ancestorHistory)
                    {
                        if (!string.IsNullOrWhiteSpace(turn.Content))
                        {
                            string role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                                ? "assistant"
                                : turn.Role.Equals("system", StringComparison.OrdinalIgnoreCase)
                                    ? "system"
                                    : "user";
                            history.Add(new ChatMessage(role, turn.Content, turn.Thinking));
                        }
                    }
                }

                op.Report(55, "Reasoning across ancestor branch");
                Conversation conversation = Conversation.For(chat)
                    .System(_prompts.ComposeSystem(
                        "You are a helpful spatial notebook assistant. Continue the thought thread clearly in the user's language (Arabic or English).").SystemPrompt)
                    .Messages(history)
                    .Think(enableThinking)
                    .Options(new GenerationOptions
                    {
                        Temperature = 0.35f,
                        TopK = 25,
                        TopP = 0.92f,
                        NumPredict = 1024,
                        NumCtx = ctx
                    })
                    .Build();

                ConversationReply reply = await conversation.SendAsync(prompt.Trim(), ct).ConfigureAwait(false);
                double tokPerSec = reply.Stats?.TokensPerSecond ?? 0.0;
                if (reply.Stats is not null)
                {
                    _telemetry?.RecordGenerationMetrics(tokPerSec, modelInfo.Name);
                }

                (string? reasoning, string answer) = SpatialGraphService.SplitReasoningTrace(
                    reply.Message.Content,
                    reply.Message.Thinking);

                if (string.IsNullOrWhiteSpace(answer) && !string.IsNullOrWhiteSpace(reasoning))
                {
                    answer = reasoning;
                    reasoning = null;
                }

                op.Complete("Branch reply ready");
                return string.IsNullOrWhiteSpace(answer)
                    ? AiResult<BranchedReplyResult>.Fail("Model returned an empty branch response.")
                    : AiResult<BranchedReplyResult>.Ok(new BranchedReplyResult(answer, reasoning, tokPerSec));
            }
            finally
            {
                _branchGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            op.Fail("Branch generation cancelled");
            return AiResult<BranchedReplyResult>.Fail("Branch generation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak GenerateBranchedReplyAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<BranchedReplyResult>.Fail($"Branch generation failed: {ex.Message}");
        }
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

        IdrakPluginBootstrapper.EnsureRegistered();
        JsonRepairResult? repaired = JsonRepairs.Parse(rawText, JsonRepairs.Lenient);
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
