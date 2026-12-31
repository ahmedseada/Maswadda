using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What concerns the whole card, with the one thing to do about it.</summary>
public sealed record DeployNote(string Text, string Act, string Tip, ICommand Command);

/// <summary>The line of an empty card: it shows what the card does. An exported one publishes nothing, so it begins at Published.</summary>
public sealed record DeployExample(bool HasSource)
{
    public DeployStop SourceStop { get; } = DeployStop.Empty with { Text = "Source" };

    public DeployWay PublishWay { get; } = DeployWay.Empty with { Text = "Publish", State = DeployWayState.Quiet };

    public DeployStop PublishedStop { get; } = DeployStop.Empty with { Text = "Published" };

    public DeployWay DeployWay { get; } = DeployWay.Empty with { Text = "Deploy", State = DeployWayState.Quiet };

    public DeployStop LiveStop { get; } = DeployStop.Empty with { Text = "Live" };
}

/// <summary>The line above the apps: what waits, what goes on, what is chosen, and the menu for all of them.</summary>
public sealed partial class DeployElementViewModel
{
    private readonly HashSet<Guid> _going = [];
    private DeployNote? _note;

    public DeployApps Apps { get; private set; } = null!;

    public DeployExample Example => new(Runs?.Publisher is not null);

    /// <summary>Shows what an update would do. With apps chosen it is about those.</summary>
    public ICommand UpdateCommand { get; private set; } = null!;

    public ICommand StartChosenCommand { get; private set; } = null!;

    public ICommand StopChosenCommand { get; private set; } = null!;

    public ICommand RestartChosenCommand { get; private set; } = null!;

    public ICommand ChooseNoneCommand { get; private set; } = null!;

    private DeployRow[] Waiting => [.. Rows.Where(r => r.Waits)];

    /// <summary>Something waits and nothing is being done about it.</summary>
    public bool HasUpdates => _going.Count == 0 && Rows.Any(r => r.Waits);

    /// <summary>"Update 4", "Updating 3 of 4" or "Everything is up to date". The last one only when that is known of every app.</summary>
    public string UpdateText => _going.Count == 1 ? $"Updating {Going[0].Name}"
        : _going.Count > 1 ? $"Updating {_going.Count - Going.Count(IsStillWaiting)} of {_going.Count}"
        : Waiting.Length is > 0 and var count ? $"{(HasSources ? "Update" : "Deploy")} {count}"
        : Rows.Count > 0 && Rows.All(r => r.IsUpToDate) ? Rows.Any(r => r.Rank == DeployRank.Failed) ? "Nothing to update" : "Everything is up to date"
        : HasSources ? "Publish or deploy…" : "Deploy…";

    public string UpdateTip => _going.Count > 0 ? string.Join(", ", new[]
        {
            Part(Going.Count(r => !IsGoing(r) && r.Rank != DeployRank.Failed && !HasFailed(r)), "done"), Part(Going.Count(r => IsGoing(r) && !IsStillWaiting(r)), "running"), Part(Going.Count(IsStillWaiting), "waiting"), Part(Going.Count(r => !IsGoing(r) && HasFailed(r)), "failed")
        }.OfType<string>())
        : Waiting is { Length: > 0 } waiting ? $"{string.Join(", ", waiting.Take(6).Select(r => r.Name))}{(waiting.Length > 6 ? "…" : string.Empty)}\nShows what it would do, and then does it"
        : AskAllText;

    /// <summary>"3 selected"; null when none is.</summary>
    public string? ChosenText => Apps.Chosen.Count is > 0 and var count ? $"{count} selected" : null;

    /// <summary>One line at a time: what is in the way first.</summary>
    public DeployNote? Note
    {
        get
        {
            DeployNote? now = ShowsIis || Rows.Count == 0 ? null
                : NeedsIis ? new DeployNote("IIS is not on this computer.", "How to install it", "Opens Microsoft's page. Nothing is installed by the card.", OpenIisPageCommand)
                : ShowsConnect ? new DeployNote("Connect to IIS to see what runs.", "Connect", "Windows asks for an administrator, because IIS does", ConnectCommand)
                : NeedsBundle ? new DeployNote("The .NET Hosting Bundle is missing. ASP.NET Core apps need it on IIS.", "Get it", "Opens Microsoft's page", OpenBundlePageCommand)
                : null;
            return _note = now == _note ? _note : now;
        }
    }

    /// <summary>What is for all apps, and seldom.</summary>
    public IReadOnlyList<ActionDescriptor> MoreChoices
    {
        get
        {
            var menu = new ActionList();
            if (Rows.Count > 0)
            {
                AddUpdateActions(menu, ActionPlacement.None);
            }

            return AddCardActions(menu, ActionPlacement.None).Build();
        }
    }

    public IReadOnlyList<ActionDescriptor> ChosenPoolChoices => PoolChoices([.. Apps.Chosen]);

    /// <summary>What can be done with several chosen apps beside the buttons of the line.</summary>
    public IReadOnlyList<ActionDescriptor> ChosenChoices
    {
        get
        {
            DeployRow[] rows = [.. Apps.Chosen];
            return new ActionList()
                .Add(new ActionDescriptor("deploy.clear", "Clear Published") { Group = ActionGroups.Danger, IsDestructive = true, IsEnabled = WhyNotClear(rows) is null, ToolTip = WhyNotClear(rows) ?? "Their published files, from one of three places", LazyChildren = () => ChoicesToClear(rows) })
                .Add(new ActionDescriptor("deploy.remove", "Remove from This Card…", Act(() => RemoveAsync(rows), "Remove")) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash", ToolTip = "IIS is not touched" }).Build();
        }
    }

    private void MakeAppCommands()
    {
        Apps = new DeployApps(this);
        UpdateCommand = new AsyncRelayCommand(() => AskAsync(Apps.Chosen is { Count: > 0 } chosen ? chosen : Rows), () => CanUse && Rows.Any(r => r.WhyNotDeploy is null), ex => Report("Update", ex));
        StartChosenCommand = new AsyncRelayCommand(() => ToggleAllAsync([.. Apps.Chosen], stops: false), () => CanUse && Apps.Chosen.Any(r => r.WhyNotInIis is null && !r.IsUp), ex => Report("Start", ex));
        StopChosenCommand = new AsyncRelayCommand(() => ToggleAllAsync([.. Apps.Chosen], stops: true), () => CanUse && Apps.Chosen.Any(r => r.WhyNotInIis is null && r.IsUp), ex => Report("Stop", ex));
        RestartChosenCommand = new AsyncRelayCommand(RestartChosenAsync, () => CanUse && Apps.Chosen.Any(r => r.WhyNotInIis is null), ex => Report("Restart", ex));
        ChooseNoneCommand = new RelayCommand(() => Apps.ChooseNone());
    }

    /// <summary>Which apps are chosen changed.</summary>
    internal void NotifyChosen()
    {
        Notify(nameof(ChosenText), nameof(ChosenPoolChoices), nameof(ChosenChoices));
        RaiseCanExecute(StartChosenCommand, StopChosenCommand, RestartChosenCommand, UpdateCommand);
    }

    /// <summary>After something changed that only the card knows.</summary>
    internal void Redraw(DeployRow row)
    {
        row.Update(row.Project, Runs);
        NotifyRows();
    }

    /// <summary>The top line and the order of the apps follow what the apps say now.</summary>
    private void NotifyApps()
    {
        if (!Rows.Any(IsGoing))
        {
            _going.Clear();
        }

        _going.IntersectWith(Rows.Select(r => r.Project.Id));
        _going.UnionWith(Rows.Where(IsGoing).Select(r => r.Project.Id));
        int waiting = Rows.Count(r => r.Waits);
        foreach (DeployRow row in Rows)
        {
            row.IsOnly = waiting == 1 && row.Waits;
        }

        Apps.Arrange();
        Map?.Update();
        Notify(nameof(HasUpdates), nameof(UpdateText), nameof(UpdateTip), nameof(MoreChoices), nameof(Note));
        NotifyChosen();
    }

    private DeployRow[] Going => [.. Rows.Where(r => _going.Contains(r.Project.Id))];

    /// <summary>It is worked on, or it stands in line. Clearing its files is no update.</summary>
    private static bool IsGoing(DeployRow row) => (row.IsBusy && !row.Run!.IsClearing) || row.Then is not null;

    private static bool IsStillWaiting(DeployRow row) => IsGoing(row) && (!row.IsBusy || row.Run!.IsWaiting);

    private static bool HasFailed(DeployRow row) => row.Run is { IsOver: true, Error: not null };

    private static string? Part(int count, string what) => count == 0 ? null : $"{count} {what}";

    private async Task RestartChosenAsync()
    {
        HashSet<string> done = new(StringComparer.OrdinalIgnoreCase); // what shares a pool restarts with it
        foreach (DeployRow row in Apps.Chosen.Where(r => r.WhyNotInIis is null).ToList())
        {
            if (IsDisposed || !CanUse)
            {
                return;
            }

            if (row.Installed is { } there && done.Add(there.LivePool))
            {
                await RestartAsync(row);
            }
        }
    }

    // ---------------------------------------------------------------- the pools to choose from

    internal string AccountOf(string pool) => Runs?.Picture?.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, pool)) is { } there ? DeployFormViewModel.AccountText(there)
        : ElementCore.AccountOf(pool) is { } known ? known.Identity == IisIdentity.ServiceAccount ? known.UserName : DeployIdentityChoice.LabelOf(known.Identity)
        : "Not known";

    internal IReadOnlyList<ActionDescriptor> PoolChoices(params DeployRow[] rows)
    {
        DeployRow[] there = [.. rows.Where(r => r.WhyNotInIis is null)];
        if (there.Length == 0)
        {
            return [new ActionDescriptor("deploy.pool.none", rows.FirstOrDefault()?.WhyNotInIis ?? "Nothing is chosen") { IsEnabled = false }];
        }

        string? now = there.Select(r => r.PoolName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is [var one] ? one : null;
        return
        [
            .. (Runs?.Picture?.Pools ?? []).Select((p, i) => new ActionDescriptor($"deploy.pool.{p.Name}", p.Name, Act(() => PutInPoolAsync(there, p.Name), "Application Pool"))
            {
                Group = ActionGroups.Open, Order = i, IsChecked = now is not null && IisPlaces.Same(p.Name, now), ToolTip = $"{DeployFormViewModel.AccountText(p)}, {(p.Uses.Count == 0 ? "nothing is in it" : p.Uses.Count == 1 ? "1 app is in it" : $"{p.Uses.Count} apps are in it")}"
            }),
            new ActionDescriptor("deploy.pool.new", "New Pool…", Act(() => PutInNewPoolAsync(there), "Application Pool")) { Group = ActionGroups.Edit, IconKey = "IconPlus" }
        ];
    }

    private async Task PutInPoolAsync(IReadOnlyList<DeployRow> rows, string pool)
    {
        Notice = null;
        foreach (DeployRow row in rows)
        {
            if (!IsDisposed && CanUse && row.WhyNotInIis is null && row.Installed is { } there)
            {
                await PutInPoolAsync(there.Target.Site, there.Target.Path, there.LivePool, pool);
            }
        }
    }

    private async Task PutInNewPoolAsync(IReadOnlyList<DeployRow> rows)
    {
        if (rows[0] is { Installed: { } first } && await AskNewPoolAsync() is { Account: { } account } form)
        {
            await PutInPoolAsync(first.Target.Site, first.Target.Path, first.LivePool, form.Name, account);
            await PutInPoolAsync([.. rows.Skip(1)], form.Name);
        }
    }

    // ---------------------------------------------------------------- the last working version

    internal async Task RestoreAsync(DeployRow row)
    {
        if (row.BackupVersion is not { } backup || Runs is not { Iis: { } iis } runs)
        {
            return;
        }

        string date = row.DateOf(backup);
        string? pool = row.Installed?.LivePool;
        await runs.RunAsync(row.Project.Id, DeployState.Deploying, async (run, ct) =>
        {
            ((IProgress<string>)runs.ReportTo(row.Project.Id, run)).Report($"Restoring the version of {date}…");
            runs.Keep(row.Project.Id, await iis.SwitchAsync(row.Project.Id, backup.Id, ct).ConfigureAwait(false));
        });
        await LookAfterAsync(DeployReach.OfProject(row.Project.Id, pool, row.Installed?.PoolOf(backup.Id)));
    }

    internal async Task DeleteBackupAsync(DeployRow row)
    {
        if (row.BackupVersion is { } backup && Runs?.Iis is { } iis
            && await ConfirmAsync($"Delete the backup of {row.Name}?", $"It is the version of {row.DateOf(backup)}, the only one to go back to. What is live now goes on. This can't be undone.", "Delete", DialogTone.Danger))
        {
            await ActAsync(DeployReach.OfProject(row.Project.Id), () => iis.DeleteVersionAsync(row.Project.Id, backup.Id));
        }
    }
}
