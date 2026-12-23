using Maswadda.Application.Models;
namespace Maswadda.Application.CodeCheck;

/// <summary>What the checker does with a packet. It never modifies code in any mode.</summary>
public enum CheckerMode
{
    /// <summary>What the code does, step by step, with inputs, outputs and side effects.</summary>
    Explain = 0,

    /// <summary>The likely cause of the error with file:line evidence, and suggested fixes.</summary>
    Diagnose = 1,

    /// <summary>Whether the code satisfies the task and acceptance criteria, per criterion.</summary>
    Validate = 2
}

/// <summary>Validation verdict: ✔ satisfied, ✖ not satisfied, ⚠ unsure.</summary>
public enum CheckVerdict
{
    Satisfied = 0,
    NotSatisfied = 1,
    Unsure = 2
}

/// <summary>A reference to a code line ("src/Foo.cs:42" or "L12" inside a snippet).</summary>
public sealed record CodeLineRef(string? File, int Line, int? EndLine = null)
{
    public override string ToString()
    {
        string lines = EndLine is int end && end != Line ? $"{Line}-{end}" : Line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return File is null ? $"L{lines}" : $"{File}:{lines}";
    }
}

/// <summary>Verdict for one acceptance criterion.</summary>
public sealed record CriterionVerdict(
    int Index,
    string Criterion,
    CheckVerdict Verdict,
    string Reason,
    IReadOnlyList<CodeLineRef> Lines);

/// <summary>A headed list in a checker result ("Steps", "Evidence", "Suggested fixes"...).</summary>
public sealed record CheckerSection(string Heading, IReadOnlyList<string> Items);

/// <summary>Result of one checker run.</summary>
public sealed record CheckerResult(
    CheckerMode Mode,
    string Headline,
    CheckVerdict? Verdict,
    IReadOnlyList<CheckerSection> Sections,
    IReadOnlyList<CriterionVerdict> Criteria,
    IReadOnlyList<CodeLineRef> Evidence,
    bool UsedModel,
    string? ModelName,
    AiModelTier Tier,
    string EngineNote,
    string? ConfidenceNote,
    string? RawModelOutput)
{
    /// <summary>The items of the section titled <paramref name="heading"/> (empty when absent).</summary>
    public IReadOnlyList<string> SectionItems(string heading) =>
        Sections.FirstOrDefault(s => string.Equals(s.Heading, heading, StringComparison.OrdinalIgnoreCase))?.Items ?? [];
}

/// <summary>Glyphs and labels for verdicts and modes.</summary>
public static class CheckerText
{
    public static string Glyph(CheckVerdict verdict) => verdict switch
    {
        CheckVerdict.Satisfied => "✔",
        CheckVerdict.NotSatisfied => "✖",
        _ => "⚠"
    };

    public static string Label(CheckVerdict verdict) => verdict switch
    {
        CheckVerdict.Satisfied => "satisfied",
        CheckVerdict.NotSatisfied => "not satisfied",
        _ => "unsure"
    };

    public static string ModeLabel(CheckerMode mode) => mode switch
    {
        CheckerMode.Explain => "Explain",
        CheckerMode.Diagnose => "Diagnose",
        _ => "Validate"
    };

    /// <summary>Overall verdict: any ✖ → not satisfied, all ✔ → satisfied, otherwise unsure.</summary>
    public static CheckVerdict Combine(IReadOnlyList<CriterionVerdict> criteria)
    {
        if (criteria.Count == 0)
        {
            return CheckVerdict.Unsure;
        }

        if (criteria.Any(c => c.Verdict == CheckVerdict.NotSatisfied))
        {
            return CheckVerdict.NotSatisfied;
        }

        return criteria.All(c => c.Verdict == CheckVerdict.Satisfied) ? CheckVerdict.Satisfied : CheckVerdict.Unsure;
    }
}
