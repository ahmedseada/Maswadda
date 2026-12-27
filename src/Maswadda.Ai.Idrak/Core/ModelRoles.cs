using Maswadda.Application.Ai;

namespace Maswadda.Ai.Idrak;

/// <summary>Which kind of model serves which slot. A vision-language model never serves a text slot.</summary>
public static class ModelRoles
{
    /// <summary>Whether a model of <paramref name="role"/> can serve <paramref name="slot"/>.</summary>
    public static bool Serves(IdrakModelRole role, AiModelSlot slot) =>
        slot == AiModelSlot.CodeHelp ? role is IdrakModelRole.Chat or IdrakModelRole.Coding : RoleFor(slot) == role;

    /// <summary>Whether <paramref name="slot"/> uses the chat model until the user chooses one for it.</summary>
    public static bool FollowsChat(AiModelSlot slot) => slot is AiModelSlot.CodeHelp or AiModelSlot.PadAgent;

    /// <summary>The one role a slot is served by; null for <see cref="AiModelSlot.CodeHelp"/>, which has two (<see cref="Serves"/>).</summary>
    public static IdrakModelRole? RoleFor(AiModelSlot slot) => slot switch
    {
        AiModelSlot.Chat or AiModelSlot.PadAgent => IdrakModelRole.Chat,
        AiModelSlot.Coder => IdrakModelRole.Coding,
        AiModelSlot.Embedding => IdrakModelRole.Embedding,
        AiModelSlot.Speech => IdrakModelRole.SpeechWhisper,
        AiModelSlot.LineOcr => IdrakModelRole.LineOcrCrnn,
        AiModelSlot.SpeechSynthesis => IdrakModelRole.SpeechVits,
        AiModelSlot.Denoise => IdrakModelRole.Denoiser,
        _ => null
    };

    /// <summary>The slot a role serves (None for roles no feature uses).</summary>
    public static AiModelSlot SlotFor(IdrakModelRole role) => role switch
    {
        IdrakModelRole.Chat => AiModelSlot.Chat,
        IdrakModelRole.Coding => AiModelSlot.Coder,
        IdrakModelRole.Embedding => AiModelSlot.Embedding,
        IdrakModelRole.SpeechWhisper => AiModelSlot.Speech,
        IdrakModelRole.LineOcrCrnn => AiModelSlot.LineOcr,
        IdrakModelRole.SpeechVits => AiModelSlot.SpeechSynthesis,
        IdrakModelRole.Denoiser => AiModelSlot.Denoise,
        _ => AiModelSlot.None
    };
}
