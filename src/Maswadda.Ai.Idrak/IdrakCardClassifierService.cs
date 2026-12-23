using System.Text.Json.Nodes;
using Idrak.Models;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak semantic auto-tagger, accent colorizer, and task classifier (L1.07).
/// Classifies cards into <see cref="CardSemanticCategory"/> via JSON output repaired with <see cref="JsonRepairs"/>.
/// </summary>
public sealed class IdrakCardClassifierService : ICardClassifierPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakCardClassifierService> _logger;
    private readonly IHardwareTelemetryPort? _telemetry;
    private readonly IAiPromptComposer _prompts;

    public IdrakCardClassifierService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakCardClassifierService> logger,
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
    public async Task<AiResult<CardClassificationResult>> ClassifyCardAsync(
        string title,
        string? textContent,
        CancellationToken ct = default)
    {
        string combined = string.IsNullOrWhiteSpace(textContent) ? title : $"{title}\n{textContent}";
        if (string.IsNullOrWhiteSpace(combined))
        {
            return AiResult<CardClassificationResult>.Fail("Card has no text to classify.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<CardClassificationResult>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindChatModel();
        if (modelInfo is null)
        {
            return AiResult<CardClassificationResult>.NotConfigured("Idrak (no local chat/text model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Auto-Classify", title, 10);
        try
        {
            op.Report(35, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(
                modelInfo.Path,
                IdrakWorkloadKind.Text,
                isTinyOrFim: false,
                ct).ConfigureAwait(false);

            op.Report(65, "Classifying card");
            string systemPrompt = """
                Classify the user's note into exactly ONE category: Task, Decision, Risk, Idea, or Reference.
                Return ONLY a JSON object: {"category":"Task|Decision|Risk|Idea|Reference","reason":"short 4-8 word reason"}.
                """;
            string userPrompt = combined.Length > 2500 ? combined[..2500] : combined;

            string raw = await IdrakTextAssistant.GenerateChatTextAsync(
                model,
                _prompts.ComposeSystem(systemPrompt, AiPromptKind.Structured).SystemPrompt,
                userPrompt,
                maxTokens: 96,
                temperature: 0.1f,
                draft: null,
                stats => _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, modelInfo.Name),
                ct).ConfigureAwait(false);

            CardClassificationResult mapped = ParseClassification(raw, combined);
            op.Complete($"Classified as {mapped.Category}");
            return AiResult<CardClassificationResult>.Ok(mapped);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Classification cancelled");
            return AiResult<CardClassificationResult>.Fail("Card classification was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak ClassifyCardAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<CardClassificationResult>.Fail($"Classification failed: {ex.Message}");
        }
    }

    internal static CardClassificationResult ParseClassification(string raw, string sourceText)
    {
        CardSemanticCategory category = CardSemanticCategory.Idea;
        string reason = "Classified from card content";

        try
        {
            JsonRepairResult? repaired = JsonRepairs.Get(JsonRepairs.Lenient).Repair(raw);
            if (repaired?.Json is JsonObject obj)
            {
                string? catRaw = (string?)obj["category"];
                if (!string.IsNullOrWhiteSpace(catRaw) && Enum.TryParse(catRaw.Trim(), ignoreCase: true, out CardSemanticCategory parsed))
                {
                    category = parsed;
                }

                string? parsedReason = (string?)obj["reason"];
                if (!string.IsNullOrWhiteSpace(parsedReason))
                {
                    reason = parsedReason.Trim();
                }

                return MapCategory(category, reason);
            }
        }
        catch
        {
            // Fall through to keyword heuristic on raw response.
        }

        string probe = $"{raw} {sourceText}";
        if (probe.Contains("task", StringComparison.OrdinalIgnoreCase)
            || probe.Contains("todo", StringComparison.OrdinalIgnoreCase)
            || probe.Contains("مهمة", StringComparison.Ordinal))
        {
            category = CardSemanticCategory.Task;
        }
        else if (probe.Contains("risk", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("blocker", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("مخاطر", StringComparison.Ordinal))
        {
            category = CardSemanticCategory.Risk;
        }
        else if (probe.Contains("decision", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("approved", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("قرار", StringComparison.Ordinal))
        {
            category = CardSemanticCategory.Decision;
        }
        else if (probe.Contains("reference", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("doc", StringComparison.OrdinalIgnoreCase)
                 || probe.Contains("مرجع", StringComparison.Ordinal))
        {
            category = CardSemanticCategory.Reference;
        }

        return MapCategory(category, reason);
    }

    public static CardClassificationResult MapCategory(CardSemanticCategory category, string reason) =>
        category switch
        {
            CardSemanticCategory.Task => new(category, IsTask: true, "#10B981", "#10B981", null, reason),
            CardSemanticCategory.Decision => new(category, IsTask: false, "#3B82F6", "#3B82F6", null, reason),
            CardSemanticCategory.Risk => new(category, IsTask: false, "#F43F5E", "#F43F5E", null, reason),
            CardSemanticCategory.Reference => new(category, IsTask: false, "#0EA5E9", "#0EA5E9", null, reason),
            _ => new(CardSemanticCategory.Idea, IsTask: false, "#8B5CF6", "#8B5CF6", null, reason)
        };
}
