namespace Maswadda.Application.Git;

/// <summary>A line of the graph in one half of a row, from one lane to another.</summary>
/// <param name="IsTop">From the row's top edge to its middle; otherwise from the middle to the bottom edge.</param>
/// <param name="ColorLane">The lane whose colour it has.</param>
public sealed record GraphLine(int From, int To, bool IsTop, int ColorLane);

/// <summary>What the graph draws beside one commit.</summary>
/// <param name="Lane">The lane of the commit's dot.</param>
public sealed record GraphRow(int Lane, bool IsMerge, IReadOnlyList<GraphLine> Lines)
{
    /// <summary>How many lanes the row needs.</summary>
    public int LaneCount { get; } = 1 + Math.Max(Lane, Lines.Count == 0 ? 0 : Lines.Max(l => Math.Max(l.From, l.To)));
}

/// <summary>
/// Puts commits in lanes, children before parents as git lists them. A lane waits for one commit: the parent of the last one
/// drawn in it. It keeps its state, so the next page goes on where the last one ended.
/// </summary>
public sealed class CommitGraph
{
    private readonly List<string?> _lanes = [];

    public GraphRow Add(GitCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var lines = new List<GraphLine>();
        int lane = _lanes.IndexOf(commit.Hash);
        if (lane < 0)
        {
            lane = FreeLane(); // the tip of a branch: nothing above it
        }

        for (int i = 0; i < _lanes.Count; i++)
        {
            if (_lanes[i] is not { } waiting)
            {
                continue;
            }

            if (waiting == commit.Hash)
            {
                lines.Add(new GraphLine(i, lane, IsTop: true, i));
                _lanes[i] = null;
            }
            else
            {
                lines.Add(new GraphLine(i, i, IsTop: true, i));
                lines.Add(new GraphLine(i, i, IsTop: false, i));
            }
        }

        for (int p = 0; p < commit.Parents.Count; p++)
        {
            // The first parent goes on in the commit's own lane; the lanes that wait for one commit meet there, in the leftmost.
            string parent = commit.Parents[p];
            int to = p == 0 ? lane : _lanes.IndexOf(parent);
            if (to < 0)
            {
                to = FreeLane(notBefore: lane + 1);
            }

            _lanes[to] = parent;
            lines.Add(new GraphLine(lane, to, IsTop: false, to));
        }

        while (_lanes.Count > 0 && _lanes[^1] is null)
        {
            _lanes.RemoveAt(_lanes.Count - 1);
        }

        return new GraphRow(lane, commit.Parents.Count > 1, lines);
    }

    private int FreeLane(int notBefore = 0)
    {
        int free = notBefore < _lanes.Count ? _lanes.FindIndex(notBefore, l => l is null) : -1;
        if (free >= 0)
        {
            return free;
        }

        do
        {
            _lanes.Add(null);
        }
        while (_lanes.Count <= notBefore);
        return _lanes.Count - 1;
    }
}
