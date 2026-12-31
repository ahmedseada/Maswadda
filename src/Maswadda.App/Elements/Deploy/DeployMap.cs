using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>Where the user wants an app to be, before the window asks about the rest of it.</summary>
/// <param name="Site">Null for a website of its own.</param>
/// <param name="Pool">Null when it keeps the one that it has.</param>
internal sealed record DeployWish(string? Site, string? Pool = null);

/// <summary>One app on the map, or one that waits above it for its place.</summary>
public sealed class DeployMapApp : ObservableObject, IDeployMenu, ICardLine
{
    private bool _isLeaving;
    private string _said = string.Empty;

    internal DeployMapApp(DeployMap map, DeployRow row)
    {
        (Map, Row) = (map, row);
        OpenCommand = new RelayCommand(() => map.Card.ShowApp(Row));
    }

    internal DeployMap Map { get; }

    internal DeployRow Row { get; }

    public string Name => Row.Name;

    /// <summary>Its path, or where it would go.</summary>
    public string Path => Row.Installed is { } there ? $"{there.Target.Path}{(Row.Tone == DeployTone.Good ? string.Empty : $"  {Row.StateText}")}"
        : Row.IsBusy ? Row.StateText
        : Row.Project.Target is { } target ? $"goes to {target.Site}{(target.Path == "/" ? string.Empty : target.Path)}" : "drag it onto a website";

    public DeployTone Tone => Row.Tone;

    public string Tip => string.Join('\n', new[] { Name, Row.Address, Row.StateHint, "A click opens it. Drag it onto another website or pool to move it." }.Where(t => t.Length > 0).Distinct());

    public string FullName => Row.Installed is { } there ? $"{Name}, {Row.StateText}, {there.Target.Site}{there.Target.Path}, application pool {there.LivePool}" : $"{Name}, {Row.StateText}";

    /// <summary>It is being dragged.</summary>
    public bool IsLeaving
    {
        get => _isLeaving;
        internal set => SetProperty(ref _isLeaving, value);
    }

    /// <summary>Shows it among the apps.</summary>
    public ICommand OpenCommand { get; }

    public ICommand RemoveCommand => Row.RemoveCommand;

    public string? WhyNotRemoved => Row.WhyNotRemoved;

    public void SayWhyNotRemoved() => Row.SayWhyNotRemoved();

    /// <summary>What dragging does is in it too, for the keyboard.</summary>
    public IReadOnlyList<ActionDescriptor> BuildMenu() => Map.MenuOf(this);

    internal void Update()
    {
        if ($"{FullName}|{Path}|{Tone}|{Tip}" is var now && now != _said)
        {
            _said = now;
            OnPropertyChanged(string.Empty);
        }
    }
}

/// <summary>A pool with the apps of one website that run in it.</summary>
public sealed class DeployMapPool : ObservableObject, IDeployMenu
{
    private readonly DeployMap _map;
    private string? _hint;
    private string _said = string.Empty;

    internal DeployMapPool(DeployMap map, DeployMapSite site, string name) => (_map, Site, Name) = (map, site, name);

    internal DeployMapSite Site { get; }

    public string Name { get; }

    /// <summary>The same in every website that the pool is in; null when only one app uses it.</summary>
    public string? Color { get; private set; }

    /// <summary>Whom it runs as, when that is not usual, and that it is stopped.</summary>
    public string Text { get; private set; } = string.Empty;

    public string Tip { get; private set; } = string.Empty;

    public DeployShown Apps { get; } = [];

    /// <summary>What happens when the app is dropped here.</summary>
    public string? Hint
    {
        get => _hint;
        internal set => SetProperty(ref _hint, value);
    }

    public IReadOnlyList<ActionDescriptor> BuildMenu() => Apps.OfType<DeployMapApp>().FirstOrDefault()?.Row is not { } row ? []
        : new ActionList()
            .Add("map.pool.restart", "Restart", row.RestartCommand, ActionGroups.Open, 0, toolTip: row.WhyNotInIis ?? "Recycles the application pool")
            .Add("map.pool.account", "Change Account…", row.AccountCommand, ActionGroups.Open, 1, toolTip: row.AccountTip).Build();

    internal void Take(IisPool? pool, IReadOnlyList<DeployRow> rows, IReadOnlyList<DeployMapApp> apps)
    {
        Apps.Show(apps);
        int others = (pool?.Uses.Count ?? 0) - rows.Count(r => IisPlaces.Same(r.Installed?.LivePool, Name));
        Color = _map.ColorOf(Name, pool?.Uses.Count > 1 || rows.Count(r => IisPlaces.Same(r.Installed?.LivePool, Name)) > 1);
        Text = string.Join(", ", new[]
        {
            pool is null ? "not there" : pool.State is IisRunState.Stopped or IisRunState.Stopping ? "stopped" : null,
            pool is null or { Identity: IisIdentity.ApplicationPool } ? null : DeployFormViewModel.AccountText(pool)
        }.OfType<string>());
        Tip = $"Application pool {Name}{(pool is null ? string.Empty : $"\nRuns as: {DeployFormViewModel.AccountText(pool)}")}{(others > 0 ? $"\nAlso used by {others} other{(others == 1 ? string.Empty : "s")}" : string.Empty)}";
        if ($"{Color}|{Text}|{Tip}" is var now && now != _said)
        {
            _said = now;
            OnPropertyChanged(string.Empty);
        }
    }
}

/// <summary>A website with the pools in it.</summary>
public sealed class DeployMapSite : ObservableObject, IDeployMenu
{
    private readonly DeployMap _map;
    private readonly Dictionary<string, DeployMapPool> _known = new(StringComparer.OrdinalIgnoreCase);
    private IisSite _site;
    private string? _hint;
    private string _said = string.Empty;

    internal DeployMapSite(DeployMap map, IisSite site)
    {
        (_map, _site) = (map, site);
        ShowInIisCommand = new RelayCommand(() => map.Card.ShowInIis(Name, "/"), () => map.Card.CanUse);
    }

    public string Name => _site.Name;

    /// <summary>":80" or its host name.</summary>
    public string Address => _site.Bindings.Count == 0 ? string.Empty : _site.Bindings[0] is var first && first.HostName.Length > 0 ? first.HostName + (first.Port is 80 or 443 ? string.Empty : $":{first.Port}") : $":{first.Port}";

    public string Tip => _site.Bindings.Count == 0 ? Name : $"{Name}\n{string.Join('\n', _site.Bindings.Select(b => $"{b.Protocol}  {(b.HostName.Length > 0 ? b.HostName : "any name")}:{b.Port}"))}";

    public string StateText => _site.State is IisRunState.Stopped or IisRunState.Stopping ? "Stopped" : string.Empty;

    /// <summary>"3 other apps"; null when it has none.</summary>
    public string? OthersText { get; private set; }

    public ICommand ShowInIisCommand { get; }

    public DeployShown Pools { get; } = [];

    /// <summary>What happens when the app is dropped here.</summary>
    public string? Hint
    {
        get => _hint;
        internal set => SetProperty(ref _hint, value);
    }

    public IReadOnlyList<ActionDescriptor> BuildMenu()
    {
        string address = IisPlaces.AddressOf(_site.Bindings, string.Empty);
        return new ActionList()
            .Add("map.site.open", "Open", new RelayCommand(() => _map.Card.Open(address), () => address.Length > 0), ActionGroups.Open, 0, toolTip: address)
            .Add("map.site.iis", "Show in IIS", ShowInIisCommand, ActionGroups.Open, 1, toolTip: "Its addresses, start and stop").Build();
    }

    internal void Take(IisSite site, IisPicture picture, IReadOnlyList<DeployRow> rows)
    {
        _site = site;
        DeployRow[] here = [.. rows.Where(r => IisPlaces.Same(r.Installed?.Target.Site, site.Name))];
        List<DeployMapPool> pools = [];
        foreach (IGrouping<string, DeployRow> group in here.OrderBy(r => r.Installed!.Target.Path, StringComparer.OrdinalIgnoreCase).GroupBy(r => r.Installed!.LivePool, StringComparer.OrdinalIgnoreCase))
        {
            if (!_known.TryGetValue(group.Key, out DeployMapPool? pool))
            {
                _known[group.Key] = pool = new DeployMapPool(_map, this, group.Key);
            }

            pool.Take(picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, group.Key)), rows, [.. group.Select(_map.AppOf)]);
            pools.Add(pool);
        }

        Pools.Show(pools);
        int others = site.Applications.Count(a => a.Path != "/" && here.All(r => !IisPlaces.Same(r.Installed!.Target.Path, a.Path)));
        OthersText = others == 0 ? null : here.Length == 0 ? others == 1 ? "1 app" : $"{others} apps" : others == 1 ? "1 other app" : $"{others} other apps";
        if ($"{Tip}|{StateText}|{OthersText}" is var now && now != _said)
        {
            _said = now;
            OnPropertyChanged(string.Empty);
        }
    }
}

/// <summary>
/// The websites of this computer with the card's apps where they are. An app that is dragged onto another website or pool goes there after
/// the same questions as from its menu. While one is dragged nothing changes its place.
/// </summary>
public sealed class DeployMap : ObservableObject
{
    private const int AppsAtFirst = 40;

    private const int AppsAtOnce = 16;

    /// <summary>In milliseconds, for what the user does meanwhile.</summary>
    private const int Moment = 15;

    /// <summary>Pools that several apps share. They stand out from both themes, and the pool's name is always beside them.</summary>
    private static readonly string[] Colors = ["#9A7BDB", "#C98A1E", "#2FA39A", "#D4679B", "#5B8DEF", "#7FA33A", "#C9694A"];

    private readonly Dictionary<Guid, DeployMapApp> _apps = [];
    private readonly Dictionary<string, DeployMapSite> _sites = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _colors = new(StringComparer.OrdinalIgnoreCase);
    private DeployMapApp? _dragged;
    private bool _showsOthers;
    private bool _hadOthers;
    private int _limit = AppsAtFirst;
    private bool _isGrowing;

    internal DeployMap(DeployElementViewModel card)
    {
        Card = card;
        OthersCommand = new RelayCommand(() =>
        {
            _showsOthers = !_showsOthers;
            Update();
        });
        Update();
    }

    internal DeployElementViewModel Card { get; }

    public DeployShown Sites { get; } = [];

    /// <summary>The apps that are nowhere in IIS.</summary>
    public DeployShown Homeless { get; } = [];

    public string? HomelessText => Homeless.Count == 0 ? null : "Not in IIS yet";

    /// <summary>In the middle while there is no website.</summary>
    public string EmptyText => Card.Runs?.Picture is not null || Card.NeedsIis ? string.Empty : Card.IsConnected ? "Looking at IIS…" : "The map shows the websites once the card is connected to IIS.";

    /// <summary>"3 more websites"; null when every website has an app of the card.</summary>
    public string? OthersText { get; private set; }

    /// <summary>The other websites are places too.</summary>
    public ICommand OthersCommand { get; }

    public bool IsDragging => _dragged is not null;

    internal void Update()
    {
        if (IsDragging)
        {
            return; // End does it
        }

        DeployRow[] rows = [.. Card.Rows];
        foreach (Guid gone in _apps.Keys.Where(id => rows.All(r => r.Project.Id != id)).ToList())
        {
            _apps.Remove(gone);
        }

        IisPicture? picture = Card.Runs?.Picture;
        DeployRow[] placed = [.. rows.Where(r => r.Installed is { } there && picture?.Sites.Any(s => IisPlaces.Same(s.Name, there.Target.Site)) == true)];
        Homeless.Show([.. (picture is null ? [] : rows.Except(placed)).Take(_limit).Select(AppOf)]);
        bool isMore = picture is not null && rows.Length > _limit;
        placed = [.. placed.Take(_limit)];

        ILookup<bool, IisSite> sites = (picture?.Sites ?? []).ToLookup(s => rows.Any(r => IisPlaces.Same(r.Installed?.Target.Site, s.Name)));
        int others = sites[false].Count();
        OthersText = others == 0 ? null : _showsOthers ? "Only websites with apps of this card" : others == 1 ? "1 more website" : $"{others} more websites";
        List<DeployMapSite> shown = [];
        foreach (IisSite site in _showsOthers ? sites[true].Concat(sites[false]) : sites[true])
        {
            if (!_sites.TryGetValue(site.Name, out DeployMapSite? there))
            {
                _sites[site.Name] = there = new DeployMapSite(this, site);
            }

            there.Take(site, picture!, placed);
            shown.Add(there);
        }

        Sites.Show(shown);
        foreach (DeployMapApp app in _apps.Values)
        {
            app.Update();
        }

        OnPropertyChanged(string.Empty);
        if (isMore && !_isGrowing)
        {
            _isGrowing = true;
            _ = GrowAsync();
        }
    }

    /// <summary>A few at a time, so that the window answers between them.</summary>
    private async Task GrowAsync()
    {
        do
        {
            await Task.Delay(Moment);
            await Card.OnUiAsync(() =>
            {
                if (Card.Map == this)
                {
                    _limit += AppsAtOnce;
                    Update();
                }
            });
        }
        while (_limit < Card.Rows.Count && Card.Map == this);
        _isGrowing = false;
    }

    internal DeployMapApp AppOf(DeployRow row)
    {
        if (!_apps.TryGetValue(row.Project.Id, out DeployMapApp? app) || app.Row != row)
        {
            _apps[row.Project.Id] = app = new DeployMapApp(this, row);
        }

        return app;
    }

    internal string? ColorOf(string pool, bool isShared)
    {
        if (!isShared)
        {
            return null;
        }

        if (!_colors.TryGetValue(pool, out string? color))
        {
            _colors[pool] = color = Colors[_colors.Count % Colors.Length];
        }

        return color;
    }

    // ---------------------------------------------------------------- moving an app

    /// <summary>The user takes an app. All websites are shown then, because each one is a place.</summary>
    public bool Start(DeployMapApp app)
    {
        if (!Card.CanUse || Card.Runs?.Picture is null || IsDragging)
        {
            return false;
        }

        _hadOthers = _showsOthers;
        _showsOthers = true;
        Update();
        _dragged = app;
        app.IsLeaving = true;
        return true;
    }

    /// <summary>It was dropped or let go.</summary>
    public void End(bool isMoved)
    {
        if (_dragged is not { } app)
        {
            return;
        }

        Over(null, null);
        app.IsLeaving = false;
        _dragged = null;
        _showsOthers = _hadOthers || (isMoved && _showsOthers);
        Update();
    }

    /// <summary>The app is held over a website, or over one of the pools in it, which then says what a drop does.</summary>
    /// <returns>Whether it can be dropped there.</returns>
    public bool Over(DeployMapSite? site, DeployMapPool? pool)
    {
        (string? text, bool can) = _dragged is { } app && site is not null ? WhatIf(app.Row, site.Name, pool?.Name) : (null, false);
        foreach (DeployMapSite other in Sites.OfType<DeployMapSite>())
        {
            other.Hint = other == site && pool is null ? text : null;
            foreach (DeployMapPool each in other.Pools.OfType<DeployMapPool>())
            {
                each.Hint = each == pool ? text : null;
            }
        }

        return can;
    }

    /// <summary>What it says at the place, and whether the app can go there.</summary>
    private static (string? Text, bool Can) WhatIf(DeployRow row, string site, string? pool)
    {
        bool isHere = IisPlaces.Same(row.Installed?.Target.Site, site);
        if (isHere && (pool is null || IisPlaces.Same(pool, row.Installed!.LivePool)))
        {
            return (null, false);
        }

        if ((isHere ? row.WhyNotInIis : row.WhyNotPlace) is { } why)
        {
            return (why, false);
        }

        return (isHere ? $"{row.Name} goes into this pool" : $"{row.Name} {(row.Installed is null ? "gets its place here" : "moves here")}{(pool is null ? string.Empty : ", into this pool")}", true);
    }

    public Task DropAsync(DeployMapApp app, string? site, string? pool)
    {
        DeployRow row = app.Row;
        if (site is not null && !WhatIf(row, site, pool).Can)
        {
            return Task.CompletedTask;
        }

        return site is not null && IisPlaces.Same(row.Installed?.Target.Site, site) ? Card.AskPutInPoolAsync(row, pool!)
            : row.Installed is null ? Card.ChoosePlaceAsync(row, new DeployWish(site, pool)) : Card.DeployAsync(row, askPlace: true, wish: new DeployWish(site, pool));
    }

    internal IReadOnlyList<ActionDescriptor> MenuOf(DeployMapApp app)
    {
        DeployRow row = app.Row;
        IReadOnlyList<ActionDescriptor> own = row.BuildMenu();
        if (own.Count == 0 || Card.Runs?.Picture is not { } picture)
        {
            return own;
        }

        string? now = row.Installed?.Target.Site;
        var menu = new ActionList();
        menu.Add(new ActionDescriptor("map.move", row.Installed is null ? "Its Place" : "Move To")
        {
            Group = ActionGroups.Open, IsEnabled = row.WhyNotPlace is null, ToolTip = row.PlaceTip,
            LazyChildren = () =>
            [
                .. picture.Sites.Select((s, i) => new ActionDescriptor($"map.move.{s.Name}", s.Name, Move(s.Name)) { Group = ActionGroups.Open, Order = i, IsChecked = IisPlaces.Same(s.Name, now), IsEnabled = !IisPlaces.Same(s.Name, now), ToolTip = IisPlaces.AddressOf(s.Bindings, string.Empty) }),
                new ActionDescriptor("map.move.own", "A Website of Its Own…", Move(null)) { Group = ActionGroups.Edit, IsEnabled = row.Installed?.Target.Path != "/" }
            ]
        });
        if (row.Installed is { } there)
        {
            menu.Add("map.iis", "Show in IIS", new RelayCommand(() => Card.ShowInIis(there.Target.Site, there.Target.Path)), ActionGroups.Open, 1);
        }

        return [.. menu.Build(), .. own];

        AsyncRelayCommand Move(string? site) => new(() => DropAsync(app, site, null), () => Card.CanUse, ex => Card.Report("Move", ex));
    }
}
