using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>The card's lists with their publish folder, the order of the apps, and what can be changed of an app later.</summary>
public sealed partial class DeployElementViewModel
{
    public ICommand ReorderCommand { get; private set; } = null!;

    public ICommand StartAllCommand { get; private set; } = null!;

    public ICommand StopAllCommand { get; private set; } = null!;

    internal DeployList CurrentList => ElementCore.Current;

    public string ListName => CurrentList.Name;

    /// <summary>A narrow card needs the room for its title, and its lines say the same.</summary>
    public string CountShown => Width < 380 && !IsCollapsed ? string.Empty : CountText;

    /// <summary>"2 of 3 running", when IIS was asked.</summary>
    public string CountText => IsConnected && Rows.Count(r => r.Installed is not null) is var all and > 0 ? $"{Rows.Count(r => r.IsRunning)} of {all} running" : string.Empty;

    public bool HasInstalled => Rows.Any(r => r.Installed is not null);

    public bool HasUp => Rows.Any(r => r.Installed is not null && r.IsUp);

    public static string PublishFolderTip => "A copy of every publish goes there, in a folder for each app. The card keeps its own, for going back, IIS and an export.";

    public static string StopAllText => "Stops the apps of this list. What shares a website or pool with one is named first.";

    public IReadOnlyList<ActionDescriptor> PublishFolderChoices => new ActionList()
        .Add("deploy.folder.choose", CurrentList.PublishFolder.Length > 0 ? "Change…" : "Choose a Folder…", Act(ChoosePublishFolderAsync, "Publish Folder"), ActionGroups.Edit, 0, iconKey: "IconFolder", toolTip: PublishFolderTip)
        .Add(new ActionDescriptor("deploy.folder.open", "Open Folder", Act(() => OpenFolderAsync(CurrentList.PublishFolder), "Open Folder")) { Group = ActionGroups.Edit, Order = 1, IsEnabled = CurrentList.PublishFolder.Length > 0, ToolTip = CurrentList.PublishFolder.Length > 0 ? CurrentList.PublishFolder : "There is none yet" })
        .Add(new ActionDescriptor("deploy.folder.none", "Only in the Card", Act(() => ApplyAsync(core => core.ChangeList(core.Current.Id, l => l with { PublishFolder = string.Empty })), "Publish Folder"))
        {
            Group = ActionGroups.Edit, Order = 2, IsChecked = CurrentList.PublishFolder.Length == 0, ToolTip = "The files in the folder stay as they are"
        }).Build();

    public const string IisFolderTip = "Each app of the card gets a folder with its name in it. An app that runs already moves there with its next deploy.";

    /// <summary>Where IIS runs the apps of the card from, when an app has no folder of its own.</summary>
    public IReadOnlyList<ActionDescriptor> IisFolderChoices => new ActionList()
        .Add("deploy.iisFolder.choose", ElementCore.Data.IisFolder is null ? "Choose a Folder…" : "Change…", Act(ChooseIisFolderAsync, "Folder in IIS"), ActionGroups.Edit, 0, iconKey: "IconFolder", toolTip: ElementCore.Data.IisFolder ?? IisFolderTip)
        .Add(new ActionDescriptor("deploy.iisFolder.usual", "Usual Folder", Act(() => ApplyAsync(core => core.SetIisFolder(null)), "Folder in IIS"))
        {
            Group = ActionGroups.Edit, Order = 1, IsChecked = ElementCore.Data.IisFolder is null, ToolTip = "In the folder of its website, such as C:\\inetpub\\wwwroot\\shop"
        }).Build();

    /// <summary>As the environments of an Environment card: each list has its own apps, places and publish folder.</summary>
    public IReadOnlyList<ActionDescriptor> ListChoices
    {
        get
        {
            DeployList now = CurrentList;
            var menu = new ActionList();
            foreach ((DeployList list, int i) in ElementCore.Lists.Select((l, i) => (l, i)))
            {
                menu.Add(new ActionDescriptor($"deploy.list.{list.Id}", list.Name, Act(() => list.Id == CurrentList.Id ? Task.CompletedTask : ApplyAsync(core => core.Show(list.Id)), "List")) { Group = ActionGroups.Open, Order = i, IsChecked = list.Id == now.Id });
            }

            menu.Add("deploy.list.new", "New List…", Act(() => NewListAsync(null), "New List"), ActionGroups.Edit, 0, iconKey: "IconPlus", toolTip: "For example Test and Live, each with its own apps and places");
            menu.Add("deploy.list.copy", "Duplicate…", Act(() => NewListAsync(now), "Duplicate List"), ActionGroups.Edit, 1, toolTip: "The same apps once more, to publish and deploy them to other places");
            menu.Add("deploy.list.rename", "Rename…", Act(RenameListAsync, "Rename List"), ActionGroups.Edit, 2, iconKey: "IconEdit");
            menu.Add(new ActionDescriptor("deploy.list.delete", "Delete List…", Act(DeleteListAsync, "Delete List"))
            {
                Group = ActionGroups.Danger, IsDestructive = true, IconKey = "IconTrash", IsEnabled = ElementCore.Lists.Count > 1, ToolTip = ElementCore.Lists.Count > 1 ? "IIS is not touched" : "A card needs one list"
            });
            return menu.Build();
        }
    }

    private void MakeListCommands()
    {
        ReorderCommand = new AsyncRelayCommand<DropRequest>(ReorderAsync, r => CanUse && r is { Payload: DeployRow moved, Target: DeployRow target } && Rows.Contains(moved) && Rows.Contains(target) && moved.Rank == target.Rank, ex => Report("Move", ex));
        StartAllCommand = new AsyncRelayCommand(() => ToggleAllAsync([.. Rows], stops: false), () => CanUse && !_isBusy && HasInstalled, ex => Report("Start All", ex));
        StopAllCommand = new AsyncRelayCommand(() => ToggleAllAsync([.. Rows], stops: true), () => CanUse && !_isBusy && HasUp, ex => Report("Stop All", ex));
    }

    internal bool IsTaken(string name, Guid except) => ElementCore.IsTaken(name, CurrentList.Id, except);

    internal DeployProject? UserOf(string folder, IReadOnlyCollection<Guid> except) => ElementCore.UserOf(folder, except);

    internal DeployFolder? FolderOf(DeployProject project) => ElementCore.FolderOf(project);

    internal IReadOnlyList<DeployList> OtherLists => [.. ElementCore.Lists.Where(l => l.Id != CurrentList.Id)];

    private AsyncRelayCommand Act(Func<Task> run, string name) => new(run, () => CanUse, ex => Report(name, ex));

    // ---------------------------------------------------------------- lists

    private async Task NewListAsync(DeployList? from)
    {
        if (await AskNameAsync(from is null ? "New List" : $"Duplicate “{from.Name}”", "Name, for example Live", string.Empty) is not { } name)
        {
            return;
        }

        if (ElementCore.Lists.Any(l => IisPlaces.Same(l.Name, name)))
        {
            Notice = $"There is a list “{name}” already.";
            return;
        }

        IReadOnlyDictionary<Guid, Guid> oldProjectOf = new Dictionary<Guid, Guid>();
        Guid made = default;
        await ApplyAsync(core => (oldProjectOf, made) = (core.AddList(name, from?.Id), core.Current.Id));
        if (from is not null)
        {
            await CopyVariablesAsync(oldProjectOf, from.Id, made);
        }
    }

    private async Task RenameListAsync()
    {
        DeployList list = CurrentList;
        if (await AskNameAsync("Rename List", "Name, for example Live", list.Name) is { } name)
        {
            await ApplyAsync(core => core.ChangeList(list.Id, l => l with { Name = name }));
        }
    }

    private async Task DeleteListAsync()
    {
        DeployList list = CurrentList;
        if (ElementCore.Lists.Count > 1 && await ConfirmAsync($"Delete the list “{list.Name}”?", $"Its {(Rows.Count == 1 ? "app goes" : $"{Rows.Count} apps go")} from the card with {(Rows.Count == 1 ? "its" : "their")} published files. IIS and the publish folders are not touched. Ctrl+Z brings it back.", "Delete", DialogTone.Danger))
        {
            await ApplyAsync(core => core.RemoveList(list.Id));
        }
    }

    private async Task<string?> AskNameAsync(string title, string message, string now) =>
        Host is not null && DeployNames.Clean(await Host.PromptAsync(title, message, now)) is { Length: > 0 } name && !IsDisposed && CanUse ? name : null;

    // ---------------------------------------------------------------- the publish folder

    private async Task ChoosePublishFolderAsync()
    {
        if (PickFolder("Choose the folder for the published apps") is not { } folder)
        {
            return;
        }

        // A name that nothing has: what is wrong then is the folder itself.
        DeployProject[] projects = [.. ElementCore.Shown];
        string name = $"new-{Guid.NewGuid():N}";
        if (await ProblemOfAsync(new DeployFolder(folder, name), projects.Length == 0 ? [new DeployProject()] : projects) is { } problem)
        {
            Notice = problem;
            return;
        }

        await ApplyAsync(core => core.ChangeList(core.Current.Id, l => l with { PublishFolder = folder }));
        Notice = null;
    }

    private async Task ChooseIisFolderAsync()
    {
        if (PickFolder("Choose the folder in IIS for the apps of this card") is not { } folder)
        {
            return;
        }

        // The helper can say it only for an app with a place. Each app shows its own answer under Live.
        Notice = null;
        if (Rows.FirstOrDefault(r => (r.Installed?.Target ?? r.Project.Target) is not null) is { } row
            && await FindFolderAsync(row, (row.Installed?.Target ?? row.Project.Target)!, Path.Combine(folder, DeployNames.FolderFrom(row.Name))) is { Problem: { } problem })
        {
            Notice = problem;
            return;
        }

        await ApplyAsync(core => core.SetIisFolder(folder));
    }

    /// <summary>The folder of an app in that of the card; null when the card has none.</summary>
    internal string? IisFolderInCard(DeployProject project) => ElementCore.IisFolderOf(project with { IisFolder = null });

    /// <param name="target">Where it goes; null for where it is.</param>
    internal DeployIisFolderBox FolderBoxOf(DeployRow row, bool saves, Func<DeployTarget?>? target = null)
    {
        DeployTarget? now = row.Installed?.Target ?? row.Project.Target;
        return new DeployIisFolderBox(row.Project.IisFolder, IisFolderInCard(row.Project), row.Installed?.Folder,
            async folder => (target is null ? now : target()) is { } at ? await FindFolderAsync(row, at, folder) : null,
            () => PickFolder($"Choose the folder that IIS runs {row.Name} from"), saves ? wish => TakeFolderAsync(row.Project.Id, wish) : null, ex => Report("Folder in IIS", ex));
    }

    /// <summary>Null when IIS was not asked yet or can't say it; the deploy asks again in any case.</summary>
    private async Task<DeployFolderAnswer?> FindFolderAsync(DeployRow row, DeployTarget target, string? folder)
    {
        if (Runs is not { IsConnected: true, Iis: { } iis })
        {
            return null;
        }

        try
        {
            (Guid id, string name) = (row.Project.Id, row.Project.Name);
            return await Task.Run(() => iis.FindFolderAsync(id, name, target, folder));
        }
        catch (DeployException)
        {
            return null;
        }
    }

    /// <summary>It counts from the next deploy.</summary>
    private Task TakeFolderAsync(Guid project, DeployFolderWish wish) =>
        CanUse && ElementCore.Find(project) is { } now ? ApplyAsync(core => core.Put(now with { IisFolder = wish.Folder })) : Task.CompletedTask;

    private Task<string?> ProblemOfAsync(DeployFolder folder, IReadOnlyList<DeployProject> projects) => Runs?.Folder is not { } check ? Task.FromResult<string?>("This Maswadda has no part that fills publish folders.")
        : Task.Run(() => projects.Select(p => check.ProblemOf(folder.Root, folder.Name, p.Id, p.Source)).FirstOrDefault(p => p is not null));

    /// <param name="folder">See <see cref="DeployProject.Folder"/>.</param>
    internal async Task SetFolderAsync(DeployRow row, string? folder)
    {
        DeployProject next = row.Project with { Folder = folder };
        if (FolderOf(next) is { } to && ((UserOf(to.Path, [next.Id]) is { } user ? $"The files of “{user.Name}” go to {to.Path}. Choose another folder." : null) ?? await ProblemOfAsync(to, [next])) is { } problem)
        {
            Notice = problem;
        }
        else if (!IsDisposed && CanUse && ElementCore.Find(next.Id) is { } now)
        {
            Notice = null;
            await ApplyAsync(core => core.Put(now with { Folder = folder }));
        }
    }

    internal Task ChooseFolderAsync(DeployRow row) => PickFolder($"Choose the folder for {row.Name}") is { } folder ? SetFolderAsync(row, folder) : Task.CompletedTask;

    /// <summary>Puts the newest version into the publish folder without building it again.</summary>
    internal async Task CopyToFolderAsync(DeployRow row)
    {
        if (Runs is { } runs && row.Newest is { } newest)
        {
            await runs.RunAsync(row.Project.Id, DeployState.Publishing, async (run, ct) =>
            {
                if (await runs.PutInFolderAsync(Id, row.Project.Id, newest.Id, runs.ReportTo(row.Project.Id, run), ct).ConfigureAwait(false) is { } problem)
                {
                    throw new DeployException(problem);
                }
            });
        }
    }

    internal async Task OpenFolderAsync(string folder)
    {
        if (!await Task.Run(() => Directory.Exists(folder)))
        {
            Notice = $"{folder} is not there.";
        }
        else if (GetAppService<IShellLauncherPort>() is { } shell)
        {
            await shell.OpenInDefaultAppAsync(folder);
        }
    }

    /// <summary>Opens the folder that IIS runs an app from. The helper lets the user read it first.</summary>
    internal async Task OpenIisFolderAsync(string site, string path)
    {
        if (Runs?.Iis is { } iis)
        {
            Notice = null;
            await OpenFolderAsync(await Task.Run(() => iis.LetSeeFolderAsync(site, path)));
        }
    }

    // ---------------------------------------------------------------- what can be changed of an app

    internal void StartRename(DeployRow row) => row.IsRenaming = true;

    /// <summary>Only the card and the app's publish folder get the new name; IIS keeps its own.</summary>
    internal async Task RenameAsync(DeployProject project, string typed)
    {
        string name = DeployNames.Clean(typed);
        if (name.Length == 0 || name == project.Name || !CanUse || ElementCore.Find(project.Id) is not { } now)
        {
            return;
        }

        DeployFolder? old = ElementCore.FolderOf(now), next = ElementCore.FolderOf(now with { Name = name });
        if (ElementCore.IsTaken(name, now.List, now.Id))
        {
            Notice = $"“{name}” is on this card already. Choose another name.";
            return;
        }

        if (next is not null && UserOf(next.Path, [now.Id]) is { } user)
        {
            Notice = $"The files of “{user.Name}” go to {next.Path}. Choose another name.";
            return;
        }

        Notice = null;
        await ApplyAsync(core => core.Put(now with { Name = name }));
        if (old is not null && next is not null && Runs is { } runs && await runs.RenameFolderAsync(now.Id, old, next.Name) is { } note && !IsDisposed)
        {
            Notice = note;
        }
    }

    internal async Task SetEnvironmentAsync(DeployRow row, string environment)
    {
        if (ElementCore.Find(row.Project.Id) is { } now && now.Environment != environment)
        {
            await ApplyAsync(core => core.Put(now with { Environment = environment }));
        }
    }

    /// <summary>The project moved on the disk, or one that was added published gets its source.</summary>
    internal async Task ChangeSourceAsync(DeployRow row)
    {
        if (PickFolder($"Choose the project's folder of {row.Name}") is not { } folder)
        {
            return;
        }

        Notice = null;
        Found[] found = await Task.Run(() => FindAsync(folder));
        if (found is not [{ Problem: null, IsPublished: false } one])
        {
            Notice = found is [{ Problem: { } problem }] ? problem : found is [{ IsPublished: true }] ? "This folder is published already, so there is nothing to build in it." : "There are several projects in it. Choose the folder of one.";
        }
        else if (ElementCore.FindSource(one.Path) is { } other && other.Id != row.Project.Id)
        {
            Notice = $"It is on the card already, as “{other.Name}”.";
        }
        else if (!IsDisposed && CanUse && ElementCore.Find(row.Project.Id) is { } now)
        {
            await ApplyAsync(core => core.Put(now with { Source = one.Path, Kind = one.Kind, Environment = one.Environments.Contains(now.Environment) ? now.Environment : one.Environments.FirstOrDefault() ?? string.Empty }));
        }
    }

    /// <summary>The same app once more, in this list or in another one.</summary>
    internal async Task DuplicateAsync(DeployRow row, Guid? list = null)
    {
        Guid to = list ?? row.Project.List;
        DeployProject copy = DeployElementCore.Again(row.Project) with { List = to };
        await CopyVariablesAsync(new Dictionary<Guid, Guid> { [copy.Id] = row.Project.Id });
        await ApplyAsync(core =>
        {
            core.Put(copy with { Name = DeployNames.Unique(core.IsUsed(copy.Name, to) ? $"{copy.Name} copy" : copy.Name, n => core.IsUsed(n, to)) });
            if (to == row.Project.List)
            {
                core.Move(copy.Id, Rows.IndexOf(row) + 1);
            }
        });
        if (list is not null)
        {
            Notice = $"{row.Name} is in “{ElementCore.Lists.First(l => l.Id == to).Name}” too, without its published files and its place.";
        }
    }

    /// <summary>Past the next one in its part of the list; the parts themselves say how the apps are.</summary>
    internal Task MoveAsync(DeployRow row, int by) => Apps.Beside(row, by) is { } other ? ApplyAsync(core => core.Move(row.Project.Id, Rows.IndexOf(other))) : Task.CompletedTask;

    private async Task ReorderAsync(DropRequest? request)
    {
        if (request is { Payload: DeployRow moved, Target: DeployRow target } && moved != target)
        {
            int from = Rows.IndexOf(moved);
            int to = Rows.IndexOf(target) + (request.Placement == DropPlacement.After ? 1 : 0);
            await ApplyAsync(core => core.Move(moved.Project.Id, from < to ? to - 1 : to));
        }
    }

    // ---------------------------------------------------------------- IIS, for all and for the place of one

    /// <summary>Asks all questions first, and then starts or stops them together.</summary>
    private async Task ToggleAllAsync(IReadOnlyList<DeployRow> rows, bool stops)
    {
        Notice = null;
        List<DeployToggle> all = [];
        HashSet<string> pools = new(StringComparer.OrdinalIgnoreCase);
        foreach (DeployRow row in rows.Where(r => r.WhyNotInIis is null && r.IsUp == stops).ToList())
        {
            // One that shares a pool with the one before is asked about, stopped and started with it.
            if (row.WhyNotInIis is null && row.Installed is { } installed && (pools.Add(installed.LivePool) || installed.Target.Path == "/") && await AskToggleAsync(row, stops) is { } toggle)
            {
                all.Add(toggle);
            }

            if (IsDisposed || !CanUse)
            {
                return;
            }
        }

        if (all.Count > 0)
        {
            await ToggleAsync(all, stops);
        }
    }

    /// <summary>Chooses where an app goes before anything of it is in IIS. It changes the card only.</summary>
    internal async Task ChoosePlaceAsync(DeployRow row, DeployWish? wish = null)
    {
        if (!await ConnectAsync() || Runs is not { Iis: { } iis } runs)
        {
            return;
        }

        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        if (await runs.Windows.AskPlaceAsync(Question(row, row.Project, picture, isChoice: true, wish)) is { } place && !IsDisposed && CanUse && ElementCore.Find(row.Project.Id) is { } now)
        {
            runs.Choose(now.Id);
            await ApplyAsync(core =>
            {
                core.Put(now with { Target = place.Target, IisFolder = place.Folder is { } wish ? wish.Folder : now.IisFolder });
                if (place.Account is { } account)
                {
                    core.SetAccount(place.Target.Pool, account.Identity, account.UserName);
                }
            });
        }
    }

    /// <summary>
    /// What another Deploy card put into IIS at the place where this app would go, or with its name. It asks IIS nothing.
    /// </summary>
    internal InstalledProject? TwinOf(DeployProject project)
    {
        if (Runs is not { IsConnected: true } runs)
        {
            return null;
        }

        InstalledProject[] others = [.. runs.Installed.Where(i => ElementCore.Find(i.ProjectId) is null)];
        (string site, string path) = project.Target is { } target ? (target.Site, target.Path) : (IisPlaces.NameFrom(project.Name), "/");
        return others.FirstOrDefault(i => IisPlaces.Same(i.Target.Site, site) && IisPlaces.Same(i.Target.Path, path)) ?? others.FirstOrDefault(i => IisPlaces.Same(i.Name, project.Name));
    }

    internal string AddressOf(DeployTarget target) =>
        IisPlaces.AddressOf(Runs?.Picture?.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, target.Site))?.Bindings ?? [new IisBinding("http", "*", target.Port, target.HostName)], target.Path);

    /// <summary>It becomes the app that another card put into IIS. Nothing in IIS changes, and undo takes it back.</summary>
    internal async Task TakeOverAsync(DeployRow row)
    {
        if (Runs is not { } runs || row.Twin is not { } twin || ElementCore.Find(row.Project.Id) is not { } project)
        {
            return;
        }

        string live = twin.Versions.FirstOrDefault(v => v.Id == twin.LiveVersion) is { } version ? $"the version of {version.PublishedAt.ToLocalTime():d MMM yyyy, HH:mm}" : "a version that is not known";
        string folder = FolderOf(project) is { } to ? $"\n\nThe files in {to.Path} count as those of the app before, so choose another publish folder or name afterwards." : string.Empty;
        if (!await ConfirmAsync($"Use “{twin.Name}” for {row.Name}?",
            $"It is at {AddressOf(twin.Target)}, and {live} is live. From now on {row.Name} on this card is that app: it starts, stops and replaces it. Don't use the other card for it any more, because it would change the same app.\n\nNothing changes in IIS now. The card keeps its own published files, and Ctrl+Z takes it back.{folder}", "Use This One"))
        {
            return;
        }

        Notice = null;
        if (!await runs.CopyVersionsAsync(Id, ElementCore.Data, project, twin.ProjectId))
        {
            Notice = "Its published files could not be copied, so nothing was changed. Try again.";
        }
        else if (!IsDisposed && CanUse && ElementCore.Find(project.Id) is not null)
        {
            if (ElementCore.Find(twin.ProjectId) is { } known)
            {
                Notice = $"This card has it already, as “{known.Name}”.";
                return;
            }

            await (Variables?.KeepForAsync(Id, project.Id, twin.ProjectId) ?? Task.CompletedTask);
            await ApplyAsync(core => core.TakeOver(project.Id, twin));
            await RefreshAsync();
        }
    }

    /// <summary>Asks for the application pool of what is at a place of IIS, and puts it there. No files are copied.</summary>
    /// <param name="run">Runs the change in a way of its own and says whether it went well; null for <see cref="ActAsync"/>.</param>
    internal async Task ChangePoolAsync(string name, string site, string path, string now, Func<DeployReach, Func<CancellationToken, Task>, Task<bool>>? run = null)
    {
        const string New = "+new"; // a pool's name has no plus

        if (Runs is not { Iis: { } iis } runs || Dialogs is not { } dialogs)
        {
            return;
        }

        Notice = null;
        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        string? selected = picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, now))?.Name;
        if (await dialogs.PickAsync("Application pool", $"{name} runs in the one you choose. Its files stay as they are.",
            [.. picture.Pools.Select(p => new DialogChoice(p.Name, p.Name, DeployFormViewModel.AccountText(p))), new DialogChoice(New, "New pool…")], selectedKey: selected) is not { } choice || IsDisposed || !CanUse)
        {
            return;
        }

        if (choice.Key != New)
        {
            await PutInPoolAsync(site, path, now, choice.Key, run: run);
        }
        else if (await AskNewPoolAsync() is { Account: { } account } form)
        {
            await PutInPoolAsync(site, path, now, form.Name, account, run);
        }
    }

    /// <summary>The window for a new application pool; null when the user said no.</summary>
    private async Task<DeployForm?> AskNewPoolAsync()
    {
        if (Runs is not { Iis: { } iis } runs)
        {
            return null;
        }

        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        DeployForm? form = await runs.Windows.AskFormAsync(WithLoginCheck(new DeployFormViewModel(DeployFormKind.Pool, picture)));
        return IsDisposed || !CanUse ? null : form;
    }

    /// <param name="account">Of a pool that is made first; null when it is there.</param>
    private async Task PutInPoolAsync(string site, string path, string now, string pool, IisAccount? account = null, Func<DeployReach, Func<CancellationToken, Task>, Task<bool>>? run = null)
    {
        if (Runs is not { Iis: { } iis } runs || IisPlaces.Same(pool, now))
        {
            return;
        }

        run ??= (reach, change) => ActAsync(reach, () => change(CancellationToken.None));
        bool isDone = await run(new DeployReach([site], [now, pool], []), async ct =>
        {
            if (account is not null)
            {
                await iis.CreatePoolAsync(pool, account, ct).ConfigureAwait(false);
            }

            try
            {
                await iis.SetPoolOfAsync(site, path, pool, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (account is not null && ex is (DeployException or OperationCanceledException))
            {
                await iis.DeletePoolAsync(pool, CancellationToken.None).ConfigureAwait(false); // nothing needs it
                throw;
            }
        });

        // The card remembers it for the next deploy and for an export.
        if (isDone && !IsDisposed && CanUse && runs.Installed.FirstOrDefault(i => IisPlaces.Same(i.Target.Site, site) && IisPlaces.Same(i.Target.Path, path)) is { } installed && ElementCore.Find(installed.ProjectId) is { } project)
        {
            await ApplyAsync(core =>
            {
                core.Put(project with { Target = installed.Target });
                if (runs.Picture?.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, installed.Target.Pool)) is { } used)
                {
                    core.SetAccount(used.Name, used.Identity, used.UserName);
                }
            });
        }
    }

    /// <summary>Changes whom a pool runs as.</summary>
    internal async Task ChangeAccountAsync(string name)
    {
        if (Runs is not { Iis: { } iis } runs)
        {
            return;
        }

        Notice = null;
        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        if (picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, name)) is not { } pool)
        {
            Notice = $"The application pool “{name}” is not in IIS any more.";
        }
        else if (await MayTouchPoolAsync(pool.Name, pool, "Change the account of")
            && await runs.Windows.AskFormAsync(WithLoginCheck(new DeployFormViewModel(DeployFormKind.Account, picture, pool: pool))) is { Account: { } account } && !IsDisposed && CanUse)
        {
            await ApplyAsync(core => core.SetAccount(pool.Name, account.Identity, account.UserName));
            await ActAsync(DeployReach.OfPool(pool.Name), () => iis.SetPoolAccountAsync(pool.Name, account));
        }
    }
}
