using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The one way Maswadda generates chat text: an int8 KV cache, the tier's context length, the prompt trimmed with the
/// model's own tokenizer so prompt and reply fit, and the cache released after each call.
/// </summary>
public static class IdrakChat
{
    // Room for the chat template's own tokens (role markers, the generation prompt).
    private const int TemplateReserve = 48;

    /// <summary>
    /// Generates one reply to <paramref name="system"/> + <paramref name="user"/>, with Idrak's reason for its end ("stop",
    /// "length", or "repetition" when <paramref name="repeatStop"/>, <see cref="GenerationOptions.RepeatStop"/>, ended a loop).
    /// </summary>
    public static async Task<(string Text, GenerationStats? Stats, string? DoneReason)> GenerateAsync(
        PretrainedModel model,
        string system,
        string user,
        int maxTokens,
        float temperature,
        int contextLength,
        CancellationToken ct,
        IReadOnlyList<string>? stop = null,
        float repeatPenalty = 1.05f,
        int repeatStop = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        int ctx = Math.Max(256, Math.Min(contextLength, model.MaxPositions));
        int reply = Math.Clamp(maxTokens, 16, ctx / 2);
        string fitted = FitPrompt(model.Tokenizer, system, user, ctx, reply);
        TextGenerator generator = model.CreateGenerator(IdrakModelHost.CacheFormat, ctx);
        // Off on purpose: a kept cache holds the whole context while idle (121 MB for Qwen3-0.6B at 2048 tokens), and
        // consecutive calls share only a short system prompt.
        generator.KeepCache = false;
        var options = new GenerationOptions
        {
            Temperature = temperature,
            TopK = temperature <= 0f ? 1 : 20,
            TopP = temperature <= 0f ? 1f : 0.95f,
            RepeatPenalty = repeatPenalty,
            RepeatStop = repeatStop,
            NumPredict = reply,
            NumCtx = ctx,
            Stop = stop ?? []
        };

        try
        {
            if (model.ChatTemplate is not null)
            {
                var chat = new ChatGenerator(generator, model.ChatTemplate);
                var request = new ChatRequest([new ChatMessage("system", system), new ChatMessage("user", fitted)], Think: false, Options: options);
                ChatChunk response = await chat.ChatAsync(request, ct).ConfigureAwait(false);
                return (StripThinking(response.Message?.Content ?? string.Empty), response.Stats, response.DoneReason);
            }

            var (text, doneReason, stats) = await generator.GenerateAsync($"{system}\n\n{fitted}\n\nResponse:\n", options, ct).ConfigureAwait(false);
            return (StripThinking(text), stats, doneReason);
        }
        finally
        {
            generator.ReleaseCache();
        }
    }

    /// <summary>
    /// <paramref name="user"/> cut (with the tokenizer, from the end) so that system + user + the reply fit
    /// <paramref name="contextLength"/> tokens; character-based when there is no tokenizer.
    /// </summary>
    public static string FitPrompt(ITokenizer? tokenizer, string system, string user, int contextLength, int replyTokens)
    {
        user ??= string.Empty;
        if (tokenizer is null)
        {
            int maxChars = Math.Max(256, (contextLength - replyTokens) * 3);
            return user.Length <= maxChars ? user : user[..maxChars] + "\n…[truncated]";
        }

        int budget = contextLength - replyTokens - tokenizer.Encode(system ?? string.Empty).Count - TemplateReserve;
        if (budget <= 16)
        {
            budget = 16;
        }

        IReadOnlyList<int> ids = tokenizer.Encode(user);
        if (ids.Count <= budget)
        {
            return user;
        }

        return tokenizer.Decode(ids.Take(budget - 8)) + "\n…[truncated]";
    }

    /// <summary>Removes a reasoning block (&lt;think&gt;…&lt;/think&gt;, or a stray closing tag) from a reply.</summary>
    public static string StripThinking(string text) => ModelOutputCleaner.StripThinking(text);
}
