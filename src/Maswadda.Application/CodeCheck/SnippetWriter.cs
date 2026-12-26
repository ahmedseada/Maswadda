using System.Text.RegularExpressions;
using Maswadda.Application.Ports;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// A generated snippet awaiting the user's decision: the code, its syntax check, and the diff against the code it fixes.
/// Nothing is written anywhere until the user presses Apply (which creates a new Code card; the original is kept).
/// </summary>
public sealed record SnippetProposal(
    string Code,
    string Language,
    string Title,
    SnippetSyntaxResult Syntax,
    string? OriginalCode,
    string? OriginalLabel,
    Guid? OriginalCardId,
    IReadOnlyList<DiffLine> Diff,
    string UnifiedDiff,
    string ModelName,
    AiModelTier Tier)
{
    public bool IsFix => OriginalCode is not null;

    public (int Added, int Removed) DiffStats => TextDiff.Stats(Diff);
}

/// <summary>Outcome of <see cref="SnippetWriter.WriteAsync"/>: a proposal, or why there is none.</summary>
public sealed record SnippetWriteOutcome(bool Succeeded, SnippetProposal? Proposal, string Message);

/// <summary>
/// Output B ("write it itself", snippet level only): asks the tier's coder model for ONE function or snippet that does the
/// task or fixes the given code, extracts the code block, runs the syntax check and returns a <see cref="SnippetProposal"/>
/// with a diff. It never writes to a card or a file and never edits more than one snippet.
/// </summary>
public sealed partial class SnippetWriter
{
    private readonly ICodeCheckModelPort? _model;
    private readonly SnippetSyntaxChecker _syntax;

    public SnippetWriter(ICodeCheckModelPort? model, SnippetSyntaxChecker syntax)
    {
        _model = model;
        _syntax = syntax ?? throw new ArgumentNullException(nameof(syntax));
    }

    /// <summary>The code the snippet would replace: the first Code-card snippet, else the first snippet, else the failing excerpt.</summary>
    public static (string Code, string Language, string Label, Guid? CardId)? FindTarget(CodeTaskPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        CodeSnippet? snippet = packet.Snippets.FirstOrDefault(s => s.SourceCardId is not null) ?? packet.Snippets.FirstOrDefault();
        if (snippet is not null)
        {
            return (snippet.Code, snippet.Language, snippet.Title ?? "snippet", snippet.SourceCardId);
        }

        ResolvedFileExcerpt? excerpt = packet.Files.FirstOrDefault(f => f.IsResolved && f.Lines.Count > 0 && f.FocusLine is not null)
                                       ?? packet.Files.FirstOrDefault(f => f.IsResolved && f.Lines.Count > 0);
        if (excerpt is null)
        {
            return null;
        }

        (int start, int end) = EnclosingBlock(excerpt.Lines, (excerpt.FocusLine ?? excerpt.StartLine) - excerpt.StartLine, excerpt.Language);
        IReadOnlyList<string> block = excerpt.Lines.Skip(start).Take(end - start + 1).ToList();
        return (Dedent(string.Join('\n', block)), excerpt.Language, $"{excerpt.DisplayPath} lines {excerpt.StartLine + start}-{excerpt.StartLine + end}", null);
    }

    /// <summary>
    /// The function around <paramref name="focus"/> (indexes into <paramref name="lines"/>) when its definition line is in
    /// the excerpt: up to its closing brace (C-like) or its dedent (Python); otherwise the whole excerpt.
    /// </summary>
    public static (int Start, int End) EnclosingBlock(IReadOnlyList<string> lines, int focus, string language)
    {
        int last = lines.Count - 1;
        focus = Math.Clamp(focus, 0, Math.Max(0, last));
        int start = -1;
        for (int i = focus; i >= 0; i--)
        {
            if (FunctionDefinitionLine.Match(language, lines[i]).Success)
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return (0, last);
        }

        if (language == "python")
        {
            int indent = lines[start].Length - lines[start].TrimStart().Length;
            for (int i = start + 1; i <= last; i++)
            {
                string l = lines[i];
                if (l.Trim().Length > 0 && l.Length - l.TrimStart().Length <= indent)
                {
                    return (start, i - 1);
                }
            }

            return (start, last);
        }

        int depth = 0;
        bool opened = false;
        for (int i = start; i <= last; i++)
        {
            foreach (char c in lines[i])
            {
                if (c == '{')
                {
                    depth++;
                    opened = true;
                }
                else if (c == '}')
                {
                    depth--;
                }
            }

            if (opened && depth <= 0)
            {
                return (start, i);
            }

            // Expression-bodied member ("=> ...;") on its definition line(s).
            if (!opened && lines[i].TrimEnd().EndsWith(';') && lines[i].Contains("=>", StringComparison.Ordinal))
            {
                return (start, i);
            }
        }

        return (start, last);
    }

    /// <summary>Language for the snippet: the override, the target's language, a language named in the goal, else C#.</summary>
    public static string ResolveLanguage(CodeTaskPacket packet, string? languageOverride)
    {
        string forced = CodeLanguageDetector.Normalize(languageOverride);
        if (forced != CodeLanguageDetector.PlainText && forced != "auto")
        {
            return forced;
        }

        if (FindTarget(packet) is { } target && CodeLanguageDetector.Normalize(target.Language) is var lang && lang != CodeLanguageDetector.PlainText)
        {
            return lang;
        }

        Match named = LanguageNameRegex().Match(packet.Goal + " " + packet.Notes);
        if (named.Success)
        {
            return CodeLanguageDetector.Normalize(named.Value.Replace(" ", string.Empty, StringComparison.Ordinal));
        }

        return packet.Errors.FirstOrDefault()?.Language switch
        {
            TraceLanguage.Python => "python",
            TraceLanguage.JavaScript => "javascript",
            TraceLanguage.Java => "java",
            TraceLanguage.Rust => "rust",
            _ => "csharp"
        };
    }

    /// <summary>Generates the proposal. Runs only when the user asks; fails with the can-run message when the tier can't run.</summary>
    public async Task<SnippetWriteOutcome> WriteAsync(
        CodeTaskPacket packet,
        CheckerResult? findings,
        AiModelTier tier,
        string? languageOverride = null,
        CancellationToken ct = default,
        IProgress<string>? preview = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (_model is null)
        {
            return new SnippetWriteOutcome(false, null, "Writing code needs the local AI layer (Idrak), which is not installed.");
        }

        AiModelReadiness readiness = _model.CheckReadiness(tier, CodeModelPurpose.WriteCode);
        if (!readiness.CanRun)
        {
            return new SnippetWriteOutcome(false, null, readiness.StatusLine);
        }

        if (string.IsNullOrWhiteSpace(packet.Goal) && packet.Snippets.Count == 0 && packet.Errors.Count == 0)
        {
            return new SnippetWriteOutcome(false, null, "Nothing to write: give a goal, an error or code first.");
        }

        string language = ResolveLanguage(packet, languageOverride);
        var target = FindTarget(packet);
        CheckerPrompt prompt = CheckerPromptBuilder.BuildSnippet(packet, findings, language, readiness.ContextTokens, target?.Code);
        AiResult<CodeModelReply> reply = await _model.GenerateAsync(
            new CodeModelRequest(tier, CodeModelPurpose.WriteCode, prompt.SystemPrompt, prompt.UserPrompt, prompt.MaxTokens, 0.15f) { Preview = preview },
            ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            ct.ThrowIfCancellationRequested();
            return new SnippetWriteOutcome(false, null, reply.Message ?? "The model returned nothing.");
        }

        (string extracted, string? fenceLanguage) = ExtractCode(reply.Value!.Text);
        string code = StripLineNumbers(extracted);
        if (string.IsNullOrWhiteSpace(code))
        {
            return new SnippetWriteOutcome(false, null, "The model's reply contained no code.");
        }

        if (fenceLanguage is not null && CodeLanguageDetector.Normalize(fenceLanguage) is var fenced && fenced != CodeLanguageDetector.PlainText)
        {
            language = fenced;
        }

        string? original = target?.Code;
        IReadOnlyList<DiffLine> diff = TextDiff.Compute(original, code);
        string unified = TextDiff.Unified(target is null ? "snippet" : target.Value.Label, original, code);
        string title = target is { } t
            ? $"Fix: {Shorten(t.Label, 60)}"
            : $"Snippet: {Shorten(string.IsNullOrWhiteSpace(packet.Goal) ? language : packet.Goal, 60)}";

        var proposal = new SnippetProposal(
            code,
            language,
            title,
            _syntax.Check(code, language),
            original,
            target?.Label,
            target?.CardId,
            diff,
            unified,
            reply.Value.ModelName,
            tier);
        bool unchanged = original is not null && Normalize(original) == Normalize(code);
        return new SnippetWriteOutcome(true, proposal, unchanged
            ? $"{reply.Value.ModelName} returned the code unchanged: no fix proposed. Try Diagnose first, edit the goal, or use the Claude Code prompt."
            : $"Proposed by {reply.Value.ModelName}: review the diff, then Apply, Copy or Discard.");
    }

    /// <summary>The first fenced code block (and its language tag), or the reply minus leading prose when there is no fence.</summary>
    public static (string Code, string? Language) ExtractCode(string? reply)
    {
        string text = CheckerOutputParser.Clean(reply, stripFence: false);
        if (text.Length == 0)
        {
            return (string.Empty, null);
        }

        Match fence = FenceRegex().Match(text);
        if (fence.Success)
        {
            string lang = fence.Groups["lang"].Value;
            return (fence.Groups["code"].Value.TrimEnd(), lang.Length == 0 ? null : lang);
        }

        // An unclosed fence (the model hit its token limit).
        int open = text.IndexOf("```", StringComparison.Ordinal);
        if (open >= 0)
        {
            int lineEnd = text.IndexOf('\n', open);
            string lang = lineEnd > open ? text[(open + 3)..lineEnd].Trim() : string.Empty;
            return (lineEnd > open ? text[(lineEnd + 1)..].TrimEnd() : string.Empty, lang.Length == 0 ? null : lang);
        }

        string[] lines = text.Split('\n');
        int first = Array.FindIndex(lines, CodeLanguageDetector.LooksLikeCodeLine);
        return first < 0 ? (text, null) : (string.Join('\n', lines[first..]).TrimEnd(), null);
    }

    /// <summary>Removes the indentation all non-blank lines share (so an excerpt from inside a class compares cleanly).</summary>
    public static string Dedent(string code)
    {
        string[] lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int common = lines.Where(l => l.Trim().Length > 0)
            .Select(l => l.Length - l.TrimStart(' ', '\t').Length)
            .DefaultIfEmpty(0)
            .Min();
        return common == 0 ? code : string.Join('\n', lines.Select(l => l.Length >= common ? l[common..] : l.TrimStart()));
    }

    /// <summary>Removes "  12| " / "&gt;&gt;12| " prefixes when most lines carry them (a model echoing numbered code).</summary>
    public static string StripLineNumbers(string code)
    {
        string[] lines = code.Split('\n');
        int numbered = lines.Count(l => NumberPrefixRegex().IsMatch(l));
        int nonBlank = lines.Count(l => l.Trim().Length > 0);
        return nonBlank > 0 && numbered * 2 > nonBlank
            ? string.Join('\n', lines.Select(l => NumberPrefixRegex().Replace(l, string.Empty)))
            : code;
    }

    private static string Normalize(string code) =>
        string.Join('\n', Dedent(code).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd())).Trim();

    private static string Shorten(string value, int max)
    {
        string single = value.Replace('\n', ' ').Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }

    [GeneratedRegex(@"^(?:>>|▶)?\s*\d{1,5}\s?\|\s?")]
    private static partial Regex NumberPrefixRegex();

    [GeneratedRegex(@"```[ \t]*(?<lang>[\w#+.\-]*)[^\n]*\n(?<code>.*?)\n?```", RegexOptions.Singleline)]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"(?<!\w)(?:C#|C Sharp|Python|TypeScript|JavaScript|Java|Rust|JSON|YAML)(?![\w#])", RegexOptions.IgnoreCase)]
    private static partial Regex LanguageNameRegex();
}
