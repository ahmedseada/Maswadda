using System.Text;

namespace Maswadda.Application.StagedWriting.Diff;

/// <summary>Writes git-style unified diffs ("diff --git", "@@ -a,b +c,d @@", "\ No newline at end of file").</summary>
public static class UnifiedDiffWriter
{
    public const int DefaultContext = 3;

    /// <summary>
    /// The unified diff of one file. <paramref name="oldText"/> null means the file is new; <paramref name="newText"/> null
    /// means it was deleted. Returns an empty string when nothing changed.
    /// </summary>
    public static string Write(string relativePath, string? oldText, string? newText, int context = DefaultContext)
    {
        string path = relativePath.Replace('\\', '/');
        if (oldText is null && newText is null)
        {
            return string.Empty;
        }

        SplitText from = TextLines.Split(oldText);
        SplitText to = TextLines.Split(newText);
        IReadOnlyList<LineHunk> changes = TextLines.Diff(from, to);
        bool modeChange = oldText is null || newText is null;
        if (changes.Count == 0 && !modeChange)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n');
        if (oldText is null)
        {
            builder.Append("new file mode 100644\n");
        }
        else if (newText is null)
        {
            builder.Append("deleted file mode 100644\n");
        }

        if (changes.Count == 0)
        {
            return builder.ToString(); // empty file added or removed
        }

        builder.Append(oldText is null ? "--- /dev/null" : "--- a/" + path).Append('\n');
        builder.Append(newText is null ? "+++ /dev/null" : "+++ b/" + path).Append('\n');

        foreach (List<LineHunk> group in GroupWithContext(changes, context))
        {
            int oldStart = Math.Max(0, group[0].BaseStart - context);
            int newStart = Math.Max(0, group[0].OtherStart - context);
            int oldEnd = Math.Min(from.Lines.Length, group[^1].BaseEnd + context);
            int newEnd = Math.Min(to.Lines.Length, group[^1].OtherEnd + context);

            builder.Append("@@ -").Append(Range(oldStart, oldEnd - oldStart))
                .Append(" +").Append(Range(newStart, newEnd - newStart)).Append(" @@\n");

            int a = oldStart;
            int b = newStart;
            foreach (LineHunk hunk in group)
            {
                while (a < hunk.BaseStart)
                {
                    AppendLine(builder, ' ', from, a, to, b);
                    a++;
                    b++;
                }

                for (int i = 0; i < hunk.BaseCount; i++, a++)
                {
                    AppendLine(builder, '-', from, a, null, -1);
                }

                for (int i = 0; i < hunk.OtherCount; i++, b++)
                {
                    AppendLine(builder, '+', to, b, null, -1);
                }
            }

            while (a < oldEnd && b < newEnd)
            {
                AppendLine(builder, ' ', from, a, to, b);
                a++;
                b++;
            }
        }

        return builder.ToString();
    }

    /// <summary>Lines added and removed in a unified diff (excluding headers).</summary>
    public static (int Added, int Removed) CountChanges(string unifiedDiff)
    {
        int added = 0;
        int removed = 0;
        foreach (string line in unifiedDiff.Split('\n'))
        {
            if (line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith('+'))
            {
                added++;
            }
            else if (line.StartsWith('-'))
            {
                removed++;
            }
        }

        return (added, removed);
    }

    private static string Range(int start0, int count) => count switch
    {
        0 => $"{start0},0",
        1 => $"{start0 + 1}",
        _ => $"{start0 + 1},{count}"
    };

    private static void AppendLine(StringBuilder builder, char prefix, SplitText side, int index, SplitText? otherSide, int otherIndex)
    {
        builder.Append(prefix).Append(side.Lines[index]).Append('\n');
        bool lastWithoutBreak = index == side.Lines.Length - 1 && !side.EndsWithNewline;
        bool otherLastWithoutBreak = otherSide is not null && otherIndex == otherSide.Lines.Length - 1 && !otherSide.EndsWithNewline;
        if (lastWithoutBreak || otherLastWithoutBreak)
        {
            builder.Append("\\ No newline at end of file\n");
        }
    }

    private static IEnumerable<List<LineHunk>> GroupWithContext(IReadOnlyList<LineHunk> changes, int context)
    {
        var group = new List<LineHunk> { changes[0] };
        for (int i = 1; i < changes.Count; i++)
        {
            LineHunk previous = group[^1];
            LineHunk current = changes[i];
            if (current.BaseStart - previous.BaseEnd <= context * 2)
            {
                group.Add(current);
            }
            else
            {
                yield return group;
                group = [current];
            }
        }

        yield return group;
    }
}
