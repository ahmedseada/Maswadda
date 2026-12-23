using System.Globalization;
using System.Text;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Markdown renderings of packets and checker results: the packet preview, the result card body and its title.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent B1 owns "Copy with format" (one Markdown formatter with a method per element type). When it lands,
/// route <see cref="Fence"/> and the card text through it so code fences and task lists match the rest of the app.
/// </remarks>
public static class CodeTaskMarkdown
{
    /// <summary>Fenced code block; uses a longer fence when the code itself contains ```.</summary>
    public static string Fence(string code, string? language)
    {
        string fence = code.Contains("```", StringComparison.Ordinal) ? "````" : "```";
        string lang = string.IsNullOrWhiteSpace(language) || language == CodeLanguageDetector.PlainText ? string.Empty : language;
        return $"{fence}{lang}\n{code.TrimEnd()}\n{fence}";
    }

    /// <summary>Numbered excerpt lines ("  42 | code", failing line marked with ▶).</summary>
    public static string NumberedExcerpt(IReadOnlyList<string> lines, int startLine, int? focusLine)
    {
        var b = new StringBuilder();
        int width = (startLine + lines.Count).ToString(CultureInfo.InvariantCulture).Length;
        for (int i = 0; i < lines.Count; i++)
        {
            int n = startLine + i;
            b.Append(n == focusLine ? "▶ " : "  ")
                .Append(n.ToString(CultureInfo.InvariantCulture).PadLeft(width))
                .Append(" | ")
                .Append(lines[i].TrimEnd())
                .Append('\n');
        }

        return b.ToString().TrimEnd('\n');
    }

    /// <summary>Readable summary of a packet for the Checker's preview box.</summary>
    public static string RenderPacketPreview(CodeTaskPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var b = new StringBuilder();
        b.Append("Goal (").Append(SourceLabel(packet.GoalSource)).Append("): ")
            .AppendLine(string.IsNullOrWhiteSpace(packet.Goal) ? "—" : packet.Goal);

        if (packet.Errors.Count == 0)
        {
            b.AppendLine("Errors: none found");
        }

        foreach (ParsedError error in packet.Errors)
        {
            b.Append("Error [").Append(error.Language).Append(", ").Append(error.Kind).Append("]: ").AppendLine(error.Headline);
            foreach (StackFrameRef f in error.Frames.Take(8))
            {
                b.Append(f.IsExternal ? "    · " : "    ▶ ").Append(packet.DisplayLocationFor(f));
                if (f.Method is not null && f.FilePath is not null)
                {
                    b.Append("  (").Append(f.Method).Append(')');
                }

                b.AppendLine();
            }

            if (error.Frames.Count > 8)
            {
                b.Append("    … ").Append(error.Frames.Count - 8).AppendLine(" more frame(s)");
            }
        }

        foreach (ResolvedFileExcerpt file in packet.Files)
        {
            b.Append(file.IsResolved ? "File ✔ " : "File ✖ ").Append(file.DisplayPath);
            if (file.FocusLine is int line)
            {
                b.Append(':').Append(line);
            }

            b.AppendLine(file.IsResolved ? $"  (lines {file.StartLine}-{file.EndLine})" : $"  — {file.Problem}");
        }

        foreach (CodeSnippet snippet in packet.Snippets)
        {
            int lines = snippet.Code.Split('\n').Length;
            b.Append("Code: ").Append(snippet.Title is { Length: > 0 } t ? t + " " : string.Empty)
                .Append('(').Append(snippet.Language).Append(", ").Append(lines).AppendLine(" lines)");
        }

        b.Append("Acceptance criteria (").Append(SourceLabel(packet.CriteriaSource)).AppendLine("):");
        if (packet.AcceptanceCriteria.Count == 0)
        {
            b.AppendLine("    —");
        }

        foreach (string c in packet.AcceptanceCriteria)
        {
            b.Append("    - ").AppendLine(c);
        }

        if (packet.Constraints.Count > 0)
        {
            b.AppendLine("Constraints:");
            foreach (string c in packet.Constraints)
            {
                b.Append("    - ").AppendLine(c);
            }
        }

        b.Append("Linked folders: ").AppendLine(packet.LinkedFolders.Count == 0 ? "none" : string.Join("; ", packet.LinkedFolders));
        b.Append("Size: ~").Append(packet.EstimatedTokens.ToString("N0", CultureInfo.InvariantCulture)).Append(" tokens, ")
            .Append(packet.CodeSourceCount).AppendLine(" code source(s)");
        foreach (string w in packet.Warnings)
        {
            b.Append("⚠ ").AppendLine(w);
        }

        return b.ToString().TrimEnd();
    }

    /// <summary>Card title for a result ("✔ Validate: 3 of 3 criteria met").</summary>
    public static string RenderResultTitle(CheckerResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string prefix = result.Verdict is CheckVerdict v ? CheckerText.Glyph(v) + " " : string.Empty;
        string title = $"{prefix}{CheckerText.ModeLabel(result.Mode)}: {StripGlyph(result.Headline)}";
        return title.Length > 90 ? title[..90] + "…" : title;
    }

    /// <summary>Markdown body of a result (used for the result card and copied text).</summary>
    public static string RenderResultMarkdown(CheckerResult result, CodeTaskPacket? packet = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var b = new StringBuilder();
        b.Append("## ").AppendLine(RenderResultTitle(result));
        if (packet is not null && !string.IsNullOrWhiteSpace(packet.Goal))
        {
            b.Append("Task: ").AppendLine(packet.Goal);
        }

        b.AppendLine();
        if (result.Mode == CheckerMode.Validate)
        {
            foreach (CriterionVerdict c in result.Criteria)
            {
                b.Append("- ").Append(CheckerText.Glyph(c.Verdict)).Append(" **").Append(c.Criterion).Append("** — ").Append(c.Reason);
                if (c.Lines.Count > 0 && !c.Lines.All(l => c.Reason.Contains(l.ToString(), StringComparison.Ordinal)))
                {
                    b.Append(" (").Append(string.Join(", ", c.Lines)).Append(')');
                }

                b.AppendLine();
            }

            if (result.Criteria.Count > 0)
            {
                b.AppendLine();
            }
        }

        foreach (CheckerSection section in result.Sections)
        {
            b.Append("### ").AppendLine(section.Heading);
            bool numbered = section.Heading is "Steps" or "Suggested fixes";
            for (int i = 0; i < section.Items.Count; i++)
            {
                b.Append(numbered ? $"{i + 1}. " : "- ").AppendLine(section.Items[i]);
            }

            b.AppendLine();
        }

        if (result.Evidence.Count > 0 && result.Mode != CheckerMode.Validate)
        {
            b.Append("Lines: ").AppendLine(string.Join(", ", result.Evidence.Take(10)));
        }

        b.Append("_").Append(result.EngineNote).AppendLine("_");
        if (result.ConfidenceNote is not null)
        {
            b.Append("> ⚠ ").AppendLine(result.ConfidenceNote);
        }

        return b.ToString().TrimEnd();
    }

    /// <summary>Label for where a goal or the criteria came from.</summary>
    public static string SourceLabel(PacketFieldSource source) => source switch
    {
        PacketFieldSource.Explicit => "from the input",
        PacketFieldSource.DraftedByModel => "drafted by the tiny model",
        PacketFieldSource.DraftedByRules => "drafted by rules",
        PacketFieldSource.EditedByUser => "edited",
        _ => "missing"
    };

    private static string StripGlyph(string headline) =>
        headline.Length > 2 && headline[1] == ' ' && "✔✖⚠".Contains(headline[0], StringComparison.Ordinal) ? headline[2..] : headline;
}
