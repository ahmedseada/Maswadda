namespace Maswadda.Application.Ai.Personas;

/// <summary>Output language a persona asks the model to write in.</summary>
public enum AiPersonaLanguage
{
    /// <summary>Answer in the language of the input (the default).</summary>
    MatchInput = 0,

    Arabic = 1,

    English = 2
}

/// <summary>
/// A per-pad AI persona (L3.26, prompt form): a named prompt preset that every AI action on the pad sends as part of
/// its system prompt. Built-in presets ship with the app; custom ones are stored in <c>ai_personas</c>.
/// </summary>
public sealed record AiPersona
{
    public const int MaxNameLength = 60;
    public const int MaxInstructionsLength = 4000;
    public const int MaxShortFieldLength = 400;

    /// <summary>Stable id: <c>builtin.*</c> for built-in presets, a GUID string for custom ones.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>What the assistant should be and do on this pad ("You are a patient teacher…").</summary>
    public string Instructions { get; init; } = string.Empty;

    /// <summary>Short tone hint ("concise and direct", "warm, encouraging").</summary>
    public string? Tone { get; init; }

    public AiPersonaLanguage Language { get; init; } = AiPersonaLanguage.MatchInput;

    /// <summary>Output format hints ("short bullet points", "numbered steps with one example").</summary>
    public string? OutputFormat { get; init; }

    public bool IsBuiltIn { get; init; }

    /// <summary>True when the persona would add nothing to a prompt.</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Instructions)
        && string.IsNullOrWhiteSpace(Tone)
        && string.IsNullOrWhiteSpace(OutputFormat)
        && Language == AiPersonaLanguage.MatchInput;

    /// <summary>Writing system the persona's language implies ("Arabic" / "Latin"), for the script drift guard.</summary>
    public string? ExpectedScript => Language switch
    {
        AiPersonaLanguage.Arabic => "Arabic",
        AiPersonaLanguage.English => "Latin",
        _ => null
    };

    /// <summary>Returns null when the persona is valid, otherwise a user-facing reason.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Give the persona a name.";
        }

        if (Name.Trim().Length > MaxNameLength)
        {
            return $"The name is too long (at most {MaxNameLength} characters).";
        }

        if (Instructions.Length > MaxInstructionsLength)
        {
            return $"The instructions are too long (at most {MaxInstructionsLength} characters).";
        }

        if ((Tone?.Length ?? 0) > MaxShortFieldLength || (OutputFormat?.Length ?? 0) > MaxShortFieldLength)
        {
            return $"Tone and output format hints must be at most {MaxShortFieldLength} characters.";
        }

        return IsEmpty ? "Add instructions, a tone, a language or an output format, or choose “No persona”." : null;
    }

    /// <summary>Trims every text field so stored presets stay tidy.</summary>
    public AiPersona Normalized() => this with
    {
        Name = Name.Trim(),
        Instructions = Instructions.Trim(),
        Tone = string.IsNullOrWhiteSpace(Tone) ? null : Tone.Trim(),
        OutputFormat = string.IsNullOrWhiteSpace(OutputFormat) ? null : OutputFormat.Trim()
    };
}
