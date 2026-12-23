using System.Text;
using DiffPlex;
using DiffPlex.Model;

namespace Maswadda.Application.StagedWriting.Diff;

/// <summary>A text split into lines without their line breaks, with the break style and whether it ends with one.</summary>
/// <param name="Lines">The lines (no '\r' or '\n').</param>
/// <param name="Eol">The dominant line break ("\r\n" or "\n").</param>
/// <param name="EndsWithNewline">True when the text ends with a line break.</param>
public sealed record SplitText(string[] Lines, string Eol, bool EndsWithNewline)
{
    public static SplitText Empty { get; } = new([], "\n", false);

    public bool IsEmpty => Lines.Length == 0;

    /// <summary>Joins the lines back with <see cref="Eol"/>.</summary>
    public string Join() => TextLines.Join(Lines, Eol, EndsWithNewline);
}

/// <summary>A changed region between two line lists: lines [Start, Start+Count) of the first replaced by lines of the second.</summary>
public readonly record struct LineHunk(int BaseStart, int BaseCount, int OtherStart, int OtherCount)
{
    public int BaseEnd => BaseStart + BaseCount;

    public int OtherEnd => OtherStart + OtherCount;
}

/// <summary>Line splitting, joining and line diffs (DiffPlex's Myers diff) shared by the staged writer's diff, merge and bundle.</summary>
public static class TextLines
{
    /// <summary>Splits on \r\n, \r or \n. A final line break does not make an extra empty line.</summary>
    public static SplitText Split(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return SplitText.Empty;
        }

        string eol = DetectEol(text);
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        bool endsWithNewline = normalized.EndsWith('\n');
        if (endsWithNewline)
        {
            normalized = normalized[..^1];
        }

        return new SplitText(normalized.Split('\n'), eol, endsWithNewline);
    }

    /// <summary>"\r\n" when Windows breaks are at least as common as bare ones, otherwise "\n".</summary>
    public static string DetectEol(string text)
    {
        int crlf = 0;
        int lf = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > 0 && text[i - 1] == '\r')
                {
                    crlf++;
                }
                else
                {
                    lf++;
                }
            }
        }

        return crlf > 0 && crlf >= lf ? "\r\n" : "\n";
    }

    public static string Join(IReadOnlyList<string> lines, string eol, bool endsWithNewline)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(eol);
            }

            builder.Append(lines[i]);
        }

        if (endsWithNewline)
        {
            builder.Append(eol);
        }

        return builder.ToString();
    }

    /// <summary>The changed regions turning <paramref name="from"/> into <paramref name="to"/>, in order.</summary>
    public static IReadOnlyList<LineHunk> Diff(IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        if (from.Count == 0 && to.Count == 0)
        {
            return [];
        }

        if (from.Count == 0)
        {
            return [new LineHunk(0, 0, 0, to.Count)];
        }

        if (to.Count == 0)
        {
            return [new LineHunk(0, from.Count, 0, 0)];
        }

        DiffResult result = Differ.Instance.CreateDiffs(Encode(from), Encode(to), ignoreWhiteSpace: false, ignoreCase: false, EncodedLineChunker.Instance);
        return result.DiffBlocks
            .Select(block => new LineHunk(block.DeleteStartA, block.DeleteCountA, block.InsertStartB, block.InsertCountB))
            .ToList();
    }

    /// <summary>
    /// Diffs two split texts; when only the final line break differs, the last line counts as changed (so a diff never
    /// reports "equal" for files that differ).
    /// </summary>
    public static IReadOnlyList<LineHunk> Diff(SplitText from, SplitText to) =>
        Diff(ComparisonKeys(from, to.EndsWithNewline), ComparisonKeys(to, from.EndsWithNewline));

    /// <summary>True when the two texts have the same lines, ignoring only the style of line break.</summary>
    public static bool SameIgnoringLineBreakStyle(string? a, string? b)
    {
        SplitText left = Split(a);
        SplitText right = Split(b);
        return left.EndsWithNewline == right.EndsWithNewline && left.Lines.AsSpan().SequenceEqual(right.Lines);
    }

    private static string[] ComparisonKeys(SplitText text, bool otherEndsWithNewline)
    {
        if (text.Lines.Length == 0 || text.EndsWithNewline == otherEndsWithNewline || text.EndsWithNewline)
        {
            return text.Lines;
        }

        // This side lacks the final break the other side has: make its last line compare as different.
        string[] keys = (string[])text.Lines.Clone();
        keys[^1] += "\u0002";
        return keys;
    }

    // Each line gets a leading marker so empty lines stay real pieces when joined with '\n' and split back.
    private static string Encode(IReadOnlyList<string> lines) => string.Join('\n', lines.Select(line => "\u0001" + line));

    private sealed class EncodedLineChunker : IChunker
    {
        public static readonly EncodedLineChunker Instance = new();

        public IReadOnlyList<string> Chunk(string text) => text.Length == 0 ? [] : text.Split('\n');
    }
}
