using Maswadda.Application.StagedWriting.Diff;

namespace Maswadda.Application.CodeCheck;

/// <summary>Kind of a line in a diff.</summary>
public enum DiffLineKind
{
    Context = 0,
    Added = 1,
    Removed = 2
}

/// <summary>One diff line with its line numbers in the old and new text (null on the side it is missing from).</summary>
public sealed record DiffLine(DiffLineKind Kind, string Text, int? OldLine, int? NewLine)
{
    /// <summary>"+ text", "- text" or "  text".</summary>
    public string Display => (Kind switch { DiffLineKind.Added => "+ ", DiffLineKind.Removed => "- ", _ => "  " }) + Text;
}

/// <summary>
/// The Checker's view of a line diff, over the one diff engine Maswadda keeps (<see cref="TextLines"/> and
/// <see cref="UnifiedDiffWriter"/>, on DiffPlex): every line of both texts as context/added/removed, and the unified diff.
/// Used by the snippet preview and by <see cref="ICodeTaskExecutor"/> step results so every proposed change is shown before
/// it is applied.
/// </summary>
public static class TextDiff
{
    /// <summary>All lines of both texts as context/added/removed, in order.</summary>
    public static IReadOnlyList<DiffLine> Compute(string? original, string? proposed)
    {
        SplitText from = TextLines.Split(original);
        SplitText to = TextLines.Split(proposed);
        var result = new List<DiffLine>(from.Lines.Length + to.Lines.Length);
        int a = 0;
        int b = 0;
        foreach (LineHunk hunk in TextLines.Diff(from, to))
        {
            for (; a < hunk.BaseStart; a++, b++)
            {
                result.Add(new DiffLine(DiffLineKind.Context, from.Lines[a], a + 1, b + 1));
            }

            for (; a < hunk.BaseEnd; a++)
            {
                result.Add(new DiffLine(DiffLineKind.Removed, from.Lines[a], a + 1, null));
            }

            for (; b < hunk.OtherEnd; b++)
            {
                result.Add(new DiffLine(DiffLineKind.Added, to.Lines[b], null, b + 1));
            }
        }

        for (; a < from.Lines.Length && b < to.Lines.Length; a++, b++)
        {
            result.Add(new DiffLine(DiffLineKind.Context, from.Lines[a], a + 1, b + 1));
        }

        return result;
    }

    /// <summary>(added, removed) line counts.</summary>
    public static (int Added, int Removed) Stats(IReadOnlyList<DiffLine> diff) =>
        (diff.Count(d => d.Kind == DiffLineKind.Added), diff.Count(d => d.Kind == DiffLineKind.Removed));

    /// <summary>The git-style unified diff of <paramref name="path"/> (<see cref="UnifiedDiffWriter.Write"/>); empty when the texts are equal.</summary>
    public static string Unified(string path, string? original, string? proposed) =>
        UnifiedDiffWriter.Write(path, original, proposed);
}
