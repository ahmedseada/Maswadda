using System.Globalization;
using System.Text;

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
/// Line diff (Myers O(ND) with common prefix/suffix trimming) and unified-diff rendering. Used by the snippet preview and by
/// <see cref="ICodeTaskExecutor"/> step results so every proposed change is shown before it is applied.
/// </summary>
/// <remarks>WAVE2-MERGE: agent D2's TextDiff element may carry its own diff core; keep one (this one is UI-free).</remarks>
public static class TextDiff
{
    private const long MaxTraceCells = 40_000_000;

    /// <summary>All lines of both texts as context/added/removed, in order.</summary>
    public static IReadOnlyList<DiffLine> Compute(string? original, string? proposed)
    {
        string[] a = SplitLines(original);
        string[] b = SplitLines(proposed);

        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix])
        {
            suffix++;
        }

        var result = new List<DiffLine>(a.Length + b.Length);
        for (int i = 0; i < prefix; i++)
        {
            result.Add(new DiffLine(DiffLineKind.Context, a[i], i + 1, i + 1));
        }

        string[] midA = a[prefix..(a.Length - suffix)];
        string[] midB = b[prefix..(b.Length - suffix)];
        foreach ((DiffLineKind kind, int ai, int bi) in Myers(midA, midB))
        {
            result.Add(kind switch
            {
                DiffLineKind.Removed => new DiffLine(kind, midA[ai], prefix + ai + 1, null),
                DiffLineKind.Added => new DiffLine(kind, midB[bi], null, prefix + bi + 1),
                _ => new DiffLine(kind, midA[ai], prefix + ai + 1, prefix + bi + 1)
            });
        }

        for (int i = 0; i < suffix; i++)
        {
            int ai = a.Length - suffix + i;
            int bi = b.Length - suffix + i;
            result.Add(new DiffLine(DiffLineKind.Context, a[ai], ai + 1, bi + 1));
        }

        return result;
    }

    /// <summary>(added, removed) line counts.</summary>
    public static (int Added, int Removed) Stats(IReadOnlyList<DiffLine> diff) =>
        (diff.Count(d => d.Kind == DiffLineKind.Added), diff.Count(d => d.Kind == DiffLineKind.Removed));

    /// <summary>Unified diff ("--- a", "+++ b", "@@ -l,s +l,s @@" hunks). Empty string when the texts are equal.</summary>
    public static string Unified(string? original, string? proposed, string oldName = "a", string newName = "b", int context = 3)
    {
        IReadOnlyList<DiffLine> diff = Compute(original, proposed);
        if (diff.All(d => d.Kind == DiffLineKind.Context))
        {
            return string.Empty;
        }

        var b = new StringBuilder();
        b.Append("--- ").AppendLine(original is null ? "/dev/null" : oldName);
        b.Append("+++ ").AppendLine(proposed is null ? "/dev/null" : newName);

        int index = 0;
        while (index < diff.Count)
        {
            int firstChange = -1;
            for (int i = index; i < diff.Count; i++)
            {
                if (diff[i].Kind != DiffLineKind.Context)
                {
                    firstChange = i;
                    break;
                }
            }

            if (firstChange < 0)
            {
                break;
            }

            int start = Math.Max(index, firstChange - context);
            int end = firstChange;
            int lastChange = firstChange;
            while (end < diff.Count)
            {
                if (diff[end].Kind != DiffLineKind.Context)
                {
                    lastChange = end;
                }
                else if (end - lastChange > context * 2)
                {
                    break;
                }

                end++;
            }

            end = Math.Min(diff.Count, lastChange + context + 1);
            List<DiffLine> hunk = diff.Skip(start).Take(end - start).ToList();
            int oldStart = hunk.FirstOrDefault(d => d.OldLine is not null)?.OldLine ?? 0;
            int newStart = hunk.FirstOrDefault(d => d.NewLine is not null)?.NewLine ?? 0;
            int oldCount = hunk.Count(d => d.Kind != DiffLineKind.Added);
            int newCount = hunk.Count(d => d.Kind != DiffLineKind.Removed);
            b.Append("@@ -").Append(Range(oldStart, oldCount)).Append(" +").Append(Range(newStart, newCount)).AppendLine(" @@");
            foreach (DiffLine line in hunk)
            {
                b.Append(line.Kind switch { DiffLineKind.Added => '+', DiffLineKind.Removed => '-', _ => ' ' }).AppendLine(line.Text);
            }

            index = end;
        }

        return b.ToString();
    }

    private static string Range(int start, int count) =>
        count == 1 ? start.ToString(CultureInfo.InvariantCulture) : $"{(count == 0 ? Math.Max(0, start - 1) : start)},{count}";

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.EndsWith('\n'))
        {
            normalized = normalized[..^1];
        }

        return normalized.Split('\n');
    }

    /// <summary>Myers' shortest edit script as (kind, index in a, index in b).</summary>
    private static List<(DiffLineKind Kind, int A, int B)> Myers(string[] a, string[] b)
    {
        int n = a.Length;
        int m = b.Length;
        var edits = new List<(DiffLineKind, int, int)>();
        if (n == 0 && m == 0)
        {
            return edits;
        }

        int max = n + m;
        int offset = max;
        var v = new int[(2 * max) + 2];
        var trace = new List<int[]>();
        bool done = false;

        for (int d = 0; d <= max && !done; d++)
        {
            if ((long)(d + 1) * v.Length > MaxTraceCells)
            {
                return ReplaceAll(n, m);
            }

            trace.Add((int[])v.Clone());
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    done = true;
                    break;
                }
            }
        }

        int cx = n;
        int cy = m;
        for (int d = trace.Count - 1; d >= 0; d--)
        {
            int[] vd = trace[d];
            int k = cx - cy;
            int prevK = k == -d || (k != d && vd[offset + k - 1] < vd[offset + k + 1]) ? k + 1 : k - 1;
            int prevX = vd[offset + prevK];
            int prevY = prevX - prevK;
            while (cx > prevX && cy > prevY)
            {
                edits.Add((DiffLineKind.Context, cx - 1, cy - 1));
                cx--;
                cy--;
            }

            if (d > 0)
            {
                edits.Add(cx == prevX ? (DiffLineKind.Added, cx, prevY) : (DiffLineKind.Removed, prevX, cy));
            }

            cx = prevX;
            cy = prevY;
        }

        edits.Reverse();
        return edits;
    }

    private static List<(DiffLineKind, int, int)> ReplaceAll(int n, int m)
    {
        var edits = new List<(DiffLineKind, int, int)>(n + m);
        for (int i = 0; i < n; i++)
        {
            edits.Add((DiffLineKind.Removed, i, 0));
        }

        for (int j = 0; j < m; j++)
        {
            edits.Add((DiffLineKind.Added, 0, j));
        }

        return edits;
    }
}
