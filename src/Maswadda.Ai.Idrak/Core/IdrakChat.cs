using System.Text;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The one way Maswadda generates chat text: Idrak's own cache and context, the prompt trimmed with the
/// model's own tokenizer so prompt and reply fit, and the cache released after each call.
/// </summary>
public static class IdrakChat
{
    // Room for the chat template's own tokens (role markers, the generation prompt).
    private const int TemplateReserve = 48;

    /// <summary>
    /// Generates one reply to <paramref name="system"/> + <paramref name="user"/>, with Idrak's reason for its end ("stop",
    /// "length", or "repetition" when <paramref name="repeatStop"/>, <see cref="GenerationOptions.RepeatStop"/>, ended a loop).
    /// <paramref name="preview"/> gets the answer so far as Idrak streams it; the returned text is the one to keep.
    /// <paramref name="think"/> is <see cref="ChatRequest.Think"/>: the reasoning counts in <paramref name="maxTokens"/> and is not returned.
    /// <paramref name="prefillChunk"/> is <see cref="GenerationOptions.PrefillChunk"/>; 0 leaves it to Idrak.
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
        int repeatStop = 0,
        IProgress<string>? preview = null,
        bool think = false,
        int prefillChunk = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        int ctx = Math.Max(256, Math.Min(contextLength, model.MaxPositions));
        int reply = Math.Clamp(maxTokens, 16, ctx / 2);
        TextGenerator generator = model.CreateGenerator();
        string fitted = FitPrompt(generator.Tokenizer, system, user, ctx, reply);
        var options = new GenerationOptions
        {
            Temperature = temperature,
            TopK = temperature <= 0f ? 1 : 20,
            TopP = temperature <= 0f ? 1f : 0.95f,
            RepeatPenalty = repeatPenalty,
            RepeatStop = repeatStop,
            NumPredict = reply,
            NumCtx = ctx,
            PrefillChunk = prefillChunk,
            Stop = stop ?? []
        };

        try
        {
            if (model.ChatTemplate is not null)
            {
                var chat = new ChatGenerator(generator, model.ChatTemplate);
                var request = new ChatRequest([new ChatMessage("system", system), new ChatMessage("user", fitted)], Think: think, Options: options);
                IProgress<string>? shown = StartsInReasoning(chat, request) ? null : preview;
                var answer = new StringBuilder();
                ChatChunk? response = null;
                await foreach (ChatChunk chunk in chat.StreamAsync(request, ct).ConfigureAwait(false))
                {
                    response = chunk;
                    Show(shown, answer, chunk.Delta.Content);
                }

                return (StripThinking(response?.Message?.Content ?? string.Empty), response?.Stats, response?.DoneReason);
            }

            var text = new StringBuilder();
            GenerationChunk? last = null;
            await foreach (GenerationChunk chunk in generator.StreamAsync($"{system}\n\n{fitted}\n\nResponse:\n", options, ct).ConfigureAwait(false))
            {
                last = chunk;
                Show(preview, text, chunk.Text);
            }

            return (StripThinking(text.ToString()), last?.Stats, last?.DoneReason);
        }
        finally
        {
            generator.ReleaseCache();
        }
    }

    /// <summary>
    /// True when the template itself opens the reasoning block at the end of the prompt. Idrak splits reasoning from the
    /// answer only when the reply opens the block, so such a reply is not previewed.
    /// </summary>
    public static bool StartsInReasoning(ChatGenerator chat, ChatRequest request) =>
        chat.RenderPrompt(request).TrimEnd().EndsWith(chat.Template.ThinkTags.Open, StringComparison.Ordinal);

    /// <summary>Adds a streamed piece of the answer and shows the answer so far.</summary>
    internal static void Show(IProgress<string>? preview, StringBuilder answer, string piece)
    {
        answer.Append(piece);
        if (piece.Length > 0)
        {
            preview?.Report(StripThinking(answer.ToString()));
        }
    }

    /// <summary>
    /// <paramref name="user"/> cut (with the tokenizer, from the end) so that system + user + the reply fit
    /// <paramref name="contextLength"/> tokens. Idrak cuts a long prompt at its start, which would drop the instructions.
    /// </summary>
    public static string FitPrompt(ITokenizer tokenizer, string system, string user, int contextLength, int replyTokens)
    {
        ArgumentNullException.ThrowIfNull(tokenizer);
        user ??= string.Empty;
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
