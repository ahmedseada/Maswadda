using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ai.Prompts;

namespace Maswadda.Application.Ports;

// The adapter base's single generation path routes this request through IAiPromptComposer, so the pad persona (L3.26)
// reaches every AI action.

/// <summary>
/// A free-form generation request on <see cref="IAiTextAssistant.GenerateAsync"/>. The adapter composes the final
/// prompt with <see cref="IAiPromptComposer"/>: pad persona, then <see cref="SystemPrompt"/>, then the context.
/// </summary>
public sealed record AiTextRequest(string Prompt)
{
    /// <summary>The task's own system prompt (format and rules). The persona is added around it, never replaces it.</summary>
    public string SystemPrompt { get; init; } = "You are a helpful, accurate assistant.";

    /// <summary>Optional context snippets (card texts) placed before the prompt.</summary>
    public IReadOnlyList<string> Context { get; init; } = [];

    /// <summary>How much of the persona applies; structured (JSON) tasks keep their own format.</summary>
    public AiPromptKind Kind { get; init; } = AiPromptKind.Prose;

    /// <summary>An explicit persona for this call. Null means "the active pad's persona" when <see cref="UsePadPersona"/> is true.</summary>
    public AiPersona? Persona { get; init; }

    /// <summary>False for parsers that must not be steered by a persona (e.g. the board command planner).</summary>
    public bool UsePadPersona { get; init; } = true;

    /// <summary>The reply must be JSON; the adapter repairs malformed JSON before returning it.</summary>
    public bool ExpectJson { get; init; }

    /// <summary>
    /// An installed chat model chosen for this one request (its folder or .gguf path); null uses the model chosen in
    /// Settings. Any size: Idrak decides how it runs on this machine.
    /// </summary>
    public string? ModelPath { get; init; }

    /// <summary>
    /// Lets a model that can reason do so before it answers: slower and more often right. The reasoning counts in
    /// <see cref="MaxTokens"/> and is not returned. Only with <see cref="ExpectJson"/>.
    /// </summary>
    public bool Think { get; init; }

    public int MaxTokens { get; init; } = 512;

    public float Temperature { get; init; } = 0.3f;

    /// <summary>Gets the text so far while it is written; with <see cref="ExpectJson"/> only the reasoning.</summary>
    public IProgress<string>? Preview { get; init; }

    /// <summary>Label shown in the operations progress list.</summary>
    public string OperationName { get; init; } = "Idrak Generate";
}

/// <summary>Whether the text model can run here, for "can run / can't run" messages before an AI action starts.</summary>
public sealed record AiTextModelStatus(bool CanRun, string? ModelName, string Message)
{
    public static AiTextModelStatus Unavailable(string message) => new(false, null, message);
}
