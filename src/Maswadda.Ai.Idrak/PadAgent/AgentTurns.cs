using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;

namespace Maswadda.Ai.Idrak.PadAgent;

/// <summary>
/// The agent's model for one request, as the <see cref="IChatModel"/> its <see cref="Conversation"/> asks. Between two replies,
/// while a tool runs, the conversation needs nothing of the model: it can then be let go for the model of the chat, and is loaded
/// again when the conversation goes on. Two loaded models gave wrong answers on an 8 GB card (R5).
/// </summary>
internal sealed class AgentTurns(Func<Task<ModelLease<PretrainedModel>>> lease, Func<CancellationToken, Task> unloadOthers, AgentStages stages, int? context = null) : IChatModel, IDisposable
{
    private ModelLease<PretrainedModel>? _lease;
    private ChatGenerator? _chat;
    private ITokenizer? _tokenizer;

    /// <summary>Its own generator: the shared one of the chats would be held while the user decides.</summary>
    public ChatGenerator Chat => _chat ?? throw new InvalidOperationException("The agent's model is not loaded now.");

    public string Name { get; private set; } = string.Empty;

    public int MaxPositions { get; private set; }

    public int Context => Math.Min(context ?? IdrakModelHost.ContextLength, MaxPositions);

    public IReadOnlySet<string> PartKinds { get; private set; } = ChatParts.TextOnly;

    public SamplingSettings? RecommendedSampling { get; private set; }

    /// <summary>The tokens of a text, also while the model is let go.</summary>
    public int Count(string text) => _tokenizer!.Encode(text).Count;

    public async Task LoadAsync()
    {
        if (_lease is null)
        {
            stages.Set("Loading the model…");
            _lease = await lease().ConfigureAwait(false);
            stages.Set(null);
        }

        _chat = new ChatGenerator(_lease.Model.CreateGenerator(), _lease.Model.ChatTemplate ?? new ChatMLTemplate());
        IChatModel model = _chat;
        (Name, MaxPositions, _tokenizer, PartKinds, RecommendedSampling) = (_lease.Name, _lease.Model.MaxPositions, _chat.Generator.Tokenizer, model.PartKinds, model.RecommendedSampling);
    }

    /// <summary>Gives back the memory of the conversation, and with <paramref name="keepsModel"/> false the model too.</summary>
    public void LetGo(bool keepsModel)
    {
        _chat?.Generator.ReleaseCache();
        _chat = null;
        if (!keepsModel)
        {
            _lease?.Dispose();
            _lease = null;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_chat is null)
        {
            if (_lease is null)
            {
                await unloadOthers(cancellationToken).ConfigureAwait(false);
            }

            await LoadAsync().ConfigureAwait(false);
        }

        await foreach (ChatChunk chunk in Chat.StreamAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    public void Dispose() => LetGo(keepsModel: false);
}

/// <summary>What takes time now: the step of the request, or Idrak's one-time preparing of a model, which goes before it.</summary>
internal sealed class AgentStages(Action<string?> report)
{
    private volatile string? _step;

    public void Set(string? step)
    {
        _step = step;
        report(step);
    }

    public void ReportPreparing(string? preparing) => report(preparing ?? _step);
}
