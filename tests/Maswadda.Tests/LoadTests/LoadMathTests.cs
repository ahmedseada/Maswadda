using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Infrastructure.LoadTests;
using Xunit;

namespace Maswadda.Tests.LoadTests;

/// <summary>The limits, the statistics with values that are known, and what is stored.</summary>
public sealed class LoadMathTests
{
    [Fact]
    public void TheNumbers_OfKnownTimes_AreRight()
    {
        LoadNumbers n = LoadNumbers.From(Enumerable.Range(1, 100).Select(i => (double)i).Reverse(), ["Status 500", "No connection", "Status 500"], 2);
        Assert.Equal((103, 3, 100), (n.Count, n.Failed, n.Good));
        Assert.Equal((50.5, 95.0, 100.0, 51.5), (n.Typical, n.High, n.Slowest, n.PerSecond));
        Assert.Equal([new LoadFailure("Status 500", 2), new LoadFailure("No connection", 1)], n.Reasons);
    }

    [Theory]
    [InlineData(new double[] { }, 0, 0)]
    [InlineData(new[] { 7.0 }, 7, 7)]
    [InlineData(new[] { 1.0, 9.0 }, 5, 9)]
    [InlineData(new[] { 1.0, 2.0, 1000.0 }, 2, 1000)]
    public void AFewValues_HaveTheRightMiddle(double[] times, double typical, double high)
    {
        LoadNumbers n = LoadNumbers.From(times, [], 1);
        Assert.Equal((typical, high), (n.Typical, n.High));
    }

    [Fact]
    public void Of20Values_The19thIsThe95Percent() =>
        Assert.Equal(19, LoadNumbers.Percentile([.. Enumerable.Range(1, 20).Select(i => (double)i)], 95));

    [Fact]
    public void ManyReasons_AreGathered()
    {
        LoadNumbers n = LoadNumbers.From([], Enumerable.Range(400, 50).Select(i => $"Status {i}"), 1);
        Assert.Equal((LoadNumbers.MaxReasons, 50, "Other"), (n.Reasons.Count, n.Reasons.Sum(r => r.Count), n.Reasons[^1].Reason));
    }

    /// <summary>The published two-sided 5 % limits of the rank test: U = 2 for 5 and 5, U = 23 for 10 and 10.</summary>
    [Fact]
    public void TheRankTest_HasThePublishedChances()
    {
        Assert.Equal(2.0 / 252, LoadComparison.ChanceOf([1, 2, 3, 4, 5], [6, 7, 8, 9, 10]), 12);
        Assert.Equal(2.0 / 252, LoadComparison.ChanceOf([6, 7, 8, 9, 10], [1, 2, 3, 4, 5]), 12);
        Assert.Equal(1, LoadComparison.ChanceOf([1, 1, 1, 1, 1], [1, 1, 1, 1, 1]));
        Assert.True(LoadComparison.ChanceOf([1, 2, 3, 4, 7], [5, 6, 8, 9, 10]) < 0.05); // U = 2
        Assert.True(LoadComparison.ChanceOf([1, 2, 3, 4, 8], [5, 6, 7, 9, 10]) > 0.05); // U = 3

        // U = 23 and 24 for 10 and 10: the first ten, with one value moved up behind some of the others.
        double[] others = [.. Enumerable.Range(1, 10).Select(i => i * 10.0)];
        Assert.InRange(LoadComparison.ChanceOf([1, 2, 3, 4, 5, 6, 7, 35, 105, 106], others), 0.04, 0.05); // 3 + 10 + 10
        Assert.InRange(LoadComparison.ChanceOf([1, 2, 3, 4, 5, 6, 7, 45, 105, 106], others), 0.05, 0.06); // 4 + 10 + 10
    }

    [Fact]
    public void TooClose_IsSaid_AndAClearDifferenceToo()
    {
        Assert.Equal(LoadVerdict.Same, LoadComparison.Of([10, 11, 12, 13, 14], [10.5, 11.5, 12.5, 13.5, 14.5])!.Verdict);
        Assert.Equal(LoadVerdict.Same, LoadComparison.Of([100, 100.1, 100.2, 100.3, 100.4], [101, 101.1, 101.2, 101.3, 101.4])!.Verdict); // always 1 % more: nobody feels it
        LoadComparison slower = LoadComparison.Of([10, 11, 12, 13, 14], [20, 21, 24, 25, 26])!;
        Assert.Equal((LoadVerdict.Slower, 2.0), (slower.Verdict, slower.Factor));
        Assert.Equal(LoadVerdict.Faster, LoadComparison.Of([20, 21, 24, 25, 26], [10, 11, 12, 13, 14])!.Verdict);
        Assert.Equal(LoadVerdict.Same, LoadComparison.Of([10, 11, 12, 13, 14], [10, 11, 12, 13, 900])!.Verdict); // one slow run decides nothing
        Assert.Null(LoadComparison.Of([1, 2, 3, 4], [5, 6, 7, 8, 9]));
    }

    [Fact]
    public void AStressTest_EndsWhereItFailsOrSlowsDown()
    {
        LoadStep one = Step(1, 10), good = Step(10, 25), slow = Step(50, 31), failing = Step(20, 10, failed: 6);
        Assert.Equal((LoadBreak.None, 10), LoadStress.Judge([one, good]));
        Assert.Equal((LoadBreak.Slow, 10), LoadStress.Judge([one, good, slow]));
        Assert.Equal((LoadBreak.Failed, 1), LoadStress.Judge([one, failing]));
        Assert.Equal((LoadBreak.Failed, 0), LoadStress.Judge([Step(1, 0, failed: 100)]));
        Assert.Equal((LoadBreak.None, 2), LoadStress.Judge([Step(1, 0.1), Step(2, 0.9)])); // nine times, but below a millisecond

        static LoadStep Step(int atOnce, double typical, int failed = 0) => new(atOnce, new LoadNumbers(100, failed, typical, typical, typical, 1, 1, []));
    }

    [Fact]
    public void NoPlan_GoesOverTheLimits()
    {
        int[] values = [int.MinValue, -1, 0, 1, 7, 199, 5_000, 10_000, int.MaxValue];
        foreach (int requests in values)
        {
            foreach (int atOnce in values)
            {
                foreach (bool isCommand in new[] { false, true })
                {
                    foreach (int runs in new[] { 0, 5, 20, int.MaxValue })
                    {
                        Check(LoadPlan.Benchmark(requests, atOnce, runs, int.MaxValue, isCommand), isCommand);
                        Check(LoadPlan.Benchmark(requests, atOnce, runs, 60, isCommand, isComparison: true), isCommand);
                    }

                    Check(LoadPlan.Load(requests, atOnce, 0, isCommand), isCommand);
                    Check(LoadPlan.Stress(atOnce, requests, isCommand), isCommand);
                }
            }
        }

        Assert.Equal((100, 10, 100), (LoadPlan.Load(100, 10, 60).Requests, LoadPlan.Load(100, 10, 60).AtOnce, LoadPlan.Load(100, 10, 60).Total));
        Assert.Equal([1, 2, 5, 10, 20, 50, 100, 200], LoadPlan.Stress(200, 60).Steps);

        static void Check(LoadPlan plan, bool isCommand)
        {
            Assert.InRange(plan.Total, 1, isCommand ? LoadPlan.MaxCommands : LoadPlan.MaxRequests);
            Assert.InRange(plan.AtOnce, 1, isCommand ? LoadPlan.MaxCommandsAtOnce : LoadPlan.MaxAtOnce);
            Assert.InRange(plan.Limit.TotalSeconds, 1, LoadPlan.MaxSeconds);
            Assert.All(plan.Steps, s => Assert.InRange(s, 1, LoadPlan.MaxAtOnce));
        }
    }

    [Theory]
    [InlineData("http://localhost:5000/", true)]
    [InlineData("https://shop.localhost/", true)]
    [InlineData("http://127.0.0.1/", true)]
    [InlineData("http://127.8.9.10/", true)]
    [InlineData("http://2130706433/", true)] // 127.0.0.1 written as one number
    [InlineData("http://[::1]:80/", true)]
    [InlineData("http://[::ffff:127.0.0.1]/", true)]
    [InlineData("http://localhost.example.com/", false)]
    [InlineData("http://notlocalhost/", false)]
    [InlineData("http://127.0.0.1.example.com/", false)]
    [InlineData("http://0.0.0.0/", false)]
    [InlineData("http://192.168.1.4/", false)]
    [InlineData("http://[::ffff:10.0.0.1]/", false)]
    [InlineData("http://localhost@example.com/", false)]
    public void OnlyAddressesOfThisComputer_AreLocal(string address, bool isLocal) => Assert.Equal(isLocal, LoadTargets.IsThisComputer(new Uri(address)));

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"mode":99,"requests":-5,"atOnce":999999,"upTo":0,"seconds":99999,"runs":1,"target":null,"load":{"numbers":null,"steps":null,"runs":null}}""")]
    [InlineData("""{"target":{"address":null},"stress":{"at":"2026-01-01T00:00:00Z","mark":null,"numbers":{"count":-1,"failed":9,"typical":-3,"reasons":[null]},"steps":[null,{"atOnce":-1,"numbers":null}]}}""")]
    public void BrokenStoredText_IsBroughtIntoItsLimits(string stored)
    {
        LoadTestElementCore core = LoadTestElementCore.Load(stored);
        Assert.True(Enum.IsDefined(core.Data.Mode));
        Assert.InRange(core.Data.Requests, 1, LoadPlan.MaxRequests);
        Assert.InRange(core.Data.AtOnce, 1, LoadPlan.MaxAtOnce);
        Assert.InRange(core.Data.Seconds, 1, LoadPlan.MaxSeconds);
        Assert.True(core.Data.Target.IsEmpty);
        Assert.Equal(string.Empty, core.ToPlainText());
        Assert.Equal(core.Save(), LoadTestElementCore.Load(core.Save()).Save());
    }
}
