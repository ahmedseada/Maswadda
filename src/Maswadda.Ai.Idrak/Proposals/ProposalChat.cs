using Idrak.Abstraction.Generation;
using Idrak.Text;
using Idrak.Models;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>The loaded chat model of one proposal run: it answers, and says how much text fits one question.</summary>
public abstract class ProposalChat : IDisposable
{
    /// <param name="preview">Gets the answer so far while it is written; an empty text when it starts again.</param>
    public abstract Task<string> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview = null);

    /// <summary>The tokens left for the user's text beside <paramref name="system"/> and a reply of <paramref name="maxTokens"/>.</summary>
    public abstract int RoomFor(string system, int maxTokens);

    public abstract int CountTokens(string text);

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
internal sealed class LeasedProposalChat(ModelLease<PretrainedModel> lease, Func<PretrainedModel, string, string, string, int, IProgress<string>?, Task<string>> generate) : ProposalChat
{
    // The template's markers, the pad persona and the note of a second try (GenerateGuardedAsync) also take room.
    private const int Reserve = 160;

    private readonly ITokenizer _tokenizer = lease.Model.CreateGenerator().Tokenizer;

    public override Task<string> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview = null) =>
        generate(lease.Model, lease.Name, system, user, maxTokens, preview);

    public override int RoomFor(string system, int maxTokens)
    {
        int context = Math.Min(IdrakModelHost.ContextLength, lease.Model.MaxPositions);
        return Math.Max(32, context - Math.Min(maxTokens, context / 2) - CountTokens(system) - Reserve);
    }

    public override int CountTokens(string text) => _tokenizer.Encode(text).Count;

    protected override void Dispose(bool disposing) => lease.Dispose();
}
