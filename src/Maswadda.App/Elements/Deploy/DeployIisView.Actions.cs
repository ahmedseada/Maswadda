using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What is done with one line.</summary>
public sealed partial class DeployIisView
{
    internal IReadOnlyList<ActionDescriptor> MenuOf(DeployIisRow row)
    {
        var menu = new ActionList();
        if (!_card.CanUse || row.IsHeading)
        {
            return [];
        }

        if (_selected.Count > 1 && _selected.Contains(row))
        {
            return SeveralChoices;
        }

        if (row.CanToggle)
        {
            menu.Add("iis.toggle", row.ToggleText, row.ToggleCommand, ActionGroups.Open, 0);
        }

        if (row.IsPool)
        {
            menu.Add("iis.recycle", "Recycle", row.RecycleCommand, ActionGroups.Open, 1, toolTip: "Starts what is in it again");
            menu.Add("iis.account", "Account…", Command(() => ChangeAccountAsync(row), "Account", row), ActionGroups.Element, 0);
            if (PoolOf(row) is { Identity: IisIdentity.ServiceAccount })
            {
                menu.Add("iis.login", "Check Login", CheckCommandOf(row), ActionGroups.Element, 1, toolTip: DeployAccountViewModel.CheckTip);
            }

            menu.Add("iis.settings", "Settings", new RelayCommand(() => ShowDetails(row)), ActionGroups.Element, 2, toolTip: "Start mode, idle time, recycling, 32-bit");
        }
        else
        {
            if (AddressOf(row) is { Length: > 0 } address)
            {
                menu.Add("iis.open", "Open in the Browser", row.OpenCommand, ActionGroups.Open, 1, toolTip: address);
            }

            if (row.Folder.Length > 0)
            {
                menu.Add("iis.files", "Open Folder", FilesCommandOf(row), ActionGroups.Open, 2, toolTip: row.Folder);
            }

            if (IsSite(row))
            {
                menu.Add("iis.bindings", "Addresses…", Command(() => ChangeBindingsAsync(row), "Addresses", row), ActionGroups.Element, 0, toolTip: "Ports and host names");
            }

            if (!row.IsOurs)
            {
                menu.Add("iis.folder", "Folder…", FolderCommandOf(row), ActionGroups.Element, 1, toolTip: row.Folder); // a Deploy card's own folder is a version's
            }

            menu.Add("iis.pool", "Application Pool…", PoolCommandOf(row), ActionGroups.Element, 2, toolTip: row.Pool);
            if (InstalledAt(row) is { } installed)
            {
                menu.Add(new ActionDescriptor("iis.remove", "Remove from IIS…", Command(() => RemoveAsync(installed), "Remove from IIS", row)) { Group = ActionGroups.Danger, Order = 0, IsDestructive = true });
            }
        }

        if (row.CanToggle)
        {
            string? stays = WhyItStays(row);
            menu.Add(new ActionDescriptor("iis.delete", "Delete…", Command(() => DeleteAsync(row), "Delete", row)) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash", IsEnabled = stays is null, ToolTip = stays });
        }

        return menu.Build();
    }

    internal ICommand PoolCommandOf(DeployIisRow row) => Command(() => ChangePoolAsync(row), "Application Pool", row);

    internal ICommand FolderCommandOf(DeployIisRow row) => Command(() => ChangeFolderAsync(row), "Folder", row);

    internal ICommand BindingsCommandOf(DeployIisRow row) => Command(() => ChangeBindingsAsync(row), "Addresses", row);

    internal ICommand AccountCommandOf(DeployIisRow row) => Command(() => ChangeAccountAsync(row), "Account", row);

    internal ICommand FilesCommandOf(DeployIisRow row) => new AsyncRelayCommand(() => _card.OpenFolderAsync(row.Folder), onError: ex => _card.Report("Open Folder", ex));

    /// <summary>In the browser.</summary>
    internal void Open(DeployIisRow row) => _card.Open(AddressOf(row));

    private void ShowDetails(DeployIisRow row)
    {
        if (row.Details is null)
        {
            Expand(row);
        }
    }

    internal async Task ToggleAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is not { } iis)
        {
            return;
        }

        string verb = row.ToggleText;
        bool isUp = row.IsUp;
        DeployReach reach = row.IsPool ? DeployReach.OfPool(row.Name) : DeployReach.OfSite(row.Name);
        IisPicture now = await Task.Run(() => iis.ReadAsync());
        IisRunState? state = row.IsPool ? now.Pools.FirstOrDefault(p => p.Name == row.Name)?.State : now.Sites.FirstOrDefault(s => s.Name == row.Name)?.State;
        if (isUp != (state is IisRunState.Started or IisRunState.Starting))
        {
            await _card.LookAfterAsync(reach); // it changed since the view looked, so what the user clicked is done already
        }
        else if (await MayAsync(row, verb, UsesOf(row, verb)))
        {
            await RunAsync($"{Doing(verb)} {row.Name}…", reach, work => StepOf(iis, row, isUp ? DeployIisAct.Stop : DeployIisAct.Start, work.Token));
        }
    }

    internal async Task RecycleAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is { } iis && await MayAsync(row, "Recycle"))
        {
            await RunAsync($"Recycling {row.Name}…", DeployReach.OfPool(row.Name), work => iis.RecyclePoolAsync(row.Name, work.Token));
        }
    }

    internal async Task NewSiteAsync()
    {
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture
            || await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Site, picture)) is not { } form || !_card.CanUse)
        {
            return;
        }

        await RunAsync($"Making {form.Name}…", new DeployReach([form.Name], [form.Pool], []), async work =>
        {
            if (form.Pool.Length > 0 && picture.Pools.All(p => !IisPlaces.Same(p.Name, form.Pool)))
            {
                await iis.CreatePoolAsync(form.Pool, new IisAccount(IisIdentity.ApplicationPool), work.Token).ConfigureAwait(false);
            }

            await iis.CreateSiteAsync(form.Name, form.Bindings[0], form.Pool, work.Token).ConfigureAwait(false);
        });
    }

    internal async Task NewPoolAsync()
    {
        if (_card.Runs is { Iis: { } iis } runs && _picture is { } picture && await runs.Windows.AskFormAsync(_card.WithLoginCheck(new DeployFormViewModel(DeployFormKind.Pool, picture))) is { Account: { } account } form && _card.CanUse)
        {
            await RunAsync($"Making {form.Name}…", DeployReach.OfPool(form.Name), work => iis.CreatePoolAsync(form.Name, account, work.Token));
        }
    }

    private async Task ChangeAccountAsync(DeployIisRow row)
    {
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture || !await MayAsync(row, "Change the account of", UsesOf(row, "Change")))
        {
            return;
        }

        if (await runs.Windows.AskFormAsync(_card.WithLoginCheck(new DeployFormViewModel(DeployFormKind.Account, picture, pool: PoolOf(row)))) is { Account: { } account } && _card.CanUse)
        {
            runs.Logins.Forget(row.Name);
            await RunAsync($"Changing the account of {row.Name}…", DeployReach.OfPool(row.Name), work => iis.SetPoolAccountAsync(row.Name, account, work.Token));
        }
    }

    private async Task ChangeBindingsAsync(DeployIisRow row)
    {
        string name = NameOfSite(row);
        if (_card.Runs is not { Iis: { } iis } runs || _picture is not { } picture || SiteOf(row) is not { } site || !await MayAsync(row, "Change the addresses of"))
        {
            return;
        }

        if (await runs.Windows.AskFormAsync(new DeployFormViewModel(DeployFormKind.Bindings, picture, site)) is { } form && _card.CanUse)
        {
            await RunAsync($"Changing {name}…", DeployReach.OfSite(name), work => iis.SetSiteBindingsAsync(name, form.Bindings, work.Token));
        }
    }

    private async Task ChangeFolderAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is { } iis && await MayAsync(row, "Change the folder of") && _card.PickFolder($"Choose the folder of {NameOf(row)}") is { } folder)
        {
            (string site, string path) = PlaceOf(row);
            await RunAsync($"Changing {NameOf(row)}…", DeployReach.OfSite(site), work => iis.SetFolderAsync(site, path, folder, work.Token));
        }
    }

    private async Task ChangePoolAsync(DeployIisRow row)
    {
        if (_card.Runs?.Iis is not { } iis || _picture is not { } picture || _card.Dialogs is not { } dialogs || !await MayAsync(row, "Change the pool of"))
        {
            return;
        }

        string from = row.Pool;
        DialogChoice? choice = await dialogs.PickAsync("Application pool", $"{NameOf(row)} runs in the one you choose.",
            [.. picture.Pools.Select(p => new DialogChoice(p.Name, p.Name, DeployFormViewModel.AccountText(p)))], selectedKey: from);
        if (choice is not null && _card.CanUse && !IisPlaces.Same(choice.Key, from))
        {
            (string site, string path) = PlaceOf(row);
            await RunAsync($"Moving {NameOf(row)}…", new DeployReach([site], [from, choice.Key], []), work => iis.SetPoolOfAsync(site, path, choice.Key, work.Token));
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
            await RunAsync($"Deleting {row.Name}…", row.IsPool ? DeployReach.OfPool(row.Name) : DeployReach.OfSite(row.Name), work => StepOf(iis, row, DeployIisAct.Delete, work.Token));
        }
    }

    private async Task RemoveAsync(InstalledProject installed)
    {
        if (_card.Runs?.Iis is { } iis && await _card.ConfirmAsync($"Remove “{installed.Name}” from IIS?", "It stops answering, and its files and versions on this computer's IIS are deleted. The published files in its card stay.", "Remove from IIS", DialogTone.Danger))
        {
            await RunAsync($"Removing {installed.Name}…", DeployReach.OfProject(installed.ProjectId, installed.Target.Pool), work => iis.RemoveAsync(installed.ProjectId, work.Token));
        }
    }

    /// <summary>Changes the settings of a pool. It starts anew with them.</summary>
    /// <returns>True when IIS has them.</returns>
    internal async Task<bool> SetSettingsAsync(DeployIisRow row, IisPoolSettings settings)
    {
        bool isDone = false;
        if (_card.Runs?.Iis is IIisTools tools && await MayAsync(row, "Change the settings of", UsesOf(row, "Change")))
        {
            await RunAsync($"Changing {row.Name}…", DeployReach.OfPool(row.Name), async work =>
            {
                await tools.SetPoolSettingsAsync(row.Name, settings, work.Token).ConfigureAwait(false);
                isDone = true;
            });
        }

        return isDone;
    }

    /// <summary>What no Deploy card made is never changed without a yes that names it.</summary>
    private async Task<bool> MayAsync(DeployIisRow row, string verb, string? more = null)
    {
        if (row.IsOurs && more is null)
        {
            return true;
        }

        string what = row.IsPool ? "application pool" : IsSite(row) ? "website" : "application";
        return await _card.ConfirmAsync($"{verb} the {what} “{NameOf(row)}”?", string.Join("\n\n", new[] { more, row.IsOurs ? null : $"No Deploy card made this {what}." }.OfType<string>()), verb.Split(' ')[0]);
    }

    private string? UsesOf(DeployIisRow row, string verb) =>
        row.IsPool && verb != "Start" && UsesOf(row.Name) is { Length: > 1 } uses ? $"Everything in it is touched:\n{string.Join('\n', uses.Take(8).Select(u => DeployIisLines.NameOf(u.Site.Name, u.Application.Path)))}{(uses.Length > 8 ? "\n…" : string.Empty)}" : null;

    /// <summary>What runs in a pool.</summary>
    internal (IisSite Site, IisApplication Application)[] UsesOf(string pool) =>
        [.. _picture?.Sites.SelectMany(s => s.Applications.Where(a => IisPlaces.Same(a.Pool, pool)).Select(a => (s, a))) ?? []];

    /// <summary>Why it can't be deleted; null when it can.</summary>
    private string? WhyItStays(DeployIisRow row) =>
        !row.IsPool ? null
        : IisPlaces.Same(row.Name, IisPlaces.DefaultPool) ? "It stays: IIS puts new applications into it"
        : UsesOf(row.Name) is { Length: > 0 } uses ? $"{DeployIisLines.NameOf(uses[0].Site.Name, uses[0].Application.Path)}{(uses.Length > 1 ? $" and {uses.Length - 1} more use" : " uses")} it"
        : null;

    internal IisPool? PoolOf(DeployIisRow row) => _picture?.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, row.Name));

    internal IisSite? SiteOf(DeployIisRow row) => _picture?.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, NameOfSite(row)));

    private InstalledProject? InstalledAt(DeployIisRow row)
    {
        (string site, string path) = PlaceOf(row);
        return _card.Runs?.Installed.FirstOrDefault(i => IisPlaces.Same(i.Target.Site, site) && IisPlaces.Same(i.Target.Path, path));
    }

    /// <summary>The website itself, also where it stands under its pool.</summary>
    private static bool IsSite(DeployIisRow row) => row.Kind == DeployIisKind.Site || row is { IsApplication: true, Name: "/" };

    private static string NameOfSite(DeployIisRow row) => row.IsApplication ? row.Site : row.Name;

    private static (string Site, string Path) PlaceOf(DeployIisRow row) => row.IsApplication ? (row.Site, row.Name) : (row.Name, "/");

    private static string NameOf(DeployIisRow row) => row.IsApplication ? DeployIisLines.NameOf(row.Site, row.Name) : row.Name;

    internal string AddressOf(DeployIisRow row) => SiteOf(row) is { } site ? IisPlaces.AddressOf(site.Bindings, IsSite(row) ? string.Empty : row.Name) : string.Empty;

    private bool IsChanging(DeployIisRow row) =>
        _card.Runs?.IsChanging(r => row.IsPool ? r.HasPool(row.Name) : r.HasSite(NameOfSite(row)) || r.HasPool(row.Pool)) == true;
}
