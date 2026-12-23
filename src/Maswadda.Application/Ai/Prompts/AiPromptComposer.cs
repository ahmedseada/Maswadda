using System.Text;
using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Ai.Prompts;

/// <summary>How much of a persona applies to a task.</summary>
public enum AiPromptKind
{
    /// <summary>Free text (summary, rewrite, chat): instructions, tone, language and format hints all apply.</summary>
    Prose = 0,

    /// <summary>JSON or another fixed format: format hints are dropped and the task's format wins.</summary>
    Structured = 1,

    /// <summary>The task fixes the output language (translation, "formal Arabic" rewrite): the persona's language is dropped.</summary>
    LanguageFixed = 2
}

/// <summary>The final prompt an adapter sends to the model.</summary>
public sealed record AiComposedPrompt(string SystemPrompt, string UserPrompt, string? ExpectedScript, AiPersona? AppliedPersona);

// WAVE2-MERGE: E1's shared Idrak adapter base should own prompt assembly. If it adds its own composer, keep this
// interface as the single entry point (or replace the implementation behind it) so persona + task + context are
// composed the same way by every L1/L2/L3 service.

/// <summary>
/// The ONE place prompts are assembled: pad persona + task system prompt + context. Every AI adapter calls it so all
/// AI actions compose prompts the same way.
/// </summary>
public interface IAiPromptComposer
{
    /// <summary>Composes a full request (system prompt, context and user prompt).</summary>
    AiComposedPrompt Compose(AiTextRequest request);

    /// <summary>Wraps an existing task system prompt with the active pad persona.</summary>
    AiComposedPrompt ComposeSystem(string taskSystemPrompt, AiPromptKind kind = AiPromptKind.Prose);
}

/// <summary>Default <see cref="IAiPromptComposer"/>: reads the active pad persona from <see cref="IAiPersonaContext"/>.</summary>
public sealed class AiPromptComposer : IAiPromptComposer
{
    private const int MaxContextSnippetChars = 1500;
    private const int MaxContextSnippets = 8;

    private readonly IAiPersonaContext? _personaContext;

    public AiPromptComposer(IAiPersonaContext? personaContext = null)
    {
        _personaContext = personaContext;
    }

    /// <summary>A composer with no pad persona (tests, tools that run outside a pad).</summary>
    public static AiPromptComposer WithoutPersona { get; } = new();

    /// <inheritdoc />
    public AiComposedPrompt Compose(AiTextRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiPersona? persona = request.Persona ?? (request.UsePadPersona ? _personaContext?.ActivePersona : null);
        string system = BuildSystemPrompt(request.SystemPrompt, persona, request.Kind);
        string user = BuildUserPrompt(request.Prompt, request.Context);
        return new AiComposedPrompt(system, user, ExpectedScriptFor(persona, request.Kind), Applied(persona));
    }

    /// <inheritdoc />
    public AiComposedPrompt ComposeSystem(string taskSystemPrompt, AiPromptKind kind = AiPromptKind.Prose)
    {
        AiPersona? persona = _personaContext?.ActivePersona;
        return new AiComposedPrompt(
            BuildSystemPrompt(taskSystemPrompt, persona, kind),
            string.Empty,
            ExpectedScriptFor(persona, kind),
            Applied(persona));
    }

    /// <summary>
    /// Persona block first, then the task under "Task:". Small models follow the last instructions most, so the task's
    /// format rules stay last and win over the persona's hints.
    /// </summary>
    public static string BuildSystemPrompt(string taskSystemPrompt, AiPersona? persona, AiPromptKind kind)
    {
        string task = (taskSystemPrompt ?? string.Empty).Trim();
        string block = BuildPersonaBlock(persona, kind);
        if (block.Length == 0)
        {
            return task;
        }

        return task.Length == 0 ? block : $"{block}\n\nTask:\n{task}";
    }

    /// <summary>The persona's part of a system prompt (empty for no persona).</summary>
    public static string BuildPersonaBlock(AiPersona? persona, AiPromptKind kind)
    {
        if (persona is null || persona.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append("Persona: ").Append(persona.Name.Trim()).Append('.');
        if (!string.IsNullOrWhiteSpace(persona.Instructions))
        {
            sb.Append('\n').Append(persona.Instructions.Trim());
        }

        if (!string.IsNullOrWhiteSpace(persona.Tone))
        {
            sb.Append("\nTone: ").Append(persona.Tone.Trim()).Append('.');
        }

        string? language = kind == AiPromptKind.LanguageFixed ? null : LanguageRule(persona.Language, kind);
        if (language is not null)
        {
            sb.Append('\n').Append(language);
        }

        if (kind == AiPromptKind.Prose && !string.IsNullOrWhiteSpace(persona.OutputFormat))
        {
            sb.Append("\nPreferred format: ").Append(persona.OutputFormat.Trim()).Append('.');
        }

        sb.Append(kind switch
        {
            AiPromptKind.Structured => "\nThe required output format in the task below always takes precedence over the persona.",
            AiPromptKind.LanguageFixed => "\nKeep the output language the task below asks for.",
            _ => "\nIf the task below requires a specific format, follow the task."
        });

        return sb.ToString();
    }

    /// <summary>The user prompt with context snippets placed before it.</summary>
    public static string BuildUserPrompt(string prompt, IReadOnlyList<string>? context)
    {
        string body = (prompt ?? string.Empty).Trim();
        List<string> snippets = (context ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Take(MaxContextSnippets)
            .Select(s => s.Trim())
            .Select(s => s.Length > MaxContextSnippetChars ? s[..MaxContextSnippetChars] + "…" : s)
            .ToList();

        if (snippets.Count == 0)
        {
            return body;
        }

        var sb = new StringBuilder("Context:\n");
        foreach (string snippet in snippets)
        {
            sb.Append("---\n").Append(snippet).Append('\n');
        }

        sb.Append("---\n\n").Append(body);
        return sb.ToString();
    }

    private static string? LanguageRule(AiPersonaLanguage language, AiPromptKind kind) => (language, kind) switch
    {
        (AiPersonaLanguage.Arabic, AiPromptKind.Structured) => "Write any free-text values in Arabic.",
        (AiPersonaLanguage.English, AiPromptKind.Structured) => "Write any free-text values in English.",
        (AiPersonaLanguage.Arabic, _) => "Language: always answer in Arabic, even when the input is in another language.",
        (AiPersonaLanguage.English, _) => "Language: always answer in English, even when the input is in another language.",
        _ => null
    };

    private static string? ExpectedScriptFor(AiPersona? persona, AiPromptKind kind) =>
        kind == AiPromptKind.LanguageFixed || persona is null || persona.IsEmpty ? null : persona.ExpectedScript;

    private static AiPersona? Applied(AiPersona? persona) => persona is null || persona.IsEmpty ? null : persona;
}
