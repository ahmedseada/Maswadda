using System.Text;
using Maswadda.Application.Elements.Shared;

namespace Maswadda.Application.Elements.DecisionMatrix;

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
public sealed class DecisionMatrixData
{
    public List<DecisionCriterion> Criteria { get; set; } = [];

    public List<DecisionOption> Options { get; set; } = [];

    /// <summary>Highest score a cell can hold (scores range from 0 to this).</summary>
    public decimal MaxScore { get; set; } = DecisionMatrixCore.DefaultMaxScore;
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
public sealed class DecisionMatrixCore : IElementCore
{
    public const decimal DefaultMaxScore = 10;

    private readonly DecisionMatrixData _data;

    public DecisionMatrixCore()
        : this(CreateDefaultData())
    {
    }

    public DecisionMatrixCore(DecisionMatrixData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        Normalize();
    }

    public static DecisionMatrixData CreateDefaultData()
    {
        var core = new DecisionMatrixCore(new DecisionMatrixData());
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
        return core._data;
    }

    /// <summary>Loads a card's TextContent, or the sample matrix when it is empty or unreadable.</summary>
    public static DecisionMatrixCore FromJson(string? textContent) =>
        new(ElementDataLoader.LoadOrDefault(textContent, CreateDefaultData));

    public string ToJson() => ElementJson.Serialize(_data);

    public IReadOnlyList<DecisionCriterion> Criteria => _data.Criteria;

    public IReadOnlyList<DecisionOption> Options => _data.Options;

    public decimal MaxScore => _data.MaxScore;

    public DecisionOption AddOption(string? name = null)
    {
        var option = new DecisionOption
        {
            Id = ElementIds.New(),
            Name = CleanName(name, $"Option {_data.Options.Count + 1}")
        };
        _data.Options.Add(option);
        return option;
    }

    public bool RemoveOption(string optionId) => _data.Options.RemoveAll(o => o.Id == optionId) > 0;

    public bool RenameOption(string optionId, string? name)
    {
        DecisionOption? option = FindOption(optionId);
        if (option is null)
        {
            return false;
        }

        option.Name = CleanName(name, option.Name);
        return true;
    }

    public DecisionCriterion AddCriterion(string? name = null, decimal weight = 1)
    {
        var criterion = new DecisionCriterion
        {
            Id = ElementIds.New(),
            Name = CleanName(name, $"Criterion {_data.Criteria.Count + 1}"),
            Weight = Math.Max(0, weight)
        };
        _data.Criteria.Add(criterion);
        return criterion;
    }

    /// <summary>Removes a criterion and every score given for it.</summary>
    public bool RemoveCriterion(string criterionId)
    {
        if (_data.Criteria.RemoveAll(c => c.Id == criterionId) == 0)
        {
            return false;
        }

        foreach (DecisionOption option in _data.Options)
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

        criterion.Name = CleanName(name, criterion.Name);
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

        option.Scores[criterionId] = Math.Clamp(score, 0, _data.MaxScore);
        return true;
    }

    /// <summary>A cell's score (0 when not scored yet).</summary>
    public decimal GetScore(string optionId, string criterionId) =>
        FindOption(optionId)?.Scores.GetValueOrDefault(criterionId) ?? 0;

    /// <summary>Changes the score scale (at least 1); existing scores above it are clamped.</summary>
    public void SetMaxScore(decimal maxScore)
    {
        _data.MaxScore = Math.Max(1, maxScore);
        foreach (DecisionOption option in _data.Options)
        {
            foreach (string key in option.Scores.Keys.ToList())
            {
                option.Scores[key] = Math.Clamp(option.Scores[key], 0, _data.MaxScore);
            }
        }
    }

    /// <summary>Moves an option to <paramref name="newIndex"/> (clamped).</summary>
    public bool MoveOption(string optionId, int newIndex) => ListReorder.Move(_data.Options, o => o.Id == optionId, newIndex);

    /// <summary>Moves a criterion to <paramref name="newIndex"/> (clamped).</summary>
    public bool MoveCriterion(string criterionId, int newIndex) => ListReorder.Move(_data.Criteria, c => c.Id == criterionId, newIndex);

    /// <summary>
    /// Weighted totals, percent of the best possible total (Σ weights × max score), dense ranks (ties share a rank)
    /// and the winner(s): the highest total when it is above zero.
    /// </summary>
    public DecisionMatrixResult Compute()
    {
        decimal totalWeight = _data.Criteria.Sum(c => c.Weight);
        decimal bestPossible = totalWeight * _data.MaxScore;
        List<(DecisionOption Option, decimal Total)> totals = _data.Options
            .Select(o => (o, _data.Criteria.Sum(c => c.Weight * o.Scores.GetValueOrDefault(c.Id))))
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
    public string ToPlainText()
    {
        DecisionMatrixResult result = Compute();
        var sb = new StringBuilder();
        sb.Append("Option");
        foreach (DecisionCriterion criterion in _data.Criteria)
        {
            sb.Append('\t').Append(criterion.Name).Append(" (×").Append(InvariantNumber.Format(criterion.Weight)).Append(')');
        }

        sb.Append("\tTotal\n");
        foreach (DecisionOptionResult row in result.Options)
        {
            sb.Append(row.Name);
            foreach (DecisionCriterion criterion in _data.Criteria)
            {
                sb.Append('\t').Append(InvariantNumber.Format(GetScore(row.OptionId, criterion.Id)));
            }

            sb.Append('\t').Append(InvariantNumber.Format(row.WeightedTotal)).Append('\n');
        }

        sb.Append(WinnerLine(result, markdown: false));
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The title heading, a Markdown table (criteria with weights, a bold total column, winner in bold) and the winner line.</summary>
    public string ToMarkdown(string title)
    {
        DecisionMatrixResult result = Compute();
        var headers = new List<string> { "Option" };
        headers.AddRange(_data.Criteria.Select(c => $"{MarkdownText.Cell(c.Name)} (×{InvariantNumber.Format(c.Weight)})"));
        headers.Add("**Total**");

        var alignments = new List<MarkdownAlign> { MarkdownAlign.Left };
        alignments.AddRange(_data.Criteria.Select(_ => MarkdownAlign.Right));
        alignments.Add(MarkdownAlign.Right);

        IEnumerable<IReadOnlyList<string>> rows = result.Options.Select(row =>
        {
            var cells = new List<string> { row.IsWinner ? $"**{MarkdownText.Cell(row.Name)}** ✓" : MarkdownText.Cell(row.Name) };
            cells.AddRange(_data.Criteria.Select(c => InvariantNumber.Format(GetScore(row.OptionId, c.Id))));
            string total = InvariantNumber.Format(row.WeightedTotal);
            cells.Add(row.IsWinner ? $"**{total}**" : total);
            return (IReadOnlyList<string>)cells;
        });

        string table = MarkdownText.Table(headers, rows, alignments);
        return MarkdownText.Document(title, table + "\n\n" + WinnerLine(result, markdown: true));
    }

    private string WinnerLine(DecisionMatrixResult result, bool markdown)
    {
        if (!result.HasWinner)
        {
            return "No winner yet: add criteria with weights and score the options.";
        }

        List<DecisionOptionResult> winners = result.Options.Where(o => o.IsWinner).ToList();
        string names = string.Join(", ", winners.Select(w => markdown ? $"**{MarkdownText.EscapeInline(w.Name)}**" : w.Name));
        string percent = InvariantNumber.Format(winners[0].Percent, 0);
        return result.IsTie
            ? $"Tie: {names} ({InvariantNumber.Format(winners[0].WeightedTotal)} points, {percent}% of max)"
            : $"Winner: {names} ({InvariantNumber.Format(winners[0].WeightedTotal)} points, {percent}% of max)";
    }

    private void Normalize()
    {
        _data.Criteria ??= [];
        _data.Options ??= [];
        _data.Criteria.RemoveAll(c => c is null);
        _data.Options.RemoveAll(o => o is null);
        if (_data.MaxScore <= 0)
        {
            _data.MaxScore = DefaultMaxScore;
        }

        ElementIds.EnsureUnique(_data.Criteria, c => c.Id, (c, id) => c.Id = id);
        ElementIds.EnsureUnique(_data.Options, o => o.Id, (o, id) => o.Id = id);
        var criterionIds = _data.Criteria.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (DecisionCriterion criterion in _data.Criteria)
        {
            criterion.Name = CleanName(criterion.Name, "Criterion");
            criterion.Weight = Math.Max(0, criterion.Weight);
        }

        foreach (DecisionOption option in _data.Options)
        {
            option.Name = CleanName(option.Name, "Option");
            option.Scores = (option.Scores ?? [])
                .Where(pair => criterionIds.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => Math.Clamp(pair.Value, 0, _data.MaxScore), StringComparer.Ordinal);
        }
    }

    private DecisionOption? FindOption(string id) => _data.Options.Find(o => o.Id == id);

    private DecisionCriterion? FindCriterion(string id) => _data.Criteria.Find(c => c.Id == id);

    private static string CleanName(string? name, string fallback)
    {
        string clean = MarkdownText.OneLine(name);
        return clean.Length == 0 ? fallback : clean;
    }
}
