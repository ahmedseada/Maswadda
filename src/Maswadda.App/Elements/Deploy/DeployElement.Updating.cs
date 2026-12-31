using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The update of several apps: shows what it would do, and does it. A deploy follows as soon as its own publish is done.</summary>
public sealed partial class DeployElementViewModel
{
    /// <summary>IIS takes one deploy at a time from this card, so that two apps never make the same pool or website together.</summary>
    private readonly SemaphoreSlim _deploying = new(1, 1);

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
        if (deploys.Length > 0)
        {
            if (!await ConnectAsync() || !deploys.All(i => IsReady(i.Row.Project)) || !await MayLoseAsync(deploys) || Runs?.Iis is not { } iis)
            {
                return;
            }

            IisPicture picture = await Task.Run(() => iis.ReadAsync());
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
        await Task.WhenAll([publishing, .. placed.Select(p => DeployAfterAsync(p.Row, before.TryGetValue(p.Row, out DeployRun? run) ? PublishedAsync(p.Row, run, publishing) : null, p.Place))]);
    }

    /// <summary>The sheet names what is lost. What no backup keeps is asked once more.</summary>
    private async Task<bool> MayLoseAsync(IReadOnlyList<DeployUpdateItem> deploys)
    {
        await Task.WhenAll(deploys.Where(i => i.IsAgain && i.Changed is null).Select(async i => i.Changed = await ChangedFilesAsync(i.Row.Project.Id)));
        string[] lost = [.. deploys.Where(i => i.Lost.Length > 0).Select(i => $"{i.Name}: {i.Lost}")];
        return lost.Length == 0 || await ConfirmAsync($"Deploy {(deploys.Count(i => i.Lost.Length > 0) == 1 ? deploys.First(i => i.Lost.Length > 0).Name : $"{lost.Length} apps")} again?",
            $"{string.Join("\n\n", lost)}\n\nIIS has {(lost.Length == 1 ? "this version" : "these versions")} already, so no backup is made of these files.", "Deploy again", DialogTone.Danger);
    }

    /// <summary>Waits for the publish that starts now, also when it stands in line first.</summary>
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
            _ = Guard("Deploy", () => DeployAfterAsync(row, PublishedAsync(row, null, never.Task), place));
        }
    }

    /// <summary>Puts the app on IIS when its publish went well, its turn has come and the user did not leave the deploy out meanwhile.</summary>
    /// <param name="publish">Null when the version is there already.</param>
    private async Task<bool> DeployAfterAsync(DeployRow row, Task<bool>? publish, DeployPlace place)
    {
        row.Then = place;
        NotifyRows();
        bool isDone = false;
        if (publish is null || await publish)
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
}
