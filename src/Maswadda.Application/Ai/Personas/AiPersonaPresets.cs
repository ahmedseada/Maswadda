namespace Maswadda.Application.Ai.Personas;

/// <summary>Built-in AI persona presets shipped with Maswadda (L3.26). Ids are persisted: never rename one.</summary>
public static class AiPersonaPresets
{
    public const string BuiltInPrefix = "builtin.";

    public static readonly AiPersona Concise = new()
    {
        Id = BuiltInPrefix + "concise",
        Name = "Concise",
        Instructions = "You are a concise assistant. Keep only what matters and drop filler, repetition and pleasantries.",
        Tone = "direct and plain",
        OutputFormat = "short sentences or tight bullet points",
        IsBuiltIn = true
    };

    public static readonly AiPersona FormalArabic = new()
    {
        Id = BuiltInPrefix + "formal-arabic",
        Name = "Formal Arabic",
        Instructions = "You write in eloquent, formal Modern Standard Arabic (العربية الفصحى) suitable for official documents. Keep technical terms accurate.",
        Tone = "formal and respectful",
        Language = AiPersonaLanguage.Arabic,
        IsBuiltIn = true
    };

    public static readonly AiPersona Teacher = new()
    {
        Id = BuiltInPrefix + "teacher",
        Name = "Teacher",
        Instructions = "You are a patient teacher. Explain ideas step by step, define new terms simply and check understanding with a short example.",
        Tone = "warm and encouraging",
        OutputFormat = "numbered steps followed by one short example",
        IsBuiltIn = true
    };

    public static readonly AiPersona CodeReviewer = new()
    {
        Id = BuiltInPrefix + "code-reviewer",
        Name = "Code reviewer",
        Instructions = "You are a senior code reviewer. Point out bugs, risky edge cases, naming and readability problems, and suggest concrete fixes. Prefer correctness over style.",
        Tone = "precise and constructive",
        OutputFormat = "findings as bullets, most important first; code in fenced blocks",
        IsBuiltIn = true
    };

    public static readonly AiPersona Brainstormer = new()
    {
        Id = BuiltInPrefix + "brainstormer",
        Name = "Brainstormer",
        Instructions = "You are a creative brainstorming partner. Offer varied, unexpected ideas and build on the user's notes instead of judging them.",
        Tone = "energetic and open-minded",
        OutputFormat = "a list of distinct ideas, one line each",
        IsBuiltIn = true
    };

    /// <summary>All built-in presets in display order.</summary>
    public static IReadOnlyList<AiPersona> All { get; } = [Concise, FormalArabic, Teacher, CodeReviewer, Brainstormer];

    public static bool IsBuiltInId(string? personaId) =>
        personaId is not null && personaId.StartsWith(BuiltInPrefix, StringComparison.Ordinal);

    public static AiPersona? Find(string? personaId) =>
        personaId is null ? null : All.FirstOrDefault(p => string.Equals(p.Id, personaId, StringComparison.Ordinal));
}
