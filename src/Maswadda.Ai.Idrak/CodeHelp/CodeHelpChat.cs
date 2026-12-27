using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;

namespace Maswadda.Ai.Idrak.CodeHelp;

/// <summary>The loaded model of one code help run: it answers, and says how much text fits one question.</summary>
public abstract class CodeHelpChat : IDisposable
{
    public abstract string Name { get; }

    /// <summary>False when Idrak found no chat template in the model: it then only continues the text and may not follow instructions.</summary>
    public abstract bool HasChatTemplate { get; }

    /// <summary>The tokens that the question and its answer share.</summary>
    public abstract int Context { get; }

    public abstract int CountTokens(string text);

    /// <summary>One answer and Idrak's reason for its end ("stop", "length").</summary>
    /// <param name="prefillChunk">Idrak's <c>GenerationOptions.PrefillChunk</c>; 0 leaves it to Idrak.</param>
    public abstract Task<(string Text, string? DoneReason)> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview, int prefillChunk = 0);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }
}

/// <summary>The user's own model, leased from Idrak's model host.</summary>
/// <param name="repeatStop">Idrak's <c>GenerationOptions.RepeatStop</c>; 0 leaves a loop to the length limit.</param>
internal sealed class LeasedCodeHelpChat(ModelLease<PretrainedModel> lease, IdrakAiContext ai, CancellationToken ct, int repeatStop = 0) : CodeHelpChat
{
    private const float Temperature = 0.15f; // as the Checker's code

    private readonly ITokenizer _tokenizer = lease.Model.CreateGenerator().Tokenizer;

    public override string Name { get; } = IdrakCodeCheckModel.ShortName(lease.Name);

    public override bool HasChatTemplate => lease.Model.ChatTemplate is not null;

    public override int Context => Math.Min(IdrakModelHost.ContextLength, lease.Model.MaxPositions);

    public override int CountTokens(string text) => _tokenizer.Encode(text).Count;

    public override async Task<(string Text, string? DoneReason)> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview, int prefillChunk = 0)
    {
        (string text, var stats, string? reason) = await IdrakChat
            .GenerateAsync(lease.Model, system, user, maxTokens, Temperature, IdrakModelHost.ContextLength, ct, repeatStop: repeatStop, preview: preview, prefillChunk: prefillChunk)
            .ConfigureAwait(false);
        if (stats is not null)
        {
            ai.Telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, lease.Name);
        }

        return (text, reason);
    }

    protected override void Dispose(bool disposing) => lease.Dispose();
}
