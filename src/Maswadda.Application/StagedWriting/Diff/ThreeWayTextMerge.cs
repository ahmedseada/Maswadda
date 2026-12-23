namespace Maswadda.Application.StagedWriting.Diff;

/// <summary>Outcome of a line-based three-way merge.</summary>
/// <param name="MergedText">The merged text; conflicts are written with git-style markers.</param>
/// <param name="ConflictCount">Regions both sides changed differently.</param>
public sealed record ThreeWayMergeResult(string MergedText, int ConflictCount)
{
    public bool IsClean => ConflictCount == 0;
}

/// <summary>
/// Line-based three-way merge (the diff3 algorithm on DiffPlex line diffs): changes made on only one side are taken;
/// regions both sides changed are taken once when identical, otherwise written as a conflict with markers. Like git,
/// changes on touching lines count as overlapping.
/// </summary>
public static class ThreeWayTextMerge
{
    public const string CurrentLabel = "your folder (changed since staging)";
    public const string BaseLabel = "when staging started";
    public const string StagedLabel = "staged change";

    /// <summary>Merges the staged change and the current file, both made from <paramref name="baseText"/>.</summary>
    /// <param name="baseText">The file when staging started (null: it did not exist).</param>
    /// <param name="staged">The file in the staging copy.</param>
    /// <param name="current">The file in the user's folder now.</param>
    public static ThreeWayMergeResult Merge(string? baseText, string? staged, string? current)
    {
        SplitText b = TextLines.Split(baseText);
        SplitText s = TextLines.Split(staged);
        SplitText c = TextLines.Split(current);

        var hunks = new List<(LineHunk Hunk, bool FromStaged)>();
        hunks.AddRange(TextLines.Diff(b.Lines, s.Lines).Select(h => (h, true)));
        hunks.AddRange(TextLines.Diff(b.Lines, c.Lines).Select(h => (h, false)));
        hunks.Sort((x, y) => x.Hunk.BaseStart != y.Hunk.BaseStart
            ? x.Hunk.BaseStart.CompareTo(y.Hunk.BaseStart)
            : x.Hunk.BaseEnd.CompareTo(y.Hunk.BaseEnd));

        var output = new List<string>();
        int conflicts = 0;
        int cursor = 0;
        int index = 0;
        while (index < hunks.Count)
        {
            int lo = hunks[index].Hunk.BaseStart;
            int hi = hunks[index].Hunk.BaseEnd;
            var group = new List<(LineHunk Hunk, bool FromStaged)> { hunks[index] };
            index++;
            while (index < hunks.Count && Overlaps(hunks[index], group, hi))
            {
                hi = Math.Max(hi, hunks[index].Hunk.BaseEnd);
                group.Add(hunks[index]);
                index++;
            }

            AddRange(output, b.Lines, cursor, lo);
            cursor = hi;

            bool hasStaged = group.Any(g => g.FromStaged);
            bool hasCurrent = group.Any(g => !g.FromStaged);
            List<string> stagedVersion = Apply(b.Lines, s.Lines, group.Where(g => g.FromStaged).Select(g => g.Hunk), lo, hi);
            List<string> currentVersion = Apply(b.Lines, c.Lines, group.Where(g => !g.FromStaged).Select(g => g.Hunk), lo, hi);

            if (hasStaged && !hasCurrent)
            {
                output.AddRange(stagedVersion);
            }
            else if (hasCurrent && !hasStaged)
            {
                output.AddRange(currentVersion);
            }
            else if (stagedVersion.SequenceEqual(currentVersion, StringComparer.Ordinal))
            {
                output.AddRange(stagedVersion);
            }
            else
            {
                conflicts++;
                output.Add("<<<<<<< " + CurrentLabel);
                output.AddRange(currentVersion);
                output.Add("||||||| " + BaseLabel);
                AddRange(output, b.Lines, lo, hi);
                output.Add("=======");
                output.AddRange(stagedVersion);
                output.Add(">>>>>>> " + StagedLabel);
            }
        }

        AddRange(output, b.Lines, cursor, b.Lines.Length);

        string eol = current is { Length: > 0 } ? c.Eol : staged is { Length: > 0 } ? s.Eol : b.Eol;
        bool endsWithNewline = ChooseFinalBreak(b, s, c, baseText, staged, current);
        return new ThreeWayMergeResult(TextLines.Join(output, eol, endsWithNewline), conflicts);
    }

    private static bool Overlaps((LineHunk Hunk, bool FromStaged) candidate, List<(LineHunk Hunk, bool FromStaged)> group, int groupEnd)
    {
        LineHunk hunk = candidate.Hunk;
        if (hunk.BaseStart < groupEnd)
        {
            return true;
        }

        // Touching regions (or two insertions at the same point) from different sides count as overlapping.
        return hunk.BaseStart == groupEnd && group.Any(g => g.FromStaged != candidate.FromStaged);
    }

    private static List<string> Apply(string[] baseLines, string[] sideLines, IEnumerable<LineHunk> hunks, int lo, int hi)
    {
        var result = new List<string>();
        int cursor = lo;
        foreach (LineHunk hunk in hunks.OrderBy(h => h.BaseStart))
        {
            AddRange(result, baseLines, cursor, hunk.BaseStart);
            for (int i = hunk.OtherStart; i < hunk.OtherEnd; i++)
            {
                result.Add(sideLines[i]);
            }

            cursor = hunk.BaseEnd;
        }

        AddRange(result, baseLines, cursor, hi);
        return result;
    }

    private static void AddRange(List<string> output, string[] lines, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            output.Add(lines[i]);
        }
    }

    private static bool ChooseFinalBreak(SplitText b, SplitText s, SplitText c, string? baseText, string? staged, string? current)
    {
        bool baseHas = baseText is { Length: > 0 } ? b.EndsWithNewline : true;
        bool stagedHas = staged is { Length: > 0 } ? s.EndsWithNewline : baseHas;
        bool currentHas = current is { Length: > 0 } ? c.EndsWithNewline : baseHas;
        if (stagedHas == currentHas)
        {
            return stagedHas;
        }

        return stagedHas != baseHas ? stagedHas : currentHas;
    }
}
