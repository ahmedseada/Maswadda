using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class DecisionMatrixElementCoreTests
{
    [Fact]
    public void Default_ComputesWeightedTotalsRanksAndWinner()
    {
        var core = new DecisionMatrixElementCore();

        DecisionMatrixResult result = core.Compute();

        // A: 8*3 + 5*2 + 6*1 = 40; B: 6*3 + 9*2 + 7*1 = 43; C: 4*3 + 7*2 + 9*1 = 35.
        Assert.Equal([40m, 43m, 35m], result.Options.Select(o => o.WeightedTotal));
        Assert.Equal([2, 1, 3], result.Options.Select(o => o.Rank));
        Assert.Equal("Option B", result.Options.Single(o => o.IsWinner).Name);
        Assert.Equal(6m, result.TotalWeight);
        Assert.Equal(43.0 / 60.0 * 100, result.Options[1].Percent, 6);
        Assert.False(result.IsTie);
    }

    [Fact]
    public void Ties_ShareRankAndAreAllWinners()
    {
        var core = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        DecisionCriterion c = core.AddCriterion("Value", 2);
        DecisionOption a = core.AddOption("A");
        DecisionOption b = core.AddOption("B");
        DecisionOption d = core.AddOption("D");
        core.SetScore(a.Id, c.Id, 7);
        core.SetScore(b.Id, c.Id, 7);
        core.SetScore(d.Id, c.Id, 3);

        DecisionMatrixResult result = core.Compute();

        Assert.True(result.IsTie);
        Assert.Equal([a.Id, b.Id], result.WinnerIds);
        Assert.Equal([1, 1, 2], result.Options.Select(o => o.Rank));
    }

    [Fact]
    public void NoWinner_WhenNothingIsScoredOrThereAreNoCriteria()
    {
        var empty = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        empty.AddOption();
        Assert.False(empty.Compute().HasWinner);
        Assert.Equal(0, empty.Compute().Options[0].Percent);

        var unscored = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        unscored.AddCriterion();
        unscored.AddOption();
        Assert.False(unscored.Compute().HasWinner);
        Assert.Contains("No winner yet", unscored.ToPlainText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Editing_ClampsScoresAndWeightsAndDropsScoresOfRemovedCriteria()
    {
        var core = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        DecisionCriterion cost = core.AddCriterion("Cost", -2);
        DecisionCriterion fun = core.AddCriterion(null, 1);
        DecisionOption option = core.AddOption("  Trip \n A ");

        Assert.Equal(0, cost.Weight);
        Assert.Equal("Criterion 2", fun.Name);
        Assert.Equal("Trip A", option.Name);

        Assert.True(core.SetScore(option.Id, fun.Id, 42));
        Assert.Equal(10, core.GetScore(option.Id, fun.Id));
        Assert.True(core.SetScore(option.Id, cost.Id, -1));
        Assert.Equal(0, core.GetScore(option.Id, cost.Id));
        Assert.False(core.SetScore("missing", fun.Id, 1));

        Assert.True(core.SetWeight(cost.Id, 4));
        Assert.True(core.RenameCriterion(cost.Id, "Price"));
        Assert.True(core.RenameOption(option.Id, ""));
        Assert.Equal("Trip A", option.Name);

        Assert.True(core.RemoveCriterion(fun.Id));
        Assert.False(option.Scores.ContainsKey(fun.Id));
        Assert.True(core.RemoveOption(option.Id));
        Assert.Empty(core.Options);
    }

    [Fact]
    public void SetMaxScore_ReclampsExistingScores()
    {
        var core = new DecisionMatrixElementCore();
        DecisionOption a = core.Options[0];
        DecisionCriterion cost = core.Criteria[0];

        core.SetMaxScore(5);

        Assert.Equal(5, core.MaxScore);
        Assert.Equal(5, core.GetScore(a.Id, cost.Id));
    }

    [Fact]
    public void MoveOptionAndCriterion_ReorderRowsAndColumns()
    {
        var core = new DecisionMatrixElementCore();
        string lastOption = core.Options[2].Id;
        string firstCriterion = core.Criteria[0].Id;

        Assert.True(core.MoveOption(lastOption, 0));
        Assert.True(core.MoveCriterion(firstCriterion, 10));

        Assert.Equal(lastOption, core.Options[0].Id);
        Assert.Equal(firstCriterion, core.Criteria[^1].Id);
        Assert.False(core.MoveOption("missing", 0));
    }

    [Fact]
    public void Serialization_RoundTripsEverything()
    {
        var core = new DecisionMatrixElementCore();
        core.SetMaxScore(20);
        core.SetScore(core.Options[2].Id, core.Criteria[2].Id, 19.5m);

        DecisionMatrixElementCore reloaded = DecisionMatrixElementCore.Load(core.Save());

        Assert.Equal(20, reloaded.MaxScore);
        Assert.Equal(core.Criteria.Select(c => (c.Id, c.Name, c.Weight)), reloaded.Criteria.Select(c => (c.Id, c.Name, c.Weight)));
        Assert.Equal(core.Options.Select(o => o.Id), reloaded.Options.Select(o => o.Id));
        Assert.Equal(19.5m, reloaded.GetScore(core.Options[2].Id, core.Criteria[2].Id));
        Assert.Equal(core.Compute().WinnerIds, reloaded.Compute().WinnerIds);
    }

    [Fact]
    public void Load_RepairsDuplicateIdsAndOrphanScores()
    {
        const string stored = """
            {"criteria":[{"id":"c","name":"A","weight":1},{"id":"c","name":"B","weight":2}],
             "options":[{"id":"o","name":"X","scores":{"c":5,"ghost":9}}],"maxScore":0}
            """;

        DecisionMatrixElementCore core = DecisionMatrixElementCore.Load(stored);

        Assert.Equal(10, core.MaxScore);
        Assert.Equal(2, core.Criteria.Select(c => c.Id).Distinct().Count());
        Assert.Equal(["c"], core.Options[0].Scores.Keys);
        Assert.Equal(3, DecisionMatrixElementCore.Load("garbage").Criteria.Count);
    }

    [Fact]
    public void Markdown_IsATableWithWeightsTotalsBoldWinner_AndRightAlignedNumbers()
    {
        var core = new DecisionMatrixElementCore();

        string markdown = core.ToMarkdown("Vendor choice");

        Assert.Equal(
            "## Vendor choice\n\n" +
            "| Option | Cost (×3) | Quality (×2) | Speed (×1) | **Total** |\n" +
            "| :--- | ---: | ---: | ---: | ---: |\n" +
            "| Option A | 8 | 5 | 6 | 40 |\n" +
            "| **Option B** ✓ | 6 | 9 | 7 | **43** |\n" +
            "| Option C | 4 | 7 | 9 | 35 |\n\n" +
            "Winner: **Option B** (43 points, 72% of max)",
            markdown);
    }

    [Fact]
    public void PlainText_IsTabSeparated()
    {
        string plain = new DecisionMatrixElementCore().ToPlainText();

        string[] lines = plain.Split("\r\n");
        Assert.Equal("Option\tCost (×3)\tQuality (×2)\tSpeed (×1)\tTotal", lines[0]);
        Assert.Equal("Option B\t6\t9\t7\t43", lines[2]);
        Assert.Equal("Winner: Option B (43 points, 72% of max)", lines[^1]);
    }
}
