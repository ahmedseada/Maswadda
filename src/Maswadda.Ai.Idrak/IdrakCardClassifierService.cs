using System.Text.Json.Nodes;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Semantic auto-tagger, accent colorizer and task classifier (L1.07) on the tier's chat model, with a keyword fallback
/// when no chat model is installed. The model's JSON is repaired with <see cref="JsonRepairs"/>.
/// </summary>
public sealed class IdrakCardClassifierService : IdrakAiServiceBase, ICardClassifierPort
{
    public IdrakCardClassifierService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public Task<AiResult<CardClassificationResult>> ClassifyCardAsync(string title, string? textContent, CancellationToken ct = default)
    {
        string combined = string.IsNullOrWhiteSpace(textContent) ? title ?? string.Empty : $"{title}\n{textContent}";
        if (string.IsNullOrWhiteSpace(combined))
        {
            return Task.FromResult(AiResult<CardClassificationResult>.Fail("The card has no text to classify."));
        }

        return RunAsync(AiFeatureId.AutoTag, title, async run =>
        {
            if (run.Model is null)
            {
                CardClassificationResult byKeywords = ParseClassification(string.Empty, combined);
                return AiResult<CardClassificationResult>.Ok(byKeywords with { Reason = "keyword match (no chat model installed)" });
            }

            string raw = await run.ChatAsync(
                """
                Classify the user's note into exactly ONE category: Task, Decision, Risk, Idea, or Reference.
                Return ONLY a JSON object: {"category":"Task|Decision|Risk|Idea|Reference","reason":"short 4-8 word reason"}.
                """,
                combined.Length > 2500 ? combined[..2500] : combined,
                maxTokens: 96,
                temperature: 0.1f,
                personaKind: AiPromptKind.Structured).ConfigureAwait(false);
            return AiResult<CardClassificationResult>.Ok(ParseClassification(raw, combined));
        }, ct);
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
