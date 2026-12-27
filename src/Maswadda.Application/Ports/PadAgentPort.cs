using Maswadda.Application.PadAgent;

namespace Maswadda.Application.Ports;

/// <summary>A request to the agent of a Chat card.</summary>
/// <param name="BoardId">The only pad it may read and change.</param>
/// <param name="Mentioned">The cards the user chose.</param>
/// <param name="Again">The cards the last request changed: "make it blue" means one of them.</param>
/// <param name="History">The conversation so far, oldest first.</param>
/// <param name="Think">Lets a reasoning model reason before it answers.</param>
/// <param name="ModelPath">The installed model this card uses, or null for the one from Settings.</param>
/// <param name="WriterPath">The installed model of the chat, which writes, translates, summarizes and explains; null for the one from Settings.</param>
public sealed record PadAgentRequest(
    Guid BoardId,
    IReadOnlyList<Guid> Mentioned,
    IReadOnlyList<Guid> Again,
    IReadOnlyList<ConversationTurnInput> History,
    string Question,
    bool Think,
    string? ModelPath = null,
    string? WriterPath = null);

/// <summary>What the agent said at the end. <paramref name="Read"/> are the cards the model was given.</summary>
public sealed record PadAgentReply(string Answer, string? Reasoning, string? Notice, IReadOnlyList<Guid> Read)
{
    /// <summary>What a search found on other pads.</summary>
    public IReadOnlyList<AgentFound> Elsewhere { get; init; } = [];
}

/// <summary>A card on another pad.</summary>
public sealed record AgentFound(AgentPadName Pad, Guid Card, string Title);

/// <summary>The app's side of a request: the pad, the user's yes or no, and the change itself. Called from any thread.</summary>
public interface IPadAgentDesk
{
    /// <summary>The cards as they are now.</summary>
    Task<AgentPad> ReadAsync(CancellationToken ct);

    /// <summary>Shows the change and waits for the user; false when the user does not want it.</summary>
    Task<bool> AskAsync(AgentChange change, CancellationToken ct);

    /// <summary>Makes a change the user said yes to. Returns null, or why it was not made (a card is no longer as it was shown).</summary>
    Task<string?> ApplyAsync(AgentChange change, CancellationToken ct);

    /// <summary>What takes time now, for the user; null when the model is writing.</summary>
    void Report(string? stage);
}

/// <summary>Works on one pad with a chat model: it reads, and asks before every change.</summary>
public interface IPadAgentPort
{
    /// <param name="preview">Gets the answer so far while it is written, never the reasoning.</param>
    Task<AiResult<PadAgentReply>> RunAsync(PadAgentRequest request, IPadAgentDesk desk, IProgress<string>? preview = null, CancellationToken ct = default);
}
