using System.Text;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The shared fill-in-the-middle path: prompt in the coder's own FIM format (<see cref="FillInMiddleFormats"/>), one
/// transient generator, ended at the format's stop tokens, and the output cleaned (<see cref="ModelOutputCleaner.CleanFim"/>). Used by
/// code completion (IdrakTextAssistant) and the model arena's FIM runs, so both measure the same thing.
/// </summary>
public static class IdrakFim
{
    /// <summary>The FIM prompt for <paramref name="model"/>, or null when its tokenizer has no fill-in-the-middle tokens.</summary>
    public static IFillInMiddlePrompt? Prompt(PretrainedModel model, string prefix, string suffix)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Tokenizer is IPretrainedTokenizer tokenizer && FillInMiddleFormats.Detect(tokenizer, IdrakFamilies.FillInMiddle) is { } format
            ? format.Create(new FillInMiddleContext(tokenizer, prefix ?? string.Empty, suffix ?? string.Empty))
            : null;
    }

    /// <summary>Generation options for <paramref name="prompt"/> (its stop tokens) with the given sampling.</summary>
    public static GenerationOptions Options(IFillInMiddlePrompt prompt, float temperature, int maxTokens, int contextLength) =>
        FillInMiddleFormats.Options(prompt, new GenerationOptions
        {
            Temperature = temperature,
            TopK = temperature <= 0f ? 1 : 20,
            TopP = temperature <= 0f ? 1f : 0.95f,
            RepeatPenalty = 1.05f,
            NumPredict = maxTokens,
            NumCtx = contextLength
        });

    /// <summary>Runs one FIM generation on a transient generator (its cache released afterwards).</summary>
    public static async Task<(string Text, GenerationStats Stats)> GenerateOnceAsync(
        PretrainedModel model,
        string prompt,
        GenerationOptions options,
        CancellationToken ct,
        IProgress<string>? preview = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        TextGenerator transient = model.CreateGenerator();
        try
        {
            return await StreamAsync(transient, prompt, options, preview, ct).ConfigureAwait(false);
        }
        finally
        {
            transient.ReleaseCache();
        }
    }

    /// <summary>One FIM generation on <paramref name="generator"/>; <paramref name="preview"/> gets the cleaned text so far.</summary>
    internal static async Task<(string Text, GenerationStats Stats)> StreamAsync(
        TextGenerator generator, string prompt, GenerationOptions options, IProgress<string>? preview, CancellationToken ct)
    {
        var text = new StringBuilder();
        GenerationStats? stats = null;
        await foreach (GenerationChunk chunk in generator.StreamAsync(prompt, options, ct).ConfigureAwait(false))
        {
            text.Append(chunk.Text);
            stats = chunk.Stats ?? stats;
            if (chunk.Text.Length > 0)
            {
                preview?.Report(ModelOutputCleaner.CleanFim(text.ToString()));
            }
        }

        return (text.ToString(), stats ?? throw new InvalidOperationException("Generation ended without a final chunk."));
    }
}
