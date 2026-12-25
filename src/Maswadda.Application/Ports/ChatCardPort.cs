namespace Maswadda.Application.Ports;

/// <summary>A card with its text as it is now.</summary>
public sealed record ChatCardText(Guid ItemId, string Title, string Text);

/// <summary>The next question of a Chat card.</summary>
/// <param name="BoardId">The pad the cards are searched on.</param>
/// <param name="Mentioned">The cards the user chose. When there are any, no other card is read.</param>
/// <param name="Again">The cards the last answer used: a follow-up sees them again.</param>
/// <param name="Searchable">The cards of the pad that may be found; null asks the model alone.</param>
/// <param name="History">The conversation so far, oldest first.</param>
/// <param name="Think">Lets a reasoning model reason before it answers.</param>
/// <param name="ModelPath">The installed model this card uses, or null for the one from Settings.</param>
public sealed record ChatCardRequest(
    Guid BoardId,
    IReadOnlyList<ChatCardText> Mentioned,
    IReadOnlyList<ChatCardText> Again,
    IReadOnlySet<Guid>? Searchable,
    IReadOnlyList<ConversationTurnInput> History,
    string Question,
    bool Think,
    string? ModelPath = null);

/// <summary>A card the model read. <paramref name="Number"/> is its [n] in the answer.</summary>
public sealed record ChatCardSource(int Number, Guid ItemId, bool IsCited);

/// <summary>An answer; <paramref name="Notice"/> says what was not read or finished, or is null.</summary>
public sealed record ChatCardReply(string Answer, string? Reasoning, string? Notice, IReadOnlyList<ChatCardSource> Sources);

/// <summary>Talks with a chat model about the cards of one pad. The caller keeps the conversation.</summary>
public interface IChatCardPort
{
    /// <param name="preview">Gets the answer so far while it is written, never the reasoning.</param>
    Task<AiResult<ChatCardReply>> ReplyAsync(ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default);
}
