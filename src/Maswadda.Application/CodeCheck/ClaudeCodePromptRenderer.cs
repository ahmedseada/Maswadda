using System.Text;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Output A: renders a packet plus the checker's findings into a ready-to-paste Claude Code prompt (Markdown): the task,
/// repo context, the error with your frames first, the relevant files with paths and line numbers, the code, the local
/// findings (marked as hints), what "done" means, the constraints and how to proceed.
/// </summary>
public static class ClaudeCodePromptRenderer
{
    /// <summary>Default rules appended to every prompt.</summary>
    public static readonly IReadOnlyList<string> DefaultConstraints =
    [
        "Keep the change minimal and focused on this task; don't reformat or refactor unrelated code.",
        "Don't add new dependencies unless the task needs them; say so if you do."
    ];

    /// <summary>Renders the prompt. <paramref name="findings"/> are optional (any checker mode).</summary>
    public static string Render(CodeTaskPacket packet, CheckerResult? findings = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var b = new StringBuilder();

        string goal = string.IsNullOrWhiteSpace(packet.Goal)
            ? packet.Errors.Count > 0 ? $"Fix the error `{packet.Errors[0].Headline}`." : "Review the code below."
            : packet.Goal.Trim();
        b.AppendLine("# Task").AppendLine().AppendLine(goal).AppendLine();

        // Context
        b.AppendLine("## Context").AppendLine();
        if (packet.LinkedFolders.Count == 1)
        {
            b.Append("- Repository: `").Append(packet.LinkedFolders[0]).AppendLine("` (file paths below are relative to it)");
        }
        else if (packet.LinkedFolders.Count > 1)
        {
            b.AppendLine("- Repositories (file paths below are relative to one of them):");
            foreach (string folder in packet.LinkedFolders)
            {
                b.Append("  - `").Append(folder).AppendLine("`");
            }
        }
        else
        {
            b.AppendLine("- Repository: the current working directory (no folder was linked in Maswadda).");
        }

        string origin = packet.Origin switch
        {
            CodeTaskOrigin.SelectedCards => $"{packet.SourceCardIds.Count} selected card(s)",
            CodeTaskOrigin.WholePad => "all cards",
            _ => "pasted text"
        };
        b.Append("- Prepared in Maswadda from ").Append(origin)
            .Append(packet.PadTitle is { Length: > 0 } pad ? $" on the pad \"{pad}\"" : string.Empty).AppendLine(".");
        if (packet.Notes.Length > 0)
        {
            b.AppendLine().AppendLine("Notes from the user:").AppendLine().AppendLine(Quote(packet.Notes));
        }

        b.AppendLine();

        // Error
        foreach (ParsedError error in packet.Errors.Take(3))
        {
            b.AppendLine(error.Kind == ParsedErrorKind.CompileError ? "## Build error" : "## Error").AppendLine();
            b.AppendLine(CodeTaskMarkdown.Fence(error.Headline, "text")).AppendLine();
            if (error.Frames.Count > 0)
            {
                b.AppendLine("Stack (innermost first; ▶ = your code):").AppendLine();
                foreach (StackFrameRef f in error.Frames.Take(12))
                {
                    string location = f.FilePath is null ? f.Location : $"`{DisplayPath(packet, f)}{(f.Line is int l ? $":{l}" : string.Empty)}`";
                    b.Append(f.IsExternal ? "- " : "- ▶ ").Append(location);
                    if (f.Method is not null && f.FilePath is not null)
                    {
                        b.Append(" in `").Append(f.Method).Append('`');
                    }

                    b.AppendLine();
                }

                if (error.Frames.Count > 12)
                {
                    b.Append("- … ").Append(error.Frames.Count - 12).AppendLine(" more frame(s)");
                }

                b.AppendLine();
            }
        }

        // Files
        List<ResolvedFileExcerpt> resolved = packet.Files.Where(f => f.IsResolved && f.Lines.Count > 0).ToList();
        if (resolved.Count > 0 || packet.Files.Count > 0)
        {
            b.AppendLine("## Relevant files").AppendLine();
            foreach (ResolvedFileExcerpt file in resolved)
            {
                b.Append("### `").Append(file.DisplayPath).Append("` lines ").Append(file.StartLine).Append('–').Append(file.EndLine);
                if (file.FocusLine is int focus)
                {
                    b.Append(" (line ").Append(focus).Append(" is referenced)");
                }

                b.AppendLine().AppendLine();
                b.AppendLine(CodeTaskMarkdown.Fence(CodeTaskMarkdown.NumberedExcerpt(file.Lines, file.StartLine, file.FocusLine), file.Language)).AppendLine();
            }

            foreach (ResolvedFileExcerpt missing in packet.Files.Where(f => !f.IsResolved))
            {
                b.Append("- `").Append(missing.RequestedPath).Append(missing.FocusLine is int l ? $":{l}" : string.Empty)
                    .Append("`: not read in Maswadda (").Append(missing.Problem).AppendLine("). Find it in the repo.");
            }

            if (packet.Files.Any(f => !f.IsResolved))
            {
                b.AppendLine();
            }
        }

        // Snippets
        if (packet.Snippets.Count > 0)
        {
            b.AppendLine("## Code").AppendLine();
            int index = 0;
            foreach (CodeSnippet snippet in packet.Snippets)
            {
                index++;
                b.Append("### ").Append(snippet.Title is { Length: > 0 } t ? t : $"Snippet {index}").Append(" (").Append(snippet.Language).AppendLine(")").AppendLine();
                b.AppendLine(CodeTaskMarkdown.Fence(snippet.Code, snippet.Language)).AppendLine();
            }
        }

        // Findings
        if (findings is not null)
        {
            string engine = findings.UsedModel
                ? $"local tiny-model check ({findings.ModelName}, {AiModelReadiness.TierLabel(findings.Tier)}): treat as hints and verify"
                : "rule-based local check: treat as hints and verify";
            b.Append("## Findings from Maswadda's ").Append(engine).AppendLine().AppendLine();
            b.Append("- ").Append(CheckerText.ModeLabel(findings.Mode)).Append(": ").AppendLine(findings.Headline);
            foreach (CriterionVerdict c in findings.Criteria)
            {
                b.Append("- ").Append(CheckerText.Glyph(c.Verdict)).Append(' ').Append(c.Criterion).Append(" — ").AppendLine(c.Reason);
            }

            foreach (CheckerSection section in findings.Sections.Where(s => s.Heading is not "Model reply (format not followed)"))
            {
                b.Append("- ").Append(section.Heading).AppendLine(":");
                foreach (string item in section.Items.Take(6))
                {
                    b.Append("  - ").AppendLine(item);
                }
            }

            b.AppendLine();
        }

        // Done
        b.AppendLine("## What done means").AppendLine();
        IReadOnlyList<string> criteria = packet.AcceptanceCriteria.Count > 0
            ? packet.AcceptanceCriteria
            : packet.Errors.Count > 0
                ? [$"`{packet.Errors[0].ErrorType ?? packet.Errors[0].Code ?? "The error"}` no longer occurs for the same input.", "The build succeeds and existing tests still pass."]
                : ["The task above is implemented and the build succeeds.", "Existing tests still pass."];
        foreach (string c in criteria)
        {
            b.Append("- [ ] ").AppendLine(c);
        }

        if (packet.AcceptanceCriteria.Count > 0 && packet.CriteriaSource is PacketFieldSource.DraftedByModel or PacketFieldSource.DraftedByRules)
        {
            b.AppendLine().AppendLine("_(These criteria were drafted automatically; adjust them if they miss the point.)_");
        }

        b.AppendLine();

        // Constraints
        b.AppendLine("## Constraints").AppendLine();
        foreach (string c in packet.Constraints.Concat(DefaultConstraints).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            b.Append("- ").AppendLine(c);
        }

        b.AppendLine();
        b.AppendLine("## How to proceed").AppendLine();
        b.AppendLine("1. Read the files above (start at the referenced lines) and confirm the root cause before editing.");
        b.AppendLine("2. Explain the cause in one or two sentences, then make the change.");
        b.AppendLine("3. Build and run the relevant tests; report what you ran and the result, and tick the checklist above.");
        return b.ToString().TrimEnd() + "\n";
    }

    private static string DisplayPath(CodeTaskPacket packet, StackFrameRef frame) =>
        packet.Files.FirstOrDefault(f => f.IsResolved && string.Equals(f.RequestedPath, frame.FilePath, StringComparison.OrdinalIgnoreCase))?.DisplayPath
        ?? frame.FilePath!;

    private static string Quote(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => "> " + l));
}
