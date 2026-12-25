using Maswadda.Application.Git;
using Xunit;

namespace Maswadda.Tests.Git;

public sealed class CommitGraphTests
{
    [Fact]
    public void AStraightHistory_StaysInOneLane()
    {
        GraphRow[] rows = Draw(("c", "b"), ("b", "a"), ("a", ""));

        Assert.All(rows, r => Assert.Equal((0, 1), (r.Lane, r.LaneCount)));
        Assert.Equal([new GraphLine(0, 0, false, 0)], rows[0].Lines); // the newest has nothing above it
        Assert.Equal([new GraphLine(0, 0, true, 0)], rows[2].Lines); // the first has nothing below it
    }

    [Fact]
    public void AMergedBranch_LeavesAndComesBack()
    {
        GraphRow[] rows = Draw(("m", "x y"), ("y", "a"), ("x", "a"), ("a", ""));

        Assert.Equal([0, 1, 0, 0], rows.Select(r => r.Lane));
        Assert.True(rows[0].IsMerge);
        Assert.Contains(new GraphLine(0, 1, false, 1), rows[0].Lines); // to the merged branch
        Assert.Contains(new GraphLine(0, 0, true, 0), rows[1].Lines); // the main line passes by
        Assert.Contains(new GraphLine(0, 0, true, 0), rows[3].Lines);
        Assert.Contains(new GraphLine(1, 0, true, 1), rows[3].Lines); // both end at the commit they started from
        Meets(rows);
    }

    [Fact]
    public void TwoBranches_AMergeOfThree_AndAFreedLane_KeepTheirLines()
    {
        GraphRow[] rows = Draw(("t2", "b"), ("t1", "o"), ("o", "p q r"), ("q", "b"), ("r", "b"), ("p", "b"), ("b", "a"), ("s", "a"), ("a", ""));

        Assert.Equal(1, rows[1].Lane); // the tip of another branch
        Assert.Equal(3, rows[2].Lines.Count(l => !l.IsTop && l.From == 1));
        Assert.Equal(1, rows[7].Lane); // a lane that ended is used again
        Assert.Equal(2, rows[8].Lines.Count(l => l.IsTop));
        Meets(rows);
    }

    [Fact]
    public void APage_GoesOnWhereTheLastOneEnded()
    {
        (string, string)[] all = [("m", "x y"), ("y", "a"), ("x", "a"), ("a", "")];
        var graph = new CommitGraph();
        GraphRow[] first = [.. all[..2].Select(c => graph.Add(Commit(c)))];
        GraphRow[] second = [.. all[2..].Select(c => graph.Add(Commit(c)))];

        Assert.Equal(Draw(all).Select(r => string.Join(',', r.Lines)), first.Concat(second).Select(r => string.Join(',', r.Lines)));
    }

    // Every line that leaves a row at the bottom goes on at the top of the next one.
    private static void Meets(GraphRow[] rows)
    {
        for (int i = 0; i + 1 < rows.Length; i++)
        {
            Assert.Equal(
                rows[i].Lines.Where(l => !l.IsTop).Select(l => l.To).Distinct().Order(),
                rows[i + 1].Lines.Where(l => l.IsTop).Select(l => l.From).Distinct().Order());
        }
    }

    private static GraphRow[] Draw(params (string, string)[] commits)
    {
        var graph = new CommitGraph();
        return [.. commits.Select(c => graph.Add(Commit(c)))];
    }

    private static GitCommit Commit((string Hash, string Parents) c) =>
        new(c.Hash, c.Parents.Split(' ', StringSplitOptions.RemoveEmptyEntries), "A", default, [], c.Hash, string.Empty);
}
