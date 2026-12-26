namespace Maswadda.Application.Ports;

/// <summary>The next message of a chat beside a pad.</summary>
/// <param name="Cards">The texts of the cards the user selected or chose with @.</param>
/// <param name="History">The conversation so far, oldest first.</param>
/// <param name="Think">Lets a reasoning model reason before it answers.</param>
/// <param name="ModelPath">The installed model to use, or null for the one from Settings.</param>
public sealed record PadChatRequest(
    IReadOnlyList<string> Cards, IReadOnlyList<ConversationTurnInput> History, string Prompt, bool Think, string? ModelPath = null);

/// <summary>A reply of the chat; <paramref name="Notice"/> says what the model could not read or finish, or is null.</summary>
public sealed record PadChatReply(string Answer, string? Reasoning, string? Notice);

/// <summary>Talks with the chat model about the selected cards. The caller keeps the conversation.</summary>
public interface IPadChatPort
{
    /// <summary>The part of the model's context that cards may fill; the rest is for the conversation and the reply.</summary>
    const double CardsShare = 0.5;

    /// <param name="preview">Gets the answer so far while it is written, never the reasoning.</param>
    Task<AiResult<PadChatReply>> ReplyAsync(PadChatRequest request, IProgress<string>? preview = null, CancellationToken ct = default);
}
