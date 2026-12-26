using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Weighted decision matrix: options × criteria, clamped scores, totals, rank and the winner (ties shown).</summary>
public sealed class DecisionMatrixElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.DecisionMatrix;
    public override string DisplayName => "Decision Matrix";
    public override IReadOnlyList<string> OtherNames => ["compare", "choose", "score", "pros and cons", "قرار", "مقارنة"];
    public override string Description => "Score options against weighted criteria; totals, rank and the winner update as you type (ties shown)";
    public override string BadgeText => "DECIDE";
    public override string BadgeColor => "#4F46E5";
    public override string IconKey => "IconElementDecisionMatrix";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 40;
    public override Size DefaultSize => new(540, 280);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/DecisionMatrix/DecisionMatrixElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => DecisionMatrixElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new DecisionMatrixElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new DecisionMatrixElementViewModel(this, model, services);
}

/// <summary>A criterion column header: name, weight and remove.</summary>
public sealed class DecisionCriterionViewModel : ObservableObject
{
    private readonly DecisionMatrixElementViewModel _owner;
    private string _name;
    private string _weightText;

    public DecisionCriterionViewModel(DecisionMatrixElementViewModel owner, DecisionCriterion criterion)
    {
        _owner = owner;
        Id = criterion.Id;
        _name = criterion.Name;
        _weightText = InvariantNumber.Format(criterion.Weight);
        CommitCommand = new AsyncRelayCommand(() => _owner.CommitCriterionAsync(this), onError: owner.ReportError, allowReentrancy: true);
    }

    public string Id { get; }

    public DecisionMatrixElementViewModel Owner => _owner;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _owner.RenameCriterion(Id, _name);
            }
        }
    }

    /// <summary>Weight as typed ("3", "0.5"); applied as soon as it parses, normalized when the box loses focus.</summary>
    public string WeightText
    {
        get => _weightText;
        set
        {
            if (SetProperty(ref _weightText, value ?? string.Empty) && InvariantNumber.TryParse(_weightText, out decimal weight))
            {
                _owner.SetWeight(Id, weight);
            }
        }
    }

    /// <summary>Normalizes the typed values and saves (bound to the boxes' LostFocus).</summary>
    public ICommand CommitCommand { get; }

    internal void Normalize(DecisionCriterion criterion)
    {
        _name = criterion.Name;
        _weightText = InvariantNumber.Format(criterion.Weight);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(WeightText));
    }
}

/// <summary>One score cell (option × criterion).</summary>
public sealed class DecisionScoreViewModel : ObservableObject
{
    private readonly DecisionMatrixElementViewModel _owner;
    private string _scoreText;

    public DecisionScoreViewModel(DecisionMatrixElementViewModel owner, string optionId, string criterionId, decimal score)
    {
        _owner = owner;
        OptionId = optionId;
        CriterionId = criterionId;
        _scoreText = InvariantNumber.Format(score);
        CommitCommand = new AsyncRelayCommand(() => _owner.CommitScoreAsync(this), onError: owner.ReportError, allowReentrancy: true);
    }

    public string OptionId { get; }

    public string CriterionId { get; }

    /// <summary>Score as typed; clamped to 0 – max when applied, shown clamped when the box loses focus.</summary>
    public string ScoreText
    {
        get => _scoreText;
        set
        {
            if (SetProperty(ref _scoreText, value ?? string.Empty) && InvariantNumber.TryParse(_scoreText, out decimal score))
            {
                _owner.SetScore(OptionId, CriterionId, score);
            }
        }
    }

    public ICommand CommitCommand { get; }

    internal void Normalize(decimal score)
    {
        _scoreText = InvariantNumber.Format(score);
        OnPropertyChanged(nameof(ScoreText));
    }
}

/// <summary>One option row: name, scores, weighted total, rank and winner highlight.</summary>
public sealed class DecisionOptionViewModel : ObservableObject
{
    private readonly DecisionMatrixElementViewModel _owner;
    private string _name;
    private string _totalText = "0";
    private string _rankText = string.Empty;
    private string _percentText = string.Empty;
    private bool _isWinner;

    public DecisionOptionViewModel(DecisionMatrixElementViewModel owner, DecisionOption option, IReadOnlyList<DecisionScoreViewModel> scores)
    {
        _owner = owner;
        Id = option.Id;
        _name = option.Name;
        Scores = scores;
        CommitCommand = new AsyncRelayCommand(() => _owner.CommitOptionAsync(this), onError: owner.ReportError, allowReentrancy: true);
    }

    public string Id { get; }

    public DecisionMatrixElementViewModel Owner => _owner;

    public IReadOnlyList<DecisionScoreViewModel> Scores { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _owner.RenameOption(Id, _name);
            }
        }
    }

    public string TotalText
    {
        get => _totalText;
        private set => SetProperty(ref _totalText, value);
    }

    /// <summary>"#1" (dense rank: tied totals share a rank).</summary>
    public string RankText
    {
        get => _rankText;
        private set => SetProperty(ref _rankText, value);
    }

    /// <summary>"72%" of the best possible total.</summary>
    public string PercentText
    {
        get => _percentText;
        private set => SetProperty(ref _percentText, value);
    }

    public bool IsWinner
    {
        get => _isWinner;
        private set => SetProperty(ref _isWinner, value);
    }

    public ICommand CommitCommand { get; }

    internal void Apply(DecisionOptionResult? result)
    {
        TotalText = InvariantNumber.Format(result?.WeightedTotal ?? 0);
        RankText = result is null ? string.Empty : $"#{result.Rank}";
        PercentText = result is null ? string.Empty : $"{InvariantNumber.Format(result.Percent, 0)}%";
        IsWinner = result?.IsWinner == true;
    }

    internal void Normalize(string name)
    {
        _name = name;
        OnPropertyChanged(nameof(Name));
    }
}

/// <summary>Decision matrix view model: an editable grid over <see cref="DecisionMatrixElementCore"/> with live results.</summary>
public sealed class DecisionMatrixElementViewModel : CoreElementViewModel<DecisionMatrixElementCore>
{
    private IReadOnlyList<DecisionCriterionViewModel> _criteria = [];
    private IReadOnlyList<DecisionOptionViewModel> _options = [];
    private string _maxScoreText = "10";
    private string _resultText = string.Empty;
    private bool _isTie;

    public DecisionMatrixElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddOptionCommand = CoreCommand(core => core.AddOption(), "Add Option");
        AddCriterionCommand = CoreCommand(core => core.AddCriterion(), "Add Criterion");
        RemoveOptionCommand = CoreCommand<DecisionOptionViewModel>((core, o) => core.RemoveOption(o.Id), "Remove Option");
        RemoveCriterionCommand = CoreCommand<DecisionCriterionViewModel>((core, c) => core.RemoveCriterion(c.Id), "Remove Criterion");
        MoveOptionUpCommand = CoreCommand<DecisionOptionViewModel>((core, o) => core.MoveOption(o.Id, IndexOfOption(o.Id) - 1), "Move Option");
        MoveOptionDownCommand = CoreCommand<DecisionOptionViewModel>((core, o) => core.MoveOption(o.Id, IndexOfOption(o.Id) + 1), "Move Option");
        CommitMaxScoreCommand = new AsyncRelayCommand(CommitMaxScoreAsync, onError: ReportError, allowReentrancy: true);
    }

    public ICommand AddOptionCommand { get; }
    public ICommand AddCriterionCommand { get; }
    public ICommand RemoveOptionCommand { get; }
    public ICommand RemoveCriterionCommand { get; }
    public ICommand MoveOptionUpCommand { get; }
    public ICommand MoveOptionDownCommand { get; }
    public ICommand CommitMaxScoreCommand { get; }

    public IReadOnlyList<DecisionCriterionViewModel> Criteria
    {
        get => _criteria;
        private set => SetProperty(ref _criteria, value);
    }

    public IReadOnlyList<DecisionOptionViewModel> Options
    {
        get => _options;
        private set => SetProperty(ref _options, value);
    }

    /// <summary>Highest allowed score (scores are clamped to 0 – this).</summary>
    public string MaxScoreText
    {
        get => _maxScoreText;
        set => SetProperty(ref _maxScoreText, value ?? string.Empty);
    }

    /// <summary>"Winner: Option B (43 points, 72% of max)", "Tie: A, B (…)" or how to get a result.</summary>
    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public bool IsTie
    {
        get => _isTie;
        private set => SetProperty(ref _isTie, value);
    }

    internal void ReportError(Exception ex) => Notifications.ReportCrash(Definition.DisplayName, ex);

    internal void RenameOption(string id, string name) => ElementCore.RenameOption(id, name);

    internal void RenameCriterion(string id, string name) => ElementCore.RenameCriterion(id, name);

    internal void SetWeight(string id, decimal weight)
    {
        ElementCore.SetWeight(id, weight);
        RecomputeResults();
    }

    internal void SetScore(string optionId, string criterionId, decimal score)
    {
        ElementCore.SetScore(optionId, criterionId, score);
        RecomputeResults();
    }

    internal Task CommitScoreAsync(DecisionScoreViewModel cell)
    {
        cell.Normalize(ElementCore.GetScore(cell.OptionId, cell.CriterionId));
        return PersistAsync();
    }

    internal Task CommitCriterionAsync(DecisionCriterionViewModel column)
    {
        if (ElementCore.Criteria.FirstOrDefault(c => c.Id == column.Id) is { } criterion)
        {
            column.Normalize(criterion);
        }

        return PersistAsync();
    }

    internal Task CommitOptionAsync(DecisionOptionViewModel row)
    {
        if (ElementCore.Options.FirstOrDefault(o => o.Id == row.Id) is { } option)
        {
            row.Normalize(option.Name);
        }

        return PersistAsync();
    }

    protected override void OnCoreReloaded()
    {
        DecisionMatrixElementCore core = ElementCore;
        Criteria = core.Criteria.Select(c => new DecisionCriterionViewModel(this, c)).ToList();
        Options = core.Options
            .Select(o => new DecisionOptionViewModel(
                this,
                o,
                core.Criteria.Select(c => new DecisionScoreViewModel(this, o.Id, c.Id, core.GetScore(o.Id, c.Id))).ToList()))
            .ToList();
        MaxScoreText = InvariantNumber.Format(core.MaxScore);
        RecomputeResults();
    }

    protected override string ContentName => $"{Counted(ElementCore.Options.Count, "option", "options")} and {ElementCore.Criteria.Count} criteria";

    protected override string? ClearNote => "The sample of a new card takes its place.";

    /// <summary>The options of every new matrix have new ids, so the tables are compared.</summary>
    protected override bool HasOwnContent => ElementCore.ToMarkdown(string.Empty) != new DecisionMatrixElementCore().ToMarkdown(string.Empty);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("matrix.addOption", "Add Option", AddOptionCommand) { Group = ActionGroups.Element, Order = 0, Placement = Menus, IconKey = "IconPlus" });
        actions.Add(new ActionDescriptor("matrix.addCriterion", "Add Criterion", AddCriterionCommand) { Group = ActionGroups.Element, Order = 10, Placement = Menus, IconKey = "IconPlus" });
    }

    private void RecomputeResults()
    {
        DecisionMatrixResult result = ElementCore.Compute();
        Dictionary<string, DecisionOptionResult> byId = result.Options.ToDictionary(r => r.OptionId, StringComparer.Ordinal);
        foreach (DecisionOptionViewModel row in _options)
        {
            row.Apply(byId.GetValueOrDefault(row.Id));
        }

        IsTie = result.IsTie;
        if (!result.HasWinner)
        {
            ResultText = "No winner yet: add criteria with weights and score the options.";
            return;
        }

        List<DecisionOptionResult> winners = result.Options.Where(o => o.IsWinner).ToList();
        string names = string.Join(", ", winners.Select(w => w.Name));
        string detail = $"{InvariantNumber.Format(winners[0].WeightedTotal)} points, {InvariantNumber.Format(winners[0].Percent, 0)}% of max";
        ResultText = result.IsTie ? $"Tie: {names} ({detail})" : $"Winner: {names} ({detail})";
    }

    private async Task CommitMaxScoreAsync()
    {
        if (InvariantNumber.TryParse(_maxScoreText, out decimal max) && max != ElementCore.MaxScore)
        {
            await ApplyAsync(core => core.SetMaxScore(max));
            return;
        }

        MaxScoreText = InvariantNumber.Format(ElementCore.MaxScore);
    }

    private int IndexOfOption(string id) => ElementCore.Options.ToList().FindIndex(o => o.Id == id);
}
