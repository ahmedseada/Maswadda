using System.Text.Json.Nodes;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Semantic auto-tagger, accent colorizer and task classifier (L1.07) on the user's chat model. The model's JSON is
/// repaired with <see cref="JsonRepairs"/>. Only the model chooses: without one, or without a readable answer, no card is tagged.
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
            string raw = await run.ChatAsync(
                """
                Classify the user's note into exactly ONE category: Task, Decision, Risk, Idea, or Reference.
                Return ONLY a JSON object: {"category":"Task|Decision|Risk|Idea|Reference","reason":"short 4-8 word reason"}.
                """,
                combined.Length > 2500 ? combined[..2500] : combined,
                maxTokens: 96,
                temperature: 0.1f,
                personaKind: AiPromptKind.Structured).ConfigureAwait(false);
            return ParseClassification(raw) is { } tag
                ? AiResult<CardClassificationResult>.Ok(tag)
                : AiResult<CardClassificationResult>.Fail("The model did not answer with a category, so the card was not tagged. Try again, or choose another chat model in Settings → AI & Models.");
        }, ct);
    }

    /// <summary>The category the model chose, or null when its answer holds none. Nothing is guessed here.</summary>
    public static CardClassificationResult? ParseClassification(string raw)
    {
        if (JsonRepairs.Parse(raw)?.Json is not JsonObject answer
            || TextOf(answer["category"]) is not { } name
            || !Enum.TryParse(name, ignoreCase: true, out CardSemanticCategory category)
            || !Enum.IsDefined(category))
        {
            return null;
        }

        return MapCategory(category, TextOf(answer["reason"]) ?? "Chosen by the model");
    }

    private static string? TextOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    public static CardClassificationResult MapCategory(CardSemanticCategory category, string reason) =>
        category switch
        {
            CardSemanticCategory.Task => new(category, IsTask: true, "#10B981", "#10B981", null, reason),
            CardSemanticCategory.Decision => new(category, IsTask: false, CardClassificationResult.DecisionColorHex, CardClassificationResult.DecisionColorHex, null, reason),
            CardSemanticCategory.Risk => new(category, IsTask: false, "#F43F5E", "#F43F5E", null, reason),
            CardSemanticCategory.Reference => new(category, IsTask: false, "#0EA5E9", "#0EA5E9", null, reason),
            _ => new(CardSemanticCategory.Idea, IsTask: false, "#8B5CF6", "#8B5CF6", null, reason)
        };
}
