using System.Collections.Concurrent;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The update of several apps: shows what it would do, and does it. A deploy follows as soon as its own publish is done.</summary>
public sealed partial class DeployElementViewModel
{
    /// <summary>The helper takes a limited number of questions at the same time.</summary>
    private const int MostDeploys = 8;

    private readonly SemaphoreSlim _deploying = new(MostDeploys, MostDeploys);

    /// <summary>The deploys that began and are not over, also of another update.</summary>
    private readonly List<GoingDeploy> _goingDeploys = [];

    private sealed record GoingDeploy(DeployRow Row, DeployPlace Place, Task<bool> Done);

    private DeployUpdate? _update;

    /// <summary>What the card is about to do; it stands in place of the apps until it is answered.</summary>
    public DeployUpdate? Update
    {
        get => _update;
        private set
        {
            if (SetProperty(ref _update, value))
            {
                NotifyParts();
            }
        }
    }

    public bool ShowsUpdate => Update is not null && !ShowsIis && !ShowsLog;

    internal bool HasIis => Runs?.Iis is not null && !NeedsIis;

    /// <summary>Shows what would be done with these apps.</summary>
    public async Task AskAsync(IReadOnlyList<DeployRow> rows, DeployUpdateStart start = DeployUpdateStart.Waiting)
    {
        DeployRow[] can = [.. rows.Where(r => r.WhyNotDeploy is null && (start != DeployUpdateStart.Deploys || r.Newest is not null))];
        if (can.Length == 0 || !CanUse)
        {
            return;
        }

        if (HasIis && !IsConnected && !can.Any(r => r.HasSource))
        {
            await ConnectAsync(); // there is only IIS to go to, and what it has says what waits
        }

        ShowPart(null);
        DeployUpdate update = Update = new DeployUpdate(this, can, start);
        await update.LookAsync(ChangedFilesAsync);
    }

    internal void CloseUpdate(DeployUpdate update)
    {
        if (Update == update)
        {
            Update = null;
        }
    }

    /// <summary>Asks what is not known yet, all of it before anything starts, and then publishes and deploys what is ticked.</summary>
    internal async Task UpdateAsync(DeployUpdate update)
    {
        DeployRow[] publishes = [.. update.Items.Where(i => i.Publishes).Select(i => i.Row)];
        DeployUpdateItem[] deploys = [.. update.Items.Where(i => i.Deploys)];
        List<(DeployRow Row, DeployPlace Place)> placed = [];
        IReadOnlyList<IisSite> sites = [];
        if (deploys.Length > 0)
        {
            if (!await ConnectAsync() || !deploys.All(i => IsReady(i.Row.Project)) || !await MayLoseAsync(deploys) || Runs?.Iis is not { } iis)
            {
                return;
            }

            IisPicture picture = await Task.Run(() => iis.ReadAsync());
            sites = picture.Sites;
            foreach (DeployUpdateItem item in deploys)
            {
                // A place that the card knows needs no window, unless a password belongs to it or something else is there on this computer.
                DeployPlace? place = item.Row.Installed is null ? KnownPlace(item.Row, item.Row.Project, picture) ?? await AskPlaceAsync(item.Row, false, picture) : new DeployPlace(item.Row.Installed.Target, null);
                if (place is null)
                {
                    return;
                }

                if (place.Account is { } account)
                {
                    // The next app can share the pool that this one is going to make.
                    picture = picture with { Pools = [.. picture.Pools, new IisPool(place.Target.Pool, IisRunState.Stopped, account.Identity, account.UserName, [], Ours: true)] };
                }

                placed.Add((item.Row, place));
            }
        }

        CloseUpdate(update);
        Dictionary<DeployRow, DeployRun?> before = publishes.ToDictionary(r => r, r => r.Run);
        Task publishing = PublishAllAsync(publishes);
        ConcurrentQueue<string> left = [];
        await Task.WhenAll([publishing, .. placed.Select(p => DeployAfterAsync(p.Row, before.TryGetValue(p.Row, out DeployRun? run) ? PublishedAsync(p.Row, run, publishing) : null, p.Place, sites, left))]);
        if (!left.IsEmpty && !IsDisposed)
        {
            Notice = string.Join(' ', left); // at the end: the others clear it when they begin
        }
    }

    /// <summary>The sheet names what is lost. What no backup keeps is asked once more.</summary>
    private async Task<bool> MayLoseAsync(IReadOnlyList<DeployUpdateItem> deploys)
    {
        await Task.WhenAll(deploys.Where(i => i.IsAgain && i.Changed is null).Select(async i => i.Changed = await ChangedFilesAsync(i.Row.Project.Id)));
        string[] lost = [.. deploys.Where(i => i.Lost.Length > 0).Select(i => $"{i.Name}: {i.Lost}")];
        return lost.Length == 0 || await ConfirmAsync($"Deploy {(deploys.Count(i => i.Lost.Length > 0) == 1 ? deploys.First(i => i.Lost.Length > 0).Name : $"{lost.Length} apps")} again?",
            $"{string.Join("\n\n", lost)}\n\nIIS has {(lost.Length == 1 ? "this version" : "these versions")} already, so no backup is made of these files.", "Deploy again", DialogTone.Danger);
    }

    /// <summary>Waits for the publish that starts now, also when it has to wait for another one first.</summary>
    /// <param name="before">The run that the app had before.</param>
    /// <param name="all">All publishes of this update; it ends when one never starts.</param>
    private async Task<bool> PublishedAsync(DeployRow row, DeployRun? before, Task all)
    {
        if (Runs is not { } runs)
        {
            return false;
        }

        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Changed += Look;
        try
        {
            Look(null);
            await Task.WhenAny(over.Task, all);
        }
        finally
        {
            runs.Changed -= Look;
        }

        return Now() is { IsOver: true, Error: null, Stop.IsCancellationRequested: false };

        DeployRun? Now() => runs.Find(row.Project.Id) is { } run && run != before ? run : null;

        void Look(Guid? project)
        {
            if (Now() is { IsOver: true })
            {
                over.TrySetResult();
            }
        }
    }

    /// <summary>While an app is being published: its deploy follows by itself, or no more. The place is asked now, so nobody has to wait for the build.</summary>
    internal async Task FollowAsync(DeployRow row)
    {
        if (row.Then is not null)
        {
            row.Then = null;
            NotifyRows();
        }
        else if (row.Run is { IsOver: false } run && await ConnectAsync() && IsReady(row.Project) && await AskPlaceAsync(row, always: false) is { } place)
        {
            var never = new TaskCompletionSource();
            IReadOnlyList<IisSite> sites = Runs?.Picture?.Sites ?? [];
            _ = Guard("Deploy", () => DeployAfterAsync(row, PublishedAsync(row, null, never.Task), place, sites, []));
        }
    }

    /// <summary>
    /// Puts the app on IIS as soon as its publish went well, whatever becomes of the others, unless the user leaves the deploy out meanwhile.
    /// It waits only for one before it that makes the pool or the website that it is going to use too.
    /// </summary>
    /// <param name="publish">Null when the version is there already.</param>
    /// <param name="sites">The websites that IIS has.</param>
    /// <param name="left">Gets what was not deployed because of another app.</param>
    private async Task<bool> DeployAfterAsync(DeployRow row, Task<bool>? publish, DeployPlace place, IReadOnlyList<IisSite> sites, ConcurrentQueue<string> left)
    {
        bool isNewSite = sites.All(s => !IisPlaces.Same(s.Name, place.Target.Site));
        GoingDeploy going;
        var begins = new TaskCompletionSource();
        lock (_goingDeploys)
        {
            GoingDeploy[] before = [.. _goingDeploys.Where(g => g.Row != row && ((g.Place.Account is not null && IisPlaces.Same(g.Place.Target.Pool, place.Target.Pool)) || (isNewSite && IisPlaces.Same(g.Place.Target.Site, place.Target.Site))))];
            _goingDeploys.Add(going = new GoingDeploy(row, place, GoAsync(before)));
        }

        begins.SetResult();
        try
        {
            return await going.Done;
        }
        finally
        {
            lock (_goingDeploys)
            {
                _goingDeploys.Remove(going);
            }
        }

        async Task<bool> GoAsync(GoingDeploy[] before)
        {
            await begins.Task;
            row.Then = place;
            NotifyRows();
            bool isDone = false;
            if ((publish is null || await publish) && await AreDoneAsync(before))
            {
                await _deploying.WaitAsync();
                try
                {
                    if (ReferenceEquals(row.Then, place) && !IsDisposed && ElementCore.Find(row.Project.Id) is { } project && NewestOf(project) is { } newest)
                    {
                        row.Then = null;
                        isDone = await PutAsync(project, newest, place);
                    }
                }
                finally
                {
                    _deploying.Release();
                }
            }

            if (ReferenceEquals(row.Then, place))
            {
                row.Then = null;
            }

            if (!IsDisposed)
            {
                NotifyRows();
            }

            return isDone;
        }

        async Task<bool> AreDoneAsync(GoingDeploy[] before)
        {
            foreach (GoingDeploy other in before)
            {
                if (!await other.Done)
                {
                    left.Enqueue($"{row.Name} was not deployed: {other.Row.Name} did not get into IIS, and both use {place.Target.Site} in the pool {place.Target.Pool}.");
                    return false;
                }
            }

            return true;
        }
    }
}
