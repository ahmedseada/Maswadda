namespace Maswadda.Application.Elements;

/// <summary>A column of the matrix: what options are judged on, and how much it counts.</summary>
public sealed class DecisionCriterion
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Relative importance (0 or more).</summary>
    public decimal Weight { get; set; } = 1;
}

/// <summary>A row of the matrix: one choice with a score per criterion (keyed by criterion id).</summary>
public sealed class DecisionOption
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Dictionary<string, decimal> Scores { get; set; } = [];
}

/// <summary>Stored data of a DecisionMatrix card.</summary>
public sealed class DecisionMatrixElementData
{
    public List<DecisionCriterion> Criteria { get; set; } = [];

    public List<DecisionOption> Options { get; set; } = [];

    /// <summary>Highest score a cell can hold (scores range from 0 to this).</summary>
    public decimal MaxScore { get; set; } = DecisionMatrixElementCore.DefaultMaxScore;
}

/// <summary>Computed standing of one option.</summary>
public sealed record DecisionOptionResult(string OptionId, string Name, decimal WeightedTotal, double Percent, int Rank, bool IsWinner);

/// <summary>Computed totals for every option, in row order, and the winner(s).</summary>
public sealed record DecisionMatrixResult(IReadOnlyList<DecisionOptionResult> Options, IReadOnlyList<string> WinnerIds, decimal TotalWeight)
{
    public bool HasWinner => WinnerIds.Count > 0;

    public bool IsTie => WinnerIds.Count > 1;
}

/// <summary>
/// DecisionMatrix element core: options × criteria with weights and a score per cell, weighted totals (Σ weight × score),
/// percent of the best possible total, ranks and the winner.
/// </summary>
public sealed partial class DecisionMatrixElementCore : ElementCoreBase<DecisionMatrixElementData>
{
    public const decimal DefaultMaxScore = 10;

    public DecisionMatrixElementCore(DecisionMatrixElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Normalize();
    }

    public static DecisionMatrixElementData CreateDefaultData()
    {
        var core = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        DecisionCriterion cost = core.AddCriterion("Cost", 3);
        DecisionCriterion quality = core.AddCriterion("Quality", 2);
        DecisionCriterion speed = core.AddCriterion("Speed", 1);
        DecisionOption a = core.AddOption("Option A");
        DecisionOption b = core.AddOption("Option B");
        DecisionOption c = core.AddOption("Option C");
        core.SetScore(a.Id, cost.Id, 8);
        core.SetScore(a.Id, quality.Id, 5);
        core.SetScore(a.Id, speed.Id, 6);
        core.SetScore(b.Id, cost.Id, 6);
        core.SetScore(b.Id, quality.Id, 9);
        core.SetScore(b.Id, speed.Id, 7);
        core.SetScore(c.Id, cost.Id, 4);
        core.SetScore(c.Id, quality.Id, 7);
        core.SetScore(c.Id, speed.Id, 9);
        return core.Data;
    }

    /// <summary>Loads a card's TextContent, or the sample matrix when it is empty or unreadable.</summary>
    public static DecisionMatrixElementCore Load(string? stored) => new(LoadData(stored, CreateDefaultData));

    public IReadOnlyList<DecisionCriterion> Criteria => Data.Criteria;

    public IReadOnlyList<DecisionOption> Options => Data.Options;

    public decimal MaxScore => Data.MaxScore;

    public DecisionOption AddOption(string? name = null)
    {
        var option = new DecisionOption
        {
            Id = ElementIds.New(),
            Name = ElementText.OneLineOr(name, $"Option {Data.Options.Count + 1}")
        };
        Data.Options.Add(option);
        return option;
    }

    public bool RemoveOption(string optionId) => Data.Options.RemoveAll(o => o.Id == optionId) > 0;

    public bool RenameOption(string optionId, string? name)
    {
        DecisionOption? option = FindOption(optionId);
        if (option is null)
        {
            return false;
        }

        option.Name = ElementText.OneLineOr(name, option.Name);
        return true;
    }

    public DecisionCriterion AddCriterion(string? name = null, decimal weight = 1)
    {
        var criterion = new DecisionCriterion
        {
            Id = ElementIds.New(),
            Name = ElementText.OneLineOr(name, $"Criterion {Data.Criteria.Count + 1}"),
            Weight = Math.Max(0, weight)
        };
        Data.Criteria.Add(criterion);
        return criterion;
    }

    /// <summary>Removes a criterion and every score given for it.</summary>
    public bool RemoveCriterion(string criterionId)
    {
        if (Data.Criteria.RemoveAll(c => c.Id == criterionId) == 0)
        {
            return false;
        }

        foreach (DecisionOption option in Data.Options)
        {
            option.Scores.Remove(criterionId);
        }

        return true;
    }

    public bool RenameCriterion(string criterionId, string? name)
    {
        DecisionCriterion? criterion = FindCriterion(criterionId);
        if (criterion is null)
        {
            return false;
        }

        criterion.Name = ElementText.OneLineOr(name, criterion.Name);
        return true;
    }

    /// <summary>Sets a weight (negative values become 0).</summary>
    public bool SetWeight(string criterionId, decimal weight)
    {
        DecisionCriterion? criterion = FindCriterion(criterionId);
        if (criterion is null)
        {
            return false;
        }

        criterion.Weight = Math.Max(0, weight);
        return true;
    }

    /// <summary>Sets a cell's score, clamped to 0…<see cref="MaxScore"/>.</summary>
    public bool SetScore(string optionId, string criterionId, decimal score)
    {
        DecisionOption? option = FindOption(optionId);
        if (option is null || FindCriterion(criterionId) is null)
        {
            return false;
        }

        option.Scores[criterionId] = Math.Clamp(score, 0, Data.MaxScore);
        return true;
    }

    /// <summary>A cell's score (0 when not scored yet).</summary>
    public decimal GetScore(string optionId, string criterionId) =>
        FindOption(optionId)?.Scores.GetValueOrDefault(criterionId) ?? 0;

    /// <summary>Changes the score scale (at least 1); existing scores above it are clamped.</summary>
    public void SetMaxScore(decimal maxScore)
    {
        Data.MaxScore = Math.Max(1, maxScore);
        foreach (DecisionOption option in Data.Options)
        {
            foreach (string key in option.Scores.Keys.ToList())
            {
                option.Scores[key] = Math.Clamp(option.Scores[key], 0, Data.MaxScore);
            }
        }
    }

    /// <summary>Moves an option to <paramref name="newIndex"/> (clamped).</summary>
    public bool MoveOption(string optionId, int newIndex) => ListReorder.Move(Data.Options, o => o.Id == optionId, newIndex);

    /// <summary>Moves a criterion to <paramref name="newIndex"/> (clamped).</summary>
    public bool MoveCriterion(string criterionId, int newIndex) => ListReorder.Move(Data.Criteria, c => c.Id == criterionId, newIndex);

    /// <summary>
    /// Weighted totals, percent of the best possible total (Σ weights × max score), dense ranks (ties share a rank)
    /// and the winner(s): the highest total when it is above zero.
    /// </summary>
    public DecisionMatrixResult Compute()
    {
        decimal totalWeight = Data.Criteria.Sum(c => c.Weight);
        decimal bestPossible = totalWeight * Data.MaxScore;
        List<(DecisionOption Option, decimal Total)> totals = Data.Options
            .Select(o => (o, Data.Criteria.Sum(c => c.Weight * o.Scores.GetValueOrDefault(c.Id))))
            .ToList();

        decimal best = totals.Count == 0 ? 0 : totals.Max(t => t.Total);
        List<decimal> distinctDescending = totals.Select(t => t.Total).Distinct().OrderDescending().ToList();
        var winners = best > 0 ? totals.Where(t => t.Total == best).Select(t => t.Option.Id).ToList() : [];

        List<DecisionOptionResult> results = totals
            .Select(t => new DecisionOptionResult(
                t.Option.Id,
                t.Option.Name,
                t.Total,
                bestPossible > 0 ? (double)(t.Total / bestPossible * 100) : 0,
                distinctDescending.IndexOf(t.Total) + 1,
                winners.Contains(t.Option.Id)))
            .ToList();
        return new DecisionMatrixResult(results, winners, totalWeight);
    }

    /// <summary>Tab-separated table (pastes into spreadsheets) with a total column, then the winner line.</summary>
    public override string ToPlainText()
    {
        DecisionMatrixResult result = Compute();
        IEnumerable<IReadOnlyList<string>> rows = new[] { HeaderCells(bold: false) }
            .Concat(result.Options.Select(row => RowCells(row, bold: false)));
        return DelimitedTextParser.Write(rows, '\t') + "\r\n" + WinnerLine(result, markdown: false);
    }

    /// <summary>The title heading, a Markdown table (criteria with weights, a bold total column, winner in bold) and the winner line.</summary>
    public override string ToMarkdown(string title)
    {
        DecisionMatrixResult result = Compute();
        // Option names left-aligned, every number (scores and the total) right-aligned.
        List<MarkdownAlignment> alignments = [MarkdownAlignment.Left, .. Enumerable.Repeat(MarkdownAlignment.Right, Data.Criteria.Count + 1)];
        string table = MarkdownBlocks.Table(HeaderCells(bold: true), result.Options.Select(row => RowCells(row, bold: true)), alignments);
        return MarkdownBlocks.Heading(title) + table + "\n\n" + WinnerLine(result, markdown: true);
    }

    private List<string> HeaderCells(bool bold)
    {
        var cells = new List<string> { "Option" };
        cells.AddRange(Data.Criteria.Select(c => $"{c.Name} (×{InvariantNumber.Format(c.Weight)})"));
        cells.Add(bold ? "**Total**" : "Total");
        return cells;
    }

    private List<string> RowCells(DecisionOptionResult row, bool bold)
    {
        bool emphasize = bold && row.IsWinner;
        string total = InvariantNumber.Format(row.WeightedTotal);
        var cells = new List<string> { emphasize ? $"**{row.Name}** ✓" : row.Name };
        cells.AddRange(Data.Criteria.Select(c => InvariantNumber.Format(GetScore(row.OptionId, c.Id))));
        cells.Add(emphasize ? $"**{total}**" : total);
        return cells;
    }

    private string WinnerLine(DecisionMatrixResult result, bool markdown)
    {
        if (!result.HasWinner)
        {
            return "No winner yet: add criteria with weights and score the options.";
        }

        List<DecisionOptionResult> winners = result.Options.Where(o => o.IsWinner).ToList();
        string names = string.Join(", ", winners.Select(w => markdown ? $"**{MarkdownBlocks.EscapeInline(w.Name)}**" : w.Name));
        string percent = InvariantNumber.Format(winners[0].Percent, 0);
        return result.IsTie
            ? $"Tie: {names} ({InvariantNumber.Format(winners[0].WeightedTotal)} points, {percent}% of max)"
            : $"Winner: {names} ({InvariantNumber.Format(winners[0].WeightedTotal)} points, {percent}% of max)";
    }

    private void Normalize()
    {
        Data.Criteria ??= [];
        Data.Options ??= [];
        Data.Criteria.RemoveAll(c => c is null);
        Data.Options.RemoveAll(o => o is null);
        if (Data.MaxScore <= 0)
        {
            Data.MaxScore = DefaultMaxScore;
        }

        ElementIds.EnsureUnique(Data.Criteria, c => c.Id, (c, id) => c.Id = id);
        ElementIds.EnsureUnique(Data.Options, o => o.Id, (o, id) => o.Id = id);
        var criterionIds = Data.Criteria.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (DecisionCriterion criterion in Data.Criteria)
        {
            criterion.Name = ElementText.OneLineOr(criterion.Name, "Criterion");
            criterion.Weight = Math.Max(0, criterion.Weight);
        }

        foreach (DecisionOption option in Data.Options)
        {
            option.Name = ElementText.OneLineOr(option.Name, "Option");
            option.Scores = (option.Scores ?? [])
                .Where(pair => criterionIds.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => Math.Clamp(pair.Value, 0, Data.MaxScore), StringComparer.Ordinal);
        }
    }

    private DecisionOption? FindOption(string id) => Data.Options.Find(o => o.Id == id);

    private DecisionCriterion? FindCriterion(string id) => Data.Criteria.Find(c => c.Id == id);

}
