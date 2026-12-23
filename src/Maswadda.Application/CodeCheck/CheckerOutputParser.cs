using System.Globalization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>What the parser could read from a model reply.</summary>
public sealed record ParsedCheckerOutput(
    IReadOnlyList<CheckerSection> Sections,
    IReadOnlyList<CriterionVerdict> Criteria,
    IReadOnlyList<CodeLineRef> LineRefs,
    bool FollowedFormat,
    CheckVerdict? ModelOverall);

/// <summary>
/// Tolerant parser for tiny-model replies: strips think blocks and fences, reads "HEADING:" sections, "C1: PASS - reason
/// (L12)" verdict lines (also ✔/✖/⚠, yes/no, satisfied/not satisfied) and "path:line" / "L12" references.
/// </summary>
public static partial class CheckerOutputParser
{
    /// <summary>Removes &lt;think&gt; blocks, stray tags and (unless <paramref name="stripFence"/> is false) surrounding fences from a model reply.</summary>
    public static string Clean(string? reply, bool stripFence = true)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return string.Empty;
        }

        string text = ThinkBlockRegex().Replace(reply, string.Empty);
        text = text.Replace("<think>", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("</think>", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        string trimmed = text.Trim();
        if (stripFence && trimmed.StartsWith("```", StringComparison.Ordinal) && trimmed.EndsWith("```", StringComparison.Ordinal) && trimmed.Length > 6)
        {
            int firstNewLine = trimmed.IndexOf('\n');
            if (firstNewLine > 0)
            {
                trimmed = trimmed[(firstNewLine + 1)..^3].Trim();
            }
        }

        return trimmed;
    }

    /// <summary>Parses a reply for <paramref name="mode"/>; <paramref name="criteria"/> are the criteria that were asked about.</summary>
    public static ParsedCheckerOutput Parse(CheckerMode mode, string? reply, IReadOnlyList<string> criteria)
    {
        string text = Clean(reply);
        IReadOnlyList<CodeLineRef> refs = ExtractLineRefs(text);
        if (mode == CheckerMode.Validate)
        {
            return ParseValidation(text, criteria, refs);
        }

        var sections = new List<(string Heading, List<string> Items)>();
        (string Heading, List<string> Items)? current = null;
        bool followed = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match h = HeadingRegex().Match(line);
            if (h.Success)
            {
                string heading = CanonicalHeading(h.Groups["h"].Value);
                followed = true;
                current = sections.FirstOrDefault(s => s.Heading == heading) is { Heading: not null } existing
                    ? existing
                    : (heading, new List<string>());
                if (!sections.Any(s => s.Heading == heading))
                {
                    sections.Add(current.Value);
                }

                string rest = StripListMarker(h.Groups["rest"].Value.Trim());
                if (rest.Length > 0)
                {
                    current.Value.Items.Add(rest);
                }

                continue;
            }

            string item = StripListMarker(line);
            if (item.Length == 0)
            {
                continue;
            }

            if (current is null)
            {
                current = ("Summary", new List<string>());
                sections.Add(current.Value);
            }

            current.Value.Items.Add(item);
        }

        return new ParsedCheckerOutput(
            sections.Where(s => s.Items.Count > 0).Select(s => new CheckerSection(s.Heading, s.Items)).ToList(),
            [],
            refs,
            followed,
            null);
    }

    /// <summary>Extracts "path/file.ext:12", "file.ext(12)", "line 12" and "L12"/"L12-14" references.</summary>
    public static IReadOnlyList<CodeLineRef> ExtractLineRefs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var refs = new List<CodeLineRef>();
        foreach (Match m in FileLineRegex().Matches(text))
        {
            Add(refs, new CodeLineRef(m.Groups["file"].Value, ParseInt(m.Groups["line"].Value), OptionalInt(m.Groups["end"])));
        }

        foreach (Match m in BareLineRegex().Matches(text))
        {
            int line = ParseInt(m.Groups["line"].Value);
            if (!refs.Any(r => r.Line == line))
            {
                Add(refs, new CodeLineRef(null, line, OptionalInt(m.Groups["end"])));
            }
        }

        return refs;
    }

    private static ParsedCheckerOutput ParseValidation(string text, IReadOnlyList<string> criteria, IReadOnlyList<CodeLineRef> refs)
    {
        var found = new Dictionary<int, CriterionVerdict>();
        CheckVerdict? overall = null;
        bool followed = false;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Replace("**", string.Empty, StringComparison.Ordinal).Replace("__", string.Empty, StringComparison.Ordinal).Trim().Trim('*', '`').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match o = OverallRegex().Match(line);
            if (o.Success)
            {
                overall = MapVerdict(o.Groups["v"].Value);
                followed = true;
                continue;
            }

            Match m = CriterionLineRegex().Match(line);
            string verdictWord;
            string reason;
            if (m.Success)
            {
                verdictWord = m.Groups["v"].Value;
                reason = m.Groups["reason"].Value;
            }
            else
            {
                // Looser: "C2: The handler returns 404 - FAIL" (verdict word later in the line; needs the "C" prefix).
                m = LooseCriterionLineRegex().Match(line);
                Match word = m.Success ? VerdictWordRegex().Match(m.Groups["reason"].Value) : Match.Empty;
                if (!word.Success)
                {
                    continue;
                }

                verdictWord = word.Value;
                reason = m.Groups["reason"].Value.Remove(word.Index, word.Length);
            }

            int index = ParseInt(m.Groups["n"].Value);
            if (index < 1 || index > Math.Max(criteria.Count, 1) || found.ContainsKey(index))
            {
                continue;
            }

            CheckVerdict? verdict = MapVerdict(verdictWord);
            if (verdict is null)
            {
                continue;
            }

            followed = true;
            reason = reason.Trim().Trim('-', '–', ':', ' ', '*').Trim();
            IReadOnlyList<CodeLineRef> lines = ExtractLineRefs(reason);
            string criterion = index <= criteria.Count ? criteria[index - 1] : $"Criterion {index}";
            found[index] = new CriterionVerdict(index, criterion, verdict.Value, reason.Length == 0 ? "(no reason given)" : reason, lines);
        }

        var all = new List<CriterionVerdict>();
        for (int i = 1; i <= criteria.Count; i++)
        {
            all.Add(found.TryGetValue(i, out CriterionVerdict? v)
                ? v
                : new CriterionVerdict(i, criteria[i - 1], CheckVerdict.Unsure, "The model gave no verdict for this criterion.", []));
        }

        return new ParsedCheckerOutput([], all, refs, followed, overall);
    }

    /// <summary>Maps PASS/FAIL/UNSURE, ✔/✖/⚠, yes/no, satisfied/not satisfied and similar words to a verdict.</summary>
    public static CheckVerdict? MapVerdict(string word)
    {
        string w = word.Trim().Trim('*', '[', ']', '(', ')').ToUpperInvariant();
        return w switch
        {
            "PASS" or "PASSED" or "PASSES" or "YES" or "OK" or "MET" or "SATISFIED" or "TRUE" or "✔" or "✓" or "✅" or "☑" => CheckVerdict.Satisfied,
            "FAIL" or "FAILED" or "FAILS" or "NO" or "NOT MET" or "NOT SATISFIED" or "UNSATISFIED" or "FALSE" or "✖" or "✗" or "❌" or "✘" => CheckVerdict.NotSatisfied,
            "UNSURE" or "UNKNOWN" or "PARTIAL" or "PARTIALLY" or "UNCLEAR" or "MAYBE" or "N/A" or "⚠" or "⚠️" or "?" => CheckVerdict.Unsure,
            _ => null
        };
    }

    private static string CanonicalHeading(string heading)
    {
        string h = heading.Trim().ToUpperInvariant().Replace('_', ' ');
        return h switch
        {
            "SUMMARY" => "Summary",
            "STEPS" => "Steps",
            "INPUTS" => "Inputs",
            "OUTPUTS" => "Outputs",
            "SIDE EFFECTS" => "Side effects",
            "CAUSE" => "Cause",
            "EVIDENCE" => "Evidence",
            "FIXES" or "FIX" => "Suggested fixes",
            "REASON" => "Cause",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(h.ToLowerInvariant())
        };
    }

    private static string StripListMarker(string line) => ListMarkerRegex().Replace(line, string.Empty).Trim();

    private static void Add(List<CodeLineRef> refs, CodeLineRef r)
    {
        if (r.Line > 0 && !refs.Contains(r))
        {
            refs.Add(r);
        }
    }

    private static int ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

    private static int? OptionalInt(Group group) => group.Success && int.TryParse(group.Value, out int n) ? n : null;

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"^(?:#{1,4}\s*)?\**\s*(?<h>SUMMARY|STEPS|INPUTS?|OUTPUTS?|SIDE[ _]EFFECTS?|CAUSE|EVIDENCE|FIXES|FIX|REASON)\s*\**\s*:\s*\**\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\**\s*(?:OVERALL|VERDICT|RESULT)\s*\**\s*[:=-]\s*\**\s*(?<v>PASS(?:ED)?|FAIL(?:ED)?|UNSURE|UNKNOWN|PARTIAL|YES|NO|SATISFIED|NOT SATISFIED|✔|✓|✅|✖|✗|❌|⚠)", RegexOptions.IgnoreCase)]
    private static partial Regex OverallRegex();

    [GeneratedRegex(@"^(?:[-*•]\s*)?(?:C|Criterion\s*|#)?\s*(?<n>\d{1,2})\s*[:.)\]\-–]\s*\**\s*\[?(?<v>NOT\s+SATISFIED|NOT\s+MET|PASS(?:ED|ES)?|FAIL(?:ED|S)?|UNSURE|UNKNOWN|PARTIAL(?:LY)?|UNCLEAR|YES|NO|SATISFIED|MET|✔|✓|✅|☑|✖|✗|❌|✘|⚠️?)\]?\**(?<reason>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CriterionLineRegex();

    [GeneratedRegex(@"^(?:[-*•]\s*)?C(?<n>\d{1,2})\s*[:.)\-–]\s*(?<reason>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LooseCriterionLineRegex();

    [GeneratedRegex(@"\b(?:NOT\s+SATISFIED|PASS(?:ED|ES)?|FAIL(?:ED|S)?|UNSURE|SATISFIED)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VerdictWordRegex();

    [GeneratedRegex(@"(?<file>[\w./\\-]+\.(?:cs|py|js|jsx|ts|tsx|java|kt|rs|go|json|ya?ml|xaml|cpp|c|h)):(?<line>\d{1,6})(?:-(?<end>\d{1,6}))?", RegexOptions.IgnoreCase)]
    private static partial Regex FileLineRegex();

    [GeneratedRegex(@"\b(?:L|lines?\s+)(?<line>\d{1,6})(?:\s*[-–]\s*L?(?<end>\d{1,6}))?\b", RegexOptions.IgnoreCase)]
    private static partial Regex BareLineRegex();

    [GeneratedRegex(@"^(?:[-*•+]|\d{1,2}[.)])\s+")]
    private static partial Regex ListMarkerRegex();
}
