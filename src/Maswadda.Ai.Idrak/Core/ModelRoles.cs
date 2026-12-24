using Maswadda.Application.Ai;

namespace Maswadda.Ai.Idrak;

/// <summary>Which kind of model serves which slot. A vision-language model never serves a text slot.</summary>
public static class ModelRoles
{
    /// <summary>The roles a slot is served by.</summary>
    public static IdrakModelRole? RoleFor(AiModelSlot slot) => slot switch
    {
        AiModelSlot.Chat => IdrakModelRole.Chat,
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
