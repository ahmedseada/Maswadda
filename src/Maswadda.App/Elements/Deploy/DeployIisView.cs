using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// The websites and application pools of this computer, also those that no Deploy card made. These are marked, and every change to one asks
/// first and names it. This part is what the view shows; its actions are in the other parts.
/// </summary>
public sealed partial class DeployIisView : ObservableObject
{
    private readonly DeployElementViewModel _card;
    private readonly HashSet<string> _folded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(DeployIisKind, string, string), DeployIisRow> _known = [];
    private IisPicture? _picture;
    private DeployIisLook _look;
    private DeployIisLook _stored;
    private DeployIisLook? _said;
    private string _search = string.Empty;

    internal DeployIisView(DeployElementViewModel card)
    {
        _card = card;
        _look = _stored = card.Data.Iis ?? new DeployIisLook();
        ClearSearchCommand = new RelayCommand(() => Search = string.Empty);
        MakeSeveralCommands();
        Update();
    }

    /// <summary>Asks the list to show and choose this line.</summary>
    public event Action<DeployIisRow>? Revealed;

    /// <summary>The line to show when the list is there.</summary>
    internal DeployIisRow? Wanted { get; set; }

    public DeployIisRows Rows { get; } = [];

    /// <summary>The first picture is on its way.</summary>
    public bool IsLoading => _card.IsConnected && _picture is null;

    /// <summary>In names, paths, addresses and accounts. It is kept nowhere.</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSearch));
                Build();
            }
        }
    }

    public bool HasSearch => Search.Length > 0;

    public ICommand ClearSearchCommand { get; }

    public ICommand RefreshCommand => _card.RefreshCommand;

    public bool IsFiltered => _look.IsFiltered;

    public string FilterText => !IsFiltered ? "Filter" : string.Join(", ", new[]
    {
        _look.Show switch { DeployIisShow.Websites => "Websites", DeployIisShow.Pools => "Pools", _ => null },
        _look.How switch { DeployIisHow.Running => "Running", DeployIisHow.Stopped => "Stopped", DeployIisHow.Problems => "Problems", _ => null },
        _look.From switch { DeployIisFrom.Cards => "From cards", DeployIisFrom.Others => "Others", _ => null }
    }.OfType<string>());

    public IReadOnlyList<ActionDescriptor> FilterChoices =>
    [
        Choice("iis.show.all", "Websites and Pools", _look.Show == DeployIisShow.All, _look with { Show = DeployIisShow.All }, ActionGroups.Open, 0),
        Choice("iis.show.sites", "Only Websites", _look.Show == DeployIisShow.Websites, _look with { Show = DeployIisShow.Websites }, ActionGroups.Open, 1),
        Choice("iis.show.pools", "Only Application Pools", _look.Show == DeployIisShow.Pools, _look with { Show = DeployIisShow.Pools }, ActionGroups.Open, 2),
        Choice("iis.how.any", "In Any State", _look.How == DeployIisHow.Any, _look with { How = DeployIisHow.Any }, ActionGroups.Card, 0),
        Choice("iis.how.running", "Running", _look.How == DeployIisHow.Running, _look with { How = DeployIisHow.Running }, ActionGroups.Card, 1),
        Choice("iis.how.stopped", "Stopped", _look.How == DeployIisHow.Stopped, _look with { How = DeployIisHow.Stopped }, ActionGroups.Card, 2),
        Choice("iis.how.problems", "With Problems", _look.How == DeployIisHow.Problems, _look with { How = DeployIisHow.Problems }, ActionGroups.Card, 3, "The pool is stopped or missing, or its login fails"),
        Choice("iis.from.any", "Made by Anybody", _look.From == DeployIisFrom.Any, _look with { From = DeployIisFrom.Any }, ActionGroups.Element, 0),
        Choice("iis.from.cards", "From Deploy Cards", _look.From == DeployIisFrom.Cards, _look with { From = DeployIisFrom.Cards }, ActionGroups.Element, 1),
        Choice("iis.from.others", "Others", _look.From == DeployIisFrom.Others, _look with { From = DeployIisFrom.Others }, ActionGroups.Element, 2)
    ];

    public string GroupText => _look.By switch { DeployIisGrouping.Pool => "By pool", DeployIisGrouping.State => "By state", _ => "By website" };

    public IReadOnlyList<ActionDescriptor> GroupChoices =>
    [
        Choice("iis.by.website", "By Website", _look.By == DeployIisGrouping.Website, _look with { By = DeployIisGrouping.Website }, ActionGroups.Open, 0),
        Choice("iis.by.pool", "By Pool", _look.By == DeployIisGrouping.Pool, _look with { By = DeployIisGrouping.Pool }, ActionGroups.Open, 1, "Each pool with the apps that run in it"),
        Choice("iis.by.state", "By State", _look.By == DeployIisGrouping.State, _look with { By = DeployIisGrouping.State }, ActionGroups.Open, 2)
    ];

    public IReadOnlyList<ActionDescriptor> NewChoices =>
    [
        new("iis.new.site", "Website…", Command(NewSiteAsync, "New Website")) { Group = ActionGroups.Open, Order = 0, IsEnabled = IsReady },
        new("iis.new.pool", "Application Pool…", Command(NewPoolAsync, "New Application Pool")) { Group = ActionGroups.Open, Order = 1, IsEnabled = IsReady }
    ];

    /// <summary>The tools for all of them.</summary>
    public IReadOnlyList<ActionDescriptor> MoreChoices =>
    [
        new("iis.logins", "Check All Accounts…", CheckAllCommand) { Group = ActionGroups.Open, Order = 0, ToolTip = IsReady ? "Tries the login of every service account that a pool uses, once" : NotConnected },
        new("iis.unused", "Delete Unused Pools…", UnusedCommand) { Group = ActionGroups.Open, Order = 1, ToolTip = IsReady ? "Lists the pools that nothing uses" : NotConnected }
    ];

    /// <summary>When IIS was last looked at.</summary>
    public string LookedText => _card.Runs?.LookedAt is { } at && _picture is not null ? at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) : string.Empty;

    public string LookedTip => _card.Runs?.LookedAt is { } at && _picture is not null ? $"Refresh. Last looked at {at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)}." : "Refresh";

    /// <summary>In the middle while there is no line.</summary>
    public string EmptyText => IsLoading || Rows.Count > 0 ? string.Empty
        : _picture is null ? "Connect to IIS to see its websites and application pools."
        : "Nothing fits the search and the filter.";

    private const string NotConnected = "Connect to IIS first";

    private bool IsReady => _card.CanUse && _picture is not null;

    internal void Update()
    {
        bool isNew = !ReferenceEquals(_card.Runs?.Picture, _picture);
        _picture = _card.Runs?.Picture;
        if ((_card.Data.Iis ?? new DeployIisLook()) is var stored && stored != _stored)
        {
            (_stored, _look, isNew) = (stored, stored, true); // also an undo
        }

        if (isNew)
        {
            Build();
        }

        foreach (DeployIisRow row in Rows)
        {
            row.NotifyActions();
        }

        foreach (DeployIisDetails details in Rows.Select(r => r.Details).OfType<DeployIisDetails>())
        {
            details.Update();
        }

        NotifySeveral();
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(NewChoices));
        OnPropertyChanged(nameof(MoreChoices));
        Looked();
    }

    /// <summary>IIS was looked at, also when nothing changed there.</summary>
    internal void Looked()
    {
        OnPropertyChanged(nameof(LookedText));
        OnPropertyChanged(nameof(LookedTip));
    }

    /// <param name="row">What the command changes: while something else changes it, its state is an old one.</param>
    internal AsyncRelayCommand Command(Func<Task> run, string name, DeployIisRow? row = null) => new(run, () => _card.CanUse && (row is null || !IsChanging(row)), ex => _card.Report(name, ex));

    internal void Expand(DeployIisRow row)
    {
        if (row.IsHeading)
        {
            Fold(row);
        }
        else if (row.Details is not null)
        {
            (row.Details as DeployIisDetails)?.Leave();
            row.Details = null;
        }
        else if (row.CanExpand && _picture is not null)
        {
            // One at a time: the list stays a list.
            foreach (DeployIisRow open in Rows.Where(r => r.Details is not null))
            {
                (open.Details as DeployIisDetails)?.Leave();
                open.Details = null;
            }

            row.Details = row.IsPool ? new DeployPoolDetails(this, row) : new DeploySiteDetails(this, row);
        }
    }

    internal void Fold(DeployIisRow row)
    {
        string name = row.IsPool ? DeployIisLines.FoldOf(row.Name) : row.Name;
        if (!_folded.Remove(name))
        {
            _folded.Add(name);
        }

        Build();
    }

    /// <summary>Goes to a website or application, also when the search, the filter or a folded group hides it.</summary>
    internal void Reveal(string site, string path)
    {
        if (Find() is null)
        {
            Search = string.Empty;
            _folded.Clear();
            Build();
        }

        if (Find() is null && IsFiltered)
        {
            _ = SetLookAsync(new DeployIisLook(_look.By));
        }

        if (Find() is { } row)
        {
            Wanted = Revealed is null ? row : null;
            Revealed?.Invoke(row);
        }

        DeployIisRow? Find() => Rows.FirstOrDefault(r => !r.IsPool && !r.IsHeading && PlaceOf(r) == (site, path));
    }

    internal async Task SetLookAsync(DeployIisLook look)
    {
        _look = look;
        Build();
        if (_card.CanUse)
        {
            await _card.TakeChangeAsync(core => core.Look(look));
        }
    }

    /// <summary>The view goes away: nothing more is asked for it. A change that runs is finished.</summary>
    internal void Leave()
    {
        StopChecking();
        foreach (DeployIisDetails details in Rows.Select(r => r.Details).OfType<DeployIisDetails>())
        {
            details.Leave();
        }
    }

    internal IisPicture? Picture => _picture;

    internal DeployElementViewModel Card => _card;

    /// <summary>A line of its own, for something that is not in the list.</summary>
    internal DeployIisRow RowOf(IisSite site, IisApplication application) => new(this, Lines().Of(site, application, isUnderPool: true));

    private ActionDescriptor Choice(string id, string label, bool isChosen, DeployIisLook look, string group, int order, string? tip = null) =>
        new(id, label, new AsyncRelayCommand(() => SetLookAsync(look), onError: ex => _card.Report("Filter", ex))) { Group = group, Order = order, IsChecked = isChosen, ToolTip = tip };

    private DeployIisLines Lines() => new(_picture!, _look, _search, _folded, p => _card.Runs?.Logins.ProblemOf(p));

    /// <summary>Every line that stays is the same one as before, so it stays chosen and open, and a button under the mouse stays too.</summary>
    private void Build()
    {
        if (_look != _said)
        {
            _said = _look;
            foreach (string name in new[] { nameof(FilterText), nameof(FilterChoices), nameof(GroupText), nameof(GroupChoices), nameof(IsFiltered) })
            {
                OnPropertyChanged(name);
            }
        }

        IReadOnlyList<DeployIisLine> lines = _picture is null ? [] : Lines().Build();
        var rows = new List<DeployIisRow>(lines.Count);
        foreach (DeployIisLine line in lines)
        {
            if (_known.TryGetValue(line.Id, out DeployIisRow? row))
            {
                row.Take(line);
            }
            else
            {
                _known[line.Id] = row = new DeployIisRow(this, line);
            }

            rows.Add(row);
        }

        HashSet<DeployIisRow> shown = [.. rows];
        foreach (DeployIisRow gone in _known.Values.Where(r => !shown.Contains(r)).ToArray())
        {
            _known.Remove(gone.Line.Id);
            (gone.Details as DeployIisDetails)?.Leave();
        }

        Rows.Show(rows);
        OnPropertyChanged(nameof(EmptyText));
    }
}
