using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>A file path mentioned in free text ("src/Foo.cs:42", "Foo.cs(12,5)", "app.py line 7").</summary>
public sealed record FileMention(string Path, int? Line);

/// <summary>The labelled sections, code and leftover prose found in a piece of task text.</summary>
public sealed record ParsedTaskText(
    string? Goal,
    IReadOnlyList<string> Constraints,
    IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<CodeSnippet> Snippets,
    string Notes,
    IReadOnlyList<FileMention> FileMentions);

/// <summary>
/// Model-free parser for task text: fenced and unfenced code, "Goal:" / "Constraints:" / "Acceptance criteria:"
/// sections (Markdown headings or "Label:" lines with bullets), task-list items, "must not" rules and file mentions.
/// Error and stack-trace lines are skipped here; <see cref="StackTraceParser"/> reads them.
/// </summary>
public static partial class CodeTaskTextParser
{
    private enum Section
    {
        None,
        Goal,
        Constraints,
        Criteria
    }

    /// <summary>Parses <paramref name="text"/>. <paramref name="cardId"/> tags extracted snippets with their card.</summary>
    public static ParsedTaskText Parse(string? text, Guid? cardId = null, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ParsedTaskText(null, [], [], [], string.Empty, []);
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var snippets = new List<CodeSnippet>();

        // 1. Fenced code blocks.
        string withoutFences = FenceRegex().Replace(normalized, m =>
        {
            string code = m.Groups["code"].Value.TrimEnd('\n');
            if (code.Trim().Length > 0)
            {
                string tag = CodeLanguageDetector.Normalize(m.Groups["lang"].Value);
                string language = tag == CodeLanguageDetector.PlainText ? CodeLanguageDetector.Detect(code) : tag;
                // A fenced block that is only a stack trace or log is an error, not code.
                if (!(language == CodeLanguageDetector.PlainText && StackTraceParser.Parse(code).Count > 0))
                {
                    snippets.Add(new CodeSnippet(code, language, title, cardId));
                    return "\n";
                }

                return "\n" + code + "\n";
            }

            return "\n";
        });

        // 2. Drop error/stack-trace lines (and Python source/caret lines that follow frames).
        string[] lines = withoutFences.Split('\n');
        var kept = new List<string>(lines.Length);
        bool afterPythonFrame = false;
        foreach (string line in lines)
        {
            if (StackTraceParser.IsTraceLine(line))
            {
                afterPythonFrame = line.TrimStart().StartsWith("File \"", StringComparison.Ordinal);
                kept.Add(string.Empty);
                continue;
            }

            if (afterPythonFrame && (line.StartsWith(' ') || line.StartsWith('\t')))
            {
                kept.Add(string.Empty);
                continue;
            }

            afterPythonFrame = false;
            if (CaretLineRegex().IsMatch(line))
            {
                kept.Add(string.Empty);
                continue;
            }

            kept.Add(line);
        }

        // 3. Sections, task items and rules.
        string? goal = null;
        var goalLines = new List<string>();
        var constraints = new List<string>();
        var criteria = new List<string>();
        var prose = new List<string>();
        Section section = Section.None;
        int sectionItems = 0;

        foreach (string raw in kept)
        {
            string line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                // A blank line ends a section once it has content (a heading may be followed by one blank line).
                if (section != Section.None && sectionItems > 0)
                {
                    section = Section.None;
                }

                prose.Add(string.Empty);
                continue;
            }

            Match label = LabelRegex().Match(line);
            if (label.Success && (label.Groups["hash"].Success || label.Groups["colon"].Success || label.Groups["rest"].Value.Trim().Length == 0))
            {
                section = ClassifyLabel(label.Groups["label"].Value);
                sectionItems = 0;
                string rest = StripEmphasis(label.Groups["rest"].Value);
                if (rest.Length > 0)
                {
                    AddToSection(section, rest, goalLines, constraints, criteria);
                    sectionItems++;
                }

                continue;
            }

            Match task = TaskItemRegex().Match(line);
            if (task.Success)
            {
                string item = task.Groups["text"].Value.Trim();
                if (section == Section.Constraints)
                {
                    constraints.Add(item);
                }
                else
                {
                    criteria.Add(item);
                }

                continue;
            }

            if (section != Section.None)
            {
                Match bullet = BulletRegex().Match(line);
                string item = bullet.Success ? bullet.Groups["text"].Value.Trim() : line.Trim();
                if (section == Section.Goal || bullet.Success || !CodeLanguageDetector.LooksLikeCodeLine(line))
                {
                    AddToSection(section, item, goalLines, constraints, criteria);
                    sectionItems++;
                    continue;
                }

                section = Section.None;
            }

            string plain = BulletRegex().Match(line) is { Success: true } b ? b.Groups["text"].Value.Trim() : line.Trim();
            if (RuleRegex().IsMatch(plain))
            {
                constraints.Add(plain);
                continue;
            }

            prose.Add(line);
        }

        if (goalLines.Count > 0)
        {
            goal = string.Join(' ', goalLines).Trim();
        }

        // 4. Unfenced code in the leftover prose.
        string notes = ExtractUnfencedCode(prose, snippets, cardId, title);

        // 5. File mentions (outside stack traces, which the trace parser handles).
        var mentions = new List<FileMention>();
        foreach (string line in kept)
        {
            foreach (Match m in FileMentionRegex().Matches(line))
            {
                string path = m.Groups["file"].Value.Trim('`', '\'', '"', '(', ')');
                if (path.Contains("://", StringComparison.Ordinal))
                {
                    continue;
                }

                string lineText = m.Groups["l1"].Success ? m.Groups["l1"].Value : m.Groups["l2"].Success ? m.Groups["l2"].Value : m.Groups["l3"].Value;
                int? lineNo = int.TryParse(lineText, out int n) ? n : null;
                if (!mentions.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase) && x.Line == lineNo))
                {
                    mentions.Add(new FileMention(path, lineNo));
                }
            }
        }

        return new ParsedTaskText(
            goal,
            Dedupe(constraints),
            Dedupe(criteria),
            snippets,
            notes,
            mentions);
    }

    /// <summary>Parses task-list card rows ("[ ] item", "[x] item", "- [ ] item", plain lines) into items.</summary>
    public static IReadOnlyList<string> ParseTaskListItems(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var items = new List<string>();
        foreach (string raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match task = TaskItemRegex().Match(line);
            string item = task.Success ? task.Groups["text"].Value.Trim() : BulletRegex().Match(line) is { Success: true } b ? b.Groups["text"].Value.Trim() : line;
            if (item.Length > 0)
            {
                items.Add(item);
            }
        }

        return Dedupe(items);
    }

    private static string ExtractUnfencedCode(List<string> prose, List<CodeSnippet> snippets, Guid? cardId, string? title)
    {
        string all = string.Join('\n', prose).Trim('\n');
        if (all.Trim().Length == 0)
        {
            return string.Empty;
        }

        List<string> nonBlankLines = prose.Where(l => l.Trim().Length > 0).ToList();
        if (nonBlankLines.Count >= 2 && CodeLanguageDetector.CodeLikelihood(all) >= 0.6
            && CodeLanguageDetector.LooksLikeCodeLine(nonBlankLines[0]) && CodeLanguageDetector.LooksLikeCodeLine(nonBlankLines[^1]))
        {
            snippets.Add(new CodeSnippet(all, CodeLanguageDetector.Detect(all), title, cardId));
            return string.Empty;
        }

        // Runs of >= 3 consecutive code-like lines (blank lines inside a run are allowed).
        var notes = new StringBuilder();
        var run = new List<string>();
        int codeLinesInRun = 0;

        void FlushRun()
        {
            if (codeLinesInRun >= 3)
            {
                string code = string.Join('\n', run).Trim('\n');
                snippets.Add(new CodeSnippet(code, CodeLanguageDetector.Detect(code), title, cardId));
            }
            else
            {
                foreach (string l in run)
                {
                    notes.Append(l).Append('\n');
                }
            }

            run.Clear();
            codeLinesInRun = 0;
        }

        foreach (string line in prose)
        {
            if (CodeLanguageDetector.LooksLikeCodeLine(line) || (run.Count > 0 && (line.Trim().Length == 0 || line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t'))))
            {
                run.Add(line);
                if (line.Trim().Length > 0)
                {
                    codeLinesInRun++;
                }

                continue;
            }

            FlushRun();
            notes.Append(line).Append('\n');
        }

        FlushRun();
        return CollapseBlankLines(notes.ToString()).Trim();
    }

    private static string CollapseBlankLines(string text) => MultiBlankRegex().Replace(text, "\n\n");

    private static Section ClassifyLabel(string label)
    {
        string l = label.ToLowerInvariant();
        if (l.StartsWith("constraint", StringComparison.Ordinal) || l is "rules" or "restrictions" or "limitations" or "non-goals" or "guidelines")
        {
            return Section.Constraints;
        }

        if (l is "goal" or "task" or "objective" or "aim" or "request" or "problem" or "feature" or "story" or "user story" or "summary" or "issue" or "bug")
        {
            return Section.Goal;
        }

        return Section.Criteria;
    }

    private static void AddToSection(Section section, string item, List<string> goal, List<string> constraints, List<string> criteria)
    {
        if (item.Length == 0)
        {
            return;
        }

        switch (section)
        {
            case Section.Goal:
                goal.Add(item);
                break;
            case Section.Constraints:
                constraints.Add(item);
                break;
            case Section.Criteria:
                criteria.Add(item);
                break;
        }
    }

    private static string StripEmphasis(string value) => value.Trim().Trim('*', '_').Trim();

    private static IReadOnlyList<string> Dedupe(List<string> items) =>
        items.Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"^[ \t]*(?:```|~~~)[ \t]*(?<lang>[\w#+.\-]*)[^\n]*\n(?<code>.*?)^[ \t]*(?:```|~~~)[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"^\s*[~^]{2,}\s*$|^\s*\^\s*$")]
    private static partial Regex CaretLineRegex();

    [GeneratedRegex(@"^\s*(?<hash>#{1,6}\s*)?(?:\*\*|__)?(?<label>goal|task|objective|aim|request|problem|feature|user story|story|summary|issue|bug|constraints?|rules|restrictions|limitations|non-goals|guidelines|requirements|acceptance criteria|acceptance|success criteria|definition of done|done when|expected behaviou?r|expected result|expected|criteria|tests)(?:\*\*|__)?\s*(?<colon>[:：])?(?:\*\*|__)?\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelRegex();

    [GeneratedRegex(@"^\s*(?:[-*•+]\s*)?\[(?<mark>[ xX✓✔])\]\s*(?<text>.+)$")]
    private static partial Regex TaskItemRegex();

    [GeneratedRegex(@"^\s*(?:[-*•+]|\d+[.)])\s+(?<text>.+)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(?:must not|mustn't|do not|don't|never|avoid|no new|without)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RuleRegex();

    [GeneratedRegex(@"(?<file>(?:[A-Za-z]:[\\/])?[\w.\-\\/]*[\w\-]+\.(?:cs|csx|py|js|mjs|cjs|jsx|ts|tsx|java|kt|rs|go|cpp|cc|c|h|hpp|json|ya?ml|xml|xaml|csproj|razor|cshtml|sql|ps1|sh|toml|vue))(?:\s*:\s*(?<l1>\d+)|\((?<l2>\d+)(?:,\d+)?\)|,?\s+(?:at\s+)?line\s+(?<l3>\d+))?\b", RegexOptions.IgnoreCase)]
    private static partial Regex FileMentionRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlankRegex();
}
