using DiffPlex;
using DiffPlex.Chunkers;
using DiffPlex.Model;

namespace Maswadda.Application.Elements.TextDiff;

/// <summary>Change kind of a diff line or an intra-line segment.</summary>
public enum DiffChangeKind
{
    Unchanged,
    Deleted,
    Inserted,
    Modified,

    /// <summary>Filler on the side that has no line in a side-by-side row.</summary>
    Empty
}

/// <summary>A run of text inside a modified line, marked unchanged, deleted or inserted.</summary>
public sealed record DiffSegment(string Text, DiffChangeKind Kind);

/// <summary>One side of a side-by-side row.</summary>
public sealed record DiffCell(int? LineNumber, string Text, DiffChangeKind Kind, IReadOnlyList<DiffSegment> Segments)
{
    public static DiffCell Blank { get; } = new(null, string.Empty, DiffChangeKind.Empty, []);
}

/// <summary>One side-by-side row: the left (original) and right (changed) cells.</summary>
public sealed record DiffRow(DiffCell Left, DiffCell Right)
{
    public bool IsChange => Left.Kind != DiffChangeKind.Unchanged || Right.Kind != DiffChangeKind.Unchanged;
}

/// <summary>One line of the inline (unified) view.</summary>
public sealed record InlineDiffLine(int? LeftLineNumber, int? RightLineNumber, string Text, DiffChangeKind Kind)
{
    /// <summary>"- ", "+ " or "  ".</summary>
    public string Prefix => Kind switch
    {
        DiffChangeKind.Deleted => "- ",
        DiffChangeKind.Inserted => "+ ",
        _ => "  "
    };
}

/// <summary>Line counts of a comparison. A modified line counts once here, not as a deletion plus an insertion.</summary>
public sealed record DiffStatistics(int Unchanged, int Modified, int Deleted, int Inserted)
{
    public bool HasChanges => Modified + Deleted + Inserted > 0;

    /// <summary>"+2 −1 ~3" or "No differences".</summary>
    public string Summary => HasChanges ? $"+{Inserted} −{Deleted} ~{Modified}" : "No differences";
}

/// <summary>Full outcome of comparing two texts: side-by-side rows, inline lines and statistics.</summary>
public sealed record TextDiffResult(IReadOnlyList<DiffRow> SideBySide, IReadOnlyList<InlineDiffLine> Inline, DiffStatistics Statistics)
{
    public bool AreEqual => !Statistics.HasChanges;
}

/// <summary>
/// Line diff of two texts (DiffPlex's Myers implementation) with intra-line word highlights for modified lines.
/// "Ignore whitespace" treats lines as equal when they differ only in spacing (leading, trailing or inside);
/// displayed text is always the original.
/// </summary>
public static class TextDiffEngine
{
    public static TextDiffResult Compare(string? left, string? right, bool ignoreWhitespace = false, bool ignoreCase = false)
    {
        string[] leftLines = SplitLines(left);
        string[] rightLines = SplitLines(right);
        DiffResult lineDiff = Differ.Instance.CreateDiffs(
            string.Join('\n', leftLines.Select(line => Normalize(line, ignoreWhitespace))),
            string.Join('\n', rightLines.Select(line => Normalize(line, ignoreWhitespace))),
            ignoreWhiteSpace: false,
            ignoreCase: ignoreCase,
            new PreSplitLineChunker());

        var rows = new List<DiffRow>();
        var inline = new List<InlineDiffLine>();
        int unchanged = 0, modified = 0, deleted = 0, inserted = 0;
        int a = 0;
        int b = 0;

        foreach (DiffBlock block in lineDiff.DiffBlocks)
        {
            while (a < block.DeleteStartA && b < block.InsertStartB)
            {
                AddUnchanged();
            }

            int paired = Math.Min(block.DeleteCountA, block.InsertCountB);
            for (int i = 0; i < block.DeleteCountA; i++)
            {
                string oldLine = leftLines[a + i];
                if (i < paired)
                {
                    string newLine = rightLines[b + i];
                    (IReadOnlyList<DiffSegment> oldSegments, IReadOnlyList<DiffSegment> newSegments) =
                        WordSegments(oldLine, newLine, ignoreWhitespace, ignoreCase);
                    rows.Add(new DiffRow(
                        new DiffCell(a + i + 1, oldLine, DiffChangeKind.Modified, oldSegments),
                        new DiffCell(b + i + 1, newLine, DiffChangeKind.Modified, newSegments)));
                    modified++;
                }
                else
                {
                    rows.Add(new DiffRow(
                        new DiffCell(a + i + 1, oldLine, DiffChangeKind.Deleted, [new DiffSegment(oldLine, DiffChangeKind.Deleted)]),
                        DiffCell.Blank));
                    deleted++;
                }

                inline.Add(new InlineDiffLine(a + i + 1, null, oldLine, DiffChangeKind.Deleted));
            }

            for (int i = 0; i < block.InsertCountB; i++)
            {
                string newLine = rightLines[b + i];
                if (i >= paired)
                {
                    rows.Add(new DiffRow(
                        DiffCell.Blank,
                        new DiffCell(b + i + 1, newLine, DiffChangeKind.Inserted, [new DiffSegment(newLine, DiffChangeKind.Inserted)])));
                    inserted++;
                }

                inline.Add(new InlineDiffLine(null, b + i + 1, newLine, DiffChangeKind.Inserted));
            }

            a += block.DeleteCountA;
            b += block.InsertCountB;
        }

        while (a < leftLines.Length && b < rightLines.Length)
        {
            AddUnchanged();
        }

        return new TextDiffResult(rows, inline, new DiffStatistics(unchanged, modified, deleted, inserted));

        void AddUnchanged()
        {
            string oldLine = leftLines[a];
            string newLine = rightLines[b];
            rows.Add(new DiffRow(
                new DiffCell(a + 1, oldLine, DiffChangeKind.Unchanged, [new DiffSegment(oldLine, DiffChangeKind.Unchanged)]),
                new DiffCell(b + 1, newLine, DiffChangeKind.Unchanged, [new DiffSegment(newLine, DiffChangeKind.Unchanged)])));
            inline.Add(new InlineDiffLine(a + 1, b + 1, newLine, DiffChangeKind.Unchanged));
            unchanged++;
            a++;
            b++;
        }
    }

    /// <summary>Splits on \r\n, \r or \n. An empty or null text has no lines.</summary>
    public static string[] SplitLines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static string Normalize(string line, bool ignoreWhitespace)
    {
        if (!ignoreWhitespace)
        {
            return line;
        }

        return string.Join(' ', line.Split([' ', '\t', '\u00A0'], StringSplitOptions.RemoveEmptyEntries));
    }

    private static (IReadOnlyList<DiffSegment> Old, IReadOnlyList<DiffSegment> New) WordSegments(
        string oldLine,
        string newLine,
        bool ignoreWhitespace,
        bool ignoreCase)
    {
        DiffResult words = Differ.Instance.CreateDiffs(oldLine, newLine, ignoreWhitespace, ignoreCase, WordChunker.Instance);
        var oldSegments = new List<DiffSegment>();
        var newSegments = new List<DiffSegment>();
        int a = 0;
        int b = 0;
        foreach (DiffBlock block in words.DiffBlocks)
        {
            Append(oldSegments, words.PiecesOld, a, block.DeleteStartA - a, DiffChangeKind.Unchanged);
            Append(newSegments, words.PiecesNew, b, block.InsertStartB - b, DiffChangeKind.Unchanged);
            Append(oldSegments, words.PiecesOld, block.DeleteStartA, block.DeleteCountA, DiffChangeKind.Deleted);
            Append(newSegments, words.PiecesNew, block.InsertStartB, block.InsertCountB, DiffChangeKind.Inserted);
            a = block.DeleteStartA + block.DeleteCountA;
            b = block.InsertStartB + block.InsertCountB;
        }

        Append(oldSegments, words.PiecesOld, a, words.PiecesOld.Count - a, DiffChangeKind.Unchanged);
        Append(newSegments, words.PiecesNew, b, words.PiecesNew.Count - b, DiffChangeKind.Unchanged);
        return (oldSegments, newSegments);
    }

    private static void Append(List<DiffSegment> segments, IReadOnlyList<string> pieces, int start, int count, DiffChangeKind kind)
    {
        if (count <= 0)
        {
            return;
        }

        string text = string.Concat(pieces.Skip(start).Take(count));
        if (text.Length == 0)
        {
            return;
        }

        if (segments.Count > 0 && segments[^1].Kind == kind)
        {
            segments[^1] = segments[^1] with { Text = segments[^1].Text + text };
        }
        else
        {
            segments.Add(new DiffSegment(text, kind));
        }
    }

    /// <summary>Chunks text already joined with '\n' back into its lines (no other separators).</summary>
    private sealed class PreSplitLineChunker : IChunker
    {
        public IReadOnlyList<string> Chunk(string text) => text.Length == 0 ? [] : text.Split('\n');
    }
}
