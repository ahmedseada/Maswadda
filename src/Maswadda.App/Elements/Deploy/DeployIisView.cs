using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

public enum DeployIisKind
{
    Heading,
    Site,
    Application,
    Pool
}

/// <summary>One line of the IIS view: a website, an application in it, or a pool.</summary>
public sealed class DeployIisRow : IDeployMenu
{
    private readonly DeployIisView _view;

    internal DeployIisRow(DeployIisView view, DeployIisKind kind, string name, string detail, IisRunState state, bool isOurs, string site = "", string pool = "", string folder = "")
    {
        (_view, Kind, Name, Detail, State, IsOurs, Site, Pool, Folder) = (view, kind, name, detail, state, isOurs, site, pool, folder);
        ToggleCommand = view.Command(() => view.ToggleAsync(this), "Start or Stop", this);
        RecycleCommand = view.Command(() => view.RecycleAsync(this), "Recycle", this);
        AddCommand = view.Command(kind == DeployIisKind.Pool || name == DeployIisView.PoolsHeading ? view.NewPoolAsync : view.NewSiteAsync, "New");
    }

    public DeployIisKind Kind { get; }

    public string Name { get; }

    public string Detail { get; }

    public IisRunState State { get; }

    /// <summary>A Deploy card made it.</summary>
    public bool IsOurs { get; }

    /// <summary>The website of an application.</summary>
    public string Site { get; }

    public string Pool { get; }

    public string Folder { get; }

    public bool IsHeading => Kind == DeployIisKind.Heading;

    public bool IsApplication => Kind == DeployIisKind.Application;

    public bool IsPool => Kind == DeployIisKind.Pool;

    public bool CanToggle => Kind is DeployIisKind.Site or DeployIisKind.Pool;

    public bool IsMarked => !IsHeading && !IsOurs;

    public DeployTone Tone => State switch
    {
        IisRunState.Started => DeployTone.Good,
        IisRunState.Starting or IisRunState.Stopping => DeployTone.Busy,
        _ => DeployTone.None
    };

    public string StateText => IsHeading || IsApplication ? string.Empty : State == IisRunState.Unknown ? "Not known" : State.ToString();

    public string StateHint => StateText;

    public bool IsUp => State is IisRunState.Started or IisRunState.Starting;

    public string ToggleText => IsUp ? "Stop" : "Start";

    public string AddText => Name == DeployIisView.PoolsHeading ? "New application pool" : "New website";

    public ICommand ToggleCommand { get; }

    public ICommand RecycleCommand { get; }

    /// <summary>On a heading: a new website or pool.</summary>
    public ICommand AddCommand { get; }

    /// <summary>What changes on the screen.</summary>
    internal (DeployIisKind, string, string, string, IisRunState, bool, string, string) Key => (Kind, Site, Name, Detail, State, IsOurs, Pool, Folder);

    public IReadOnlyList<ActionDescriptor> BuildMenu() => _view.MenuOf(this);
}

/// <summary>
/// The websites and application pools of this computer, also those that no Deploy card made. These are marked, and every change to one asks
/// first and names it.
/// </summary>
public sealed class DeployIisView : ObservableObject
{
    public const string SitesHeading = "Websites";
    public const string PoolsHeading = "Application pools";

    private readonly DeployElementViewModel _card;
    private IisPicture? _picture;

    internal DeployIisView(DeployElementViewModel card)
    {
        _card = card;
        Update();
    }

    public ObservableCollection<DeployIisRow> Rows { get; } = [];

    /// <summary>The first picture is on its way.</summary>
    public bool IsLoading => _card.IsConnected && _picture is null;

    internal void Update()
    {
        if (!ReferenceEquals(_card.Runs?.Picture, _picture))
        {
            Take(_card.Runs?.Picture);
        }

        foreach (DeployIisRow row in Rows)
        {
            (row.ToggleCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (row.RecycleCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }

        OnPropertyChanged(nameof(IsLoading));
    }

    /// <param name="row">What the command changes: while something else changes it, its state is an old one.</param>
    internal AsyncRelayCommand Command(Func<Task> run, string name, DeployIisRow? row = null) => new(run, () => _card.CanUse && (row is null || !IsChanging(row)), ex => _card.Report(name, ex));

    private bool IsChanging(DeployIisRow row) =>
        _card.Runs?.IsChanging(r => row.IsPool ? r.HasPool(row.Name) : r.HasSite(row.IsApplication ? row.Site : row.Name) || r.HasPool(row.Pool)) == true;

    // ---------------------------------------------------------------- actions

    internal IReadOnlyList<ActionDescriptor> MenuOf(DeployIisRow row)
    {
        var menu = new ActionList();
        if (!_card.CanUse || row.IsHeading)
        {
            return [];
        }

        if (row.CanToggle)
        {
            menu.Add("iis.toggle", row.ToggleText, row.ToggleCommand, ActionGroups.Open, 0);
        }

        if (row.IsPool)
        {
            menu.Add("iis.recycle", "Recycle", row.RecycleCommand, ActionGroups.Open, 1, toolTip: "Starts what is in it again");
            menu.Add("iis.account", "Account…", Command(() => ChangeAccountAsync(row), "Account", row), ActionGroups.Element, 0);
        }
        else
        {
            if (AddressOf(row) is { Length: > 0 } address)
            {
                menu.Add("iis.open", "Open in the Browser", new RelayCommand(() => _card.Open(address)), ActionGroups.Open, 1, toolTip: address);
            }

            if (row.Kind == DeployIisKind.Site)
            {
                menu.Add("iis.bindings", "Addresses…", Command(() => ChangeBindingsAsync(row), "Addresses", row), ActionGroups.Element, 0, toolTip: "Ports and host names");
            }

            if (!row.IsOurs)
            {
                menu.Add("iis.folder", "Folder…", Command(() => ChangeFolderAsync(row), "Folder", row), ActionGroups.Element, 1, toolTip: row.Folder); // the folder of a Deploy card's project is its own to choose
            }

            menu.Add("iis.pool", "Application Pool…", Command(() => ChangePoolAsync(row), "Application Pool", row), ActionGroups.Element, 2, toolTip: row.Pool);
            if (InstalledAt(row) is { } installed)
            {
                menu.Add(new ActionDescriptor("iis.remove", "Remove from IIS…", Command(() => RemoveAsync(installed), "Remove from IIS", row)) { Group = ActionGroups.Danger, Order = 0, IsDestructive = true });
            }
        }

        if (row.CanToggle)
        {
            menu.Add(new ActionDescriptor("iis.delete", "Delete…", Command(() => DeleteAsync(row), "Delete", row)) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash" });
        }

        return menu.Build();
    }

    internal async Task ToggleAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is not { } iis)
        {
            return;
        }

        string verb = row.ToggleText;
        DeployReach reach = row.IsPool ? DeployReach.OfPool(row.Name) : DeployReach.OfSite(row.Name);
        IisPicture now = await Task.Run(() => iis.ReadAsync());
        IisRunState? state = row.IsPool ? now.Pools.FirstOrDefault(p => p.Name == row.Name)?.State : now.Sites.FirstOrDefault(s => s.Name == row.Name)?.State;
        if (row.IsUp != (state is IisRunState.Started or IisRunState.Starting))
        {
            await _card.LookAfterAsync(reach); // it changed since the view looked, so what the user clicked is done already
        }
        else if (await MayAsync(row, verb, UsesOf(row, verb)))
        {
            await _card.ActAsync(reach, () => (row.IsPool, row.IsUp) switch
            {
                (true, true) => iis.StopPoolAsync(row.Name),
                (true, false) => iis.StartPoolAsync(row.Name),
                (false, true) => iis.StopSiteAsync(row.Name),
                _ => iis.StartSiteAsync(row.Name)
            });
        }
    }

    internal async Task RecycleAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is { } iis && await MayAsync(row, "Recycle"))
        {
            await _card.ActAsync(DeployReach.OfPool(row.Name), () => iis.RecyclePoolAsync(row.Name));
        }
    }

    internal async Task NewSiteAsync()
    {
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture
            || await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Site, picture)) is not { } form || !_card.CanUse)
        {
            return;
        }

        await _card.ActAsync(new DeployReach([form.Name], [form.Pool], []), async () =>
        {
            if (form.Pool.Length > 0 && picture.Pools.All(p => !IisPlaces.Same(p.Name, form.Pool)))
            {
                await iis.CreatePoolAsync(form.Pool, new IisAccount(IisIdentity.ApplicationPool)).ConfigureAwait(false);
            }

            await iis.CreateSiteAsync(form.Name, form.Bindings[0], form.Pool).ConfigureAwait(false);
        });
    }

    internal async Task NewPoolAsync()
    {
        if (_card.Runs is { Iis: { } iis } runs && _picture is { } picture && await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Pool, picture)) is { Account: { } account } form && _card.CanUse)
        {
            await _card.ActAsync(DeployReach.OfPool(form.Name), () => iis.CreatePoolAsync(form.Name, account));
        }
    }

    private async Task ChangeAccountAsync(DeployIisRow row)
    {
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture || !await MayAsync(row, "Change the account of", UsesOf(row, "Change")))
        {
            return;
        }

        if (await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Account, picture, pool: picture.Pools.FirstOrDefault(p => p.Name == row.Name))) is { Account: { } account } && _card.CanUse)
        {
            await _card.ActAsync(DeployReach.OfPool(row.Name), () => iis.SetPoolAccountAsync(row.Name, account));
        }
    }

    private async Task ChangeBindingsAsync(DeployIisRow row)
    {
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture || SiteOf(row) is not { } site || !await MayAsync(row, "Change the addresses of"))
        {
            return;
        }

        if (await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Bindings, picture, site)) is { } form && _card.CanUse)
        {
            await _card.ActAsync(DeployReach.OfSite(row.Name), () => iis.SetSiteBindingsAsync(row.Name, form.Bindings));
        }
    }

    private async Task ChangeFolderAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is { } iis && await MayAsync(row, "Change the folder of") && _card.PickFolder($"Choose the folder of {NameOf(row)}") is { } folder)
        {
            (string site, string path) = PlaceOf(row);
            await _card.ActAsync(DeployReach.OfSite(site), () => iis.SetFolderAsync(site, path, folder));
        }
    }

    private async Task ChangePoolAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is not { } iis || _picture is not { } picture || _card.Dialogs is not { } dialogs || !await MayAsync(row, "Change the pool of"))
        {
            return;
        }

        DialogChoice? choice = await dialogs.PickAsync("Application pool", $"{NameOf(row)} runs in the one you choose.",
            [.. picture.Pools.Select(p => new DialogChoice(p.Name, p.Name, DeployFormViewModel.AccountText(p)))], selectedKey: row.Pool);
        if (choice is not null && _card.CanUse && !IisPlaces.Same(choice.Key, row.Pool))
        {
            (string site, string path) = PlaceOf(row);
            await _card.ActAsync(new DeployReach([site], [row.Pool, choice.Key], []), () => iis.SetPoolOfAsync(site, path, choice.Key));
        }
    }

    private async Task DeleteAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is not { } iis)
        {
            return;
        }

        string what = row.IsPool ? "application pool" : "website";
        string more = row.IsPool ? "IIS refuses while something uses it."
            : $"{string.Join('\n', SiteOf(row)?.Applications.Where(a => a.Path != "/").Take(8).Select(a => $"{row.Name}{a.Path} goes with it.") ?? [])}\nIts folder stays on the disk.".Trim();
        if (await _card.ConfirmAsync($"Delete the {what} “{row.Name}”?", $"{more}{(row.IsOurs ? string.Empty : $"\n\nNo Deploy card made this {what}.")}\n\nThis can't be undone.", "Delete", DialogTone.Danger))
        {
            await _card.ActAsync(row.IsPool ? DeployReach.OfPool(row.Name) : DeployReach.OfSite(row.Name), () => row.IsPool ? iis.DeletePoolAsync(row.Name) : iis.DeleteSiteAsync(row.Name));
        }
    }

    private async Task RemoveAsync(InstalledProject installed)
    {
        if (_card.Runs?.Iis is { } iis && await _card.ConfirmAsync($"Remove “{installed.Name}” from IIS?", "It stops answering, and its files and its backup on this computer's IIS are deleted. The published files in its card stay.", "Remove from IIS", DialogTone.Danger))
        {
            await _card.ActAsync(DeployReach.OfProject(installed.ProjectId, installed.LivePool, installed.Target.Pool), () => iis.RemoveAsync(installed.ProjectId));
        }
    }

    /// <summary>What no Deploy card made is never changed without a yes that names it.</summary>
    private async Task<bool> MayAsync(DeployIisRow row, string verb, string? more = null)
    {
        if (row.IsOurs && more is null)
        {
            return true;
        }

        string what = row.IsPool ? "application pool" : row.IsApplication ? "application" : "website";
        return await _card.ConfirmAsync($"{verb} the {what} “{NameOf(row)}”?", string.Join("\n\n", new[] { more, row.IsOurs ? null : $"No Deploy card made this {what}." }.OfType<string>()), verb.Split(' ')[0]);
    }

    private string? UsesOf(DeployIisRow row, string verb) =>
        row.IsPool && verb != "Start" && _picture?.Pools.FirstOrDefault(p => p.Name == row.Name) is { Uses: { Count: > 1 } uses } ? $"Everything in it is touched:\n{string.Join('\n', uses.Take(8))}{(uses.Count > 8 ? "\n…" : string.Empty)}" : null;

    private IisSite? SiteOf(DeployIisRow row) => _picture?.Sites.FirstOrDefault(s => s.Name == (row.IsApplication ? row.Site : row.Name));

    private InstalledProject? InstalledAt(DeployIisRow row)
    {
        (string site, string path) = PlaceOf(row);
        return _card.Runs?.Installed.FirstOrDefault(i => IisPlaces.Same(i.Target.Site, site) && IisPlaces.Same(i.Target.Path, path));
    }

    private static (string Site, string Path) PlaceOf(DeployIisRow row) => row.IsApplication ? (row.Site, row.Name) : (row.Name, "/");

    private static string NameOf(DeployIisRow row) => row.IsApplication ? row.Site + row.Name : row.Name;

    private string AddressOf(DeployIisRow row) => SiteOf(row) is { } site ? IisPlaces.AddressOf(site.Bindings, row.IsApplication ? row.Name : string.Empty) : string.Empty;

    // ---------------------------------------------------------------- the lines

    private void Take(IisPicture? picture)
    {
        _picture = picture;
        List<DeployIisRow> rows = [];
        if (picture is not null)
        {
            rows.Add(new DeployIisRow(this, DeployIisKind.Heading, SitesHeading, string.Empty, IisRunState.Unknown, true));
            foreach (IisSite site in picture.Sites)
            {
                IisApplication? root = site.Applications.FirstOrDefault(a => a.Path == "/");
                rows.Add(new DeployIisRow(this, DeployIisKind.Site, site.Name, string.Join(", ", site.Bindings.Select(b => $"{(b.HostName.Length > 0 ? b.HostName : string.Empty)}:{b.Port.ToString(CultureInfo.InvariantCulture)}")),
                    site.State, site.Ours, pool: root?.Pool ?? string.Empty, folder: root?.Folder ?? string.Empty));
                rows.AddRange(site.Applications.Where(a => a.Path != "/").OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(a => new DeployIisRow(this, DeployIisKind.Application, a.Path, a.Pool, IisRunState.Unknown, a.Ours, site.Name, a.Pool, a.Folder)));
            }

            rows.Add(new DeployIisRow(this, DeployIisKind.Heading, PoolsHeading, string.Empty, IisRunState.Unknown, true));
            rows.AddRange(picture.Pools.Select(p => new DeployIisRow(this, DeployIisKind.Pool, p.Name, DeployFormViewModel.AccountText(p), p.State, p.Ours)));
        }

        // Only what changed is drawn again, so a button under the mouse stays.
        for (int i = 0; i < rows.Count; i++)
        {
            if (i >= Rows.Count)
            {
                Rows.Add(rows[i]);
            }
            else if (Rows[i].Key != rows[i].Key)
            {
                Rows[i] = rows[i];
            }
        }

        while (Rows.Count > rows.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        OnPropertyChanged(nameof(IsLoading));
    }
}
