using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>One publish or deploy of a project, while it goes on and until the next one. Read on any thread.</summary>
public sealed class DeployRun
{
    private const int MaxLines = 5_000;

    private readonly Lock _gate = new();
    private readonly List<DeployLogLine> _lines = [];

    internal DeployRun(DeployState state, bool isClearing = false) => (State, IsClearing) = (state, isClearing);

    /// <summary><see cref="DeployState.Publishing"/> or <see cref="DeployState.Deploying"/>.</summary>
    public DeployState State { get; }

    /// <summary>It deletes what was published, and makes nothing.</summary>
    public bool IsClearing { get; }

    /// <summary>What the user has to know also when all went well: IIS does not say it again.</summary>
    public string? Warnings { get; private set; }

    /// <summary>What it does now.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>Others are published before it.</summary>
    public bool IsWaiting { get; internal set; }

    public bool IsOver { get; internal set; }

    /// <summary>Why it failed, for the user; null while it goes on and when all went well.</summary>
    public string? Error { get; internal set; }

    internal CancellationTokenSource Stop { get; } = new();

    /// <summary>Something beside the work itself went wrong, so it is no failure of it.</summary>
    internal void Warn(string text)
    {
        lock (_gate)
        {
            Warnings = Warnings is null ? text : $"{Warnings}\n{text}";
            _lines.Add(new DeployLogLine(DateTimeOffset.Now, DeployLogSource.Project, true, text));
        }
    }

    public IReadOnlyList<DeployLogLine> Lines()
    {
        lock (_gate)
        {
            return [.. _lines];
        }
    }

    internal void Add(string text)
    {
        lock (_gate)
        {
            Text = text.Trim();
            if (Text.StartsWith("Warning:", StringComparison.Ordinal) || Text.StartsWith("It is still at its old place", StringComparison.Ordinal))
            {
                Warnings = Warnings is null ? Text : $"{Warnings}\n{Text}";
            }

            _lines.Add(new DeployLogLine(DateTimeOffset.Now, DeployLogSource.Project, false, text));
            if (_lines.Count > MaxLines)
            {
                _lines.RemoveRange(0, MaxLines / 10);
            }
        }
    }
}

/// <summary>What a change in IIS reaches: the projects in these websites and pools, and these projects.</summary>
internal sealed record DeployReach(IReadOnlyList<string> Sites, IReadOnlyList<string> Pools, IReadOnlyList<Guid> Projects)
{
    public static DeployReach OfSite(string site) => new([site], [], []);

    public static DeployReach OfPool(params string[] pools) => new([], pools, []);

    /// <summary>A project, and what shares its pool: that begins anew with it.</summary>
    public static DeployReach OfProject(Guid project, params string?[] pools) => new([], [.. pools.OfType<string>()], [project]);

    public bool HasSite(string site) => Sites.Any(s => IisPlaces.Same(s, site));

    public bool HasPool(string pool) => Pools.Any(p => IisPlaces.Same(p, pool));

    public bool Has(InstalledProject project) => Projects.Contains(project.ProjectId) || HasSite(project.Target.Site) || HasPool(project.LivePool);
}

/// <summary>What the user wants done with a project.</summary>
public enum DeployAct
{
    Publish,
    Deploy,
    PublishAndDeploy
}

/// <summary>What the user last chose in the question of a Deploy card.</summary>
public sealed record DeployHabit(DeployAct Act);

/// <summary>
/// What the Deploy cards of the app share: the way to IIS, what it last said, the publishing and deploying that goes on while another pad
/// is open, and the published files. Nothing here says that something runs: that is asked from IIS each time.
/// </summary>
public sealed class DeployRuns : IDisposable
{
    /// <summary>An id of the right form, to learn where the folders are.</summary>
    private const string AnyVersion = "20000101-000000-000";

    /// <summary>The start of a folder's name while a copied card gets its files.</summary>
    private const string Copying = ".copy-";

    /// <summary>The setting with what the user last chose in the question.</summary>
    private const string LastActKey = "deploy-last-act";

    /// <summary>How often the projects themselves are asked while nothing changes in IIS.</summary>
    private static readonly TimeSpan AskEvery = TimeSpan.FromMinutes(1);

    private readonly ICanvasItemRepository _items;
    private readonly ICardGraphRewriter _rewriter;
    private readonly ICanvasChangeHistory _history;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<DeployRuns> _logger;
    private readonly ConcurrentDictionary<Guid, DeployRun> _runs = new();
    private readonly ConcurrentDictionary<Guid, DeployStatus> _statuses = new();
    private readonly ConcurrentDictionary<Guid, Task> _copies = new();
    private readonly ConcurrentDictionary<(Guid Card, Guid Project, string Version), bool> _there = new();
    private readonly ConcurrentDictionary<Guid, long> _asked = new();
    private readonly Lock _looking = new();
    private readonly Lock _lineGate = new();
    private Task _line = Task.CompletedTask;
    private readonly Dictionary<Guid, long> _lookOf = [];
    private readonly List<DeployReach> _changing = [];
    private long _looks;
    private long _lookOfPicture;
    private long _changedAt;
    private readonly List<DeployElementViewModel> _open = [];
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly DateTime _started = DateTime.UtcNow;
    private int _askedByItself;
    private readonly IUiStateStore? _state;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _putting = new();
    private readonly ConcurrentDictionary<Guid, bool> _chosen = new();
    private DeployAct? _lastAct;

    public DeployRuns(ICanvasItemRepository items, ICardGraphRewriter rewriter, ICanvasChangeHistory history, IDateTimeProvider clock, ILogger<DeployRuns> logger,
        IIisManager? iis = null, IDeployFiles? files = null, IDeployPublisher? publisher = null, IDeployWindows? windows = null, bool connectsByItself = false, IPublishFolder? folder = null, IUiStateStore? state = null)
    {
        (Folder, _state) = (folder, state);
        (_items, _rewriter, _history, _clock, _logger) = (items, rewriter, history, clock, logger);
        (Iis, Files, Publisher, Windows) = (iis, files, publisher, windows ?? new DeployWindows());
        ConnectsByItself = connectsByItself;
        history.Changed += OnHistoryChanged;
    }

    /// <summary>Something of a project changed, or with null of IIS itself. Raised on any thread.</summary>
    public event Action<Guid?>? Changed;

    /// <summary>Null when this Maswadda has no helper for IIS.</summary>
    public IIisManager? Iis { get; }

    public IDeployFiles? Files { get; }

    public IDeployPublisher? Publisher { get; }

    public IDeployWindows Windows { get; }

    /// <summary>Writes the copies into the publish folders; null when this Maswadda has no part for it.</summary>
    public IPublishFolder? Folder { get; }

    /// <summary>An exported app that runs as administrator: Windows asked at its start, so nothing is asked again.</summary>
    public bool ConnectsByItself { get; }

    /// <summary>Null until it was looked at.</summary>
    public IisReadiness? Readiness { get; private set; }

    public bool IsConnected => Readiness?.Connected == true;

    /// <summary>The websites and pools as IIS last said; null when it is not connected.</summary>
    public IisPicture? Picture { get; private set; }

    /// <summary>When IIS itself was last asked; null when it never was.</summary>
    public DateTimeOffset? LookedAt { get; private set; }

    public DeployIisLogins Logins { get; } = new();

    /// <summary>What this computer's IIS holds of Deploy cards.</summary>
    public IReadOnlyList<InstalledProject> Installed { get; private set; } = [];

    public DeployRun? Find(Guid project) => _runs.GetValueOrDefault(project);

    /// <summary>What IIS last said; null when it was not asked or is not connected.</summary>
    public DeployStatus? StatusOf(Guid project) => IsConnected ? _statuses.GetValueOrDefault(project) : null;

    public InstalledProject? InstalledOf(Guid project) => IsConnected ? Installed.FirstOrDefault(i => i.ProjectId == project) : null;

    // ---------------------------------------------------------------- IIS

    /// <summary>Only after a click of the user: Windows may ask for an administrator.</summary>
    /// <exception cref="DeployException">The user said no, or it did not work.</exception>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        IIisManager iis = Iis ?? throw new DeployException("This Maswadda has no part that manages IIS.");
        await Task.Run(() => iis.ConnectAsync(ct), ct).ConfigureAwait(false);
        await LookAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Looks at IIS alone, and asks the projects only when something changed there or a minute is over: a question is a visit to the
    /// project's first page, which fills its log and keeps it awake.
    /// </summary>
    public async Task WatchAsync(IReadOnlyCollection<Guid> projects, CancellationToken ct = default)
    {
        string before = KeyOf(Picture);
        if (IsConnected && Iis is { } iis && projects.All(p => _asked.TryGetValue(p, out long at) && Stopwatch.GetElapsedTime(at) < AskEvery))
        {
            try
            {
                IisPicture now = await Task.Run(() => iis.ReadAsync(ct), ct).ConfigureAwait(false);
                if (KeyOf(now) == before)
                {
                    LookedAt = _clock.UtcNow;
                    return;
                }
            }
            catch (DeployException)
            {
                // The full look says whether the helper is gone.
            }
        }

        await RefreshAsync(projects, ct).ConfigureAwait(false);

        static string KeyOf(IisPicture? picture) => JsonSerializer.Serialize(picture);
    }

    /// <summary>Asks IIS and the projects how they are. Without a connection it only looks what is installed, which needs no administrator.</summary>
    public async Task RefreshAsync(IReadOnlyCollection<Guid> projects, CancellationToken ct = default)
    {
        if (Iis is not { } iis)
        {
            return;
        }

        if (!IsConnected)
        {
            await LookAsync(ct).ConfigureAwait(false);
            if (!IsConnected && ConnectsByItself && Readiness is { Installed: true } && Interlocked.Exchange(ref _askedByItself, 1) == 0)
            {
                await ConnectAsync(ct).ConfigureAwait(false);
            }
        }

        // An answer from before a change says nothing about now, so then it is asked again.
        while (IsConnected && !await LookOnceAsync(iis, projects, ct).ConfigureAwait(false))
        {
        }
    }

    /// <returns>False when IIS was changed meanwhile.</returns>
    private async Task<bool> LookOnceAsync(IIisManager iis, IReadOnlyCollection<Guid> projects, CancellationToken ct)
    {
        try
        {
            long look = NextLook();
            (IisPicture picture, IReadOnlyList<InstalledProject> installed) = await Task.Run(async () => (await iis.ReadAsync(ct).ConfigureAwait(false), await iis.GetInstalledAsync(ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            lock (_looking)
            {
                if (look < _changedAt)
                {
                    return false;
                }

                if (look > _lookOfPicture)
                {
                    (_lookOfPicture, Picture, Installed, LookedAt) = (look, picture, installed, _clock.UtcNow);
                    TakeVersions(look);
                }
            }

            Changed?.Invoke(null); // a project can take long to answer
            long at = Stopwatch.GetTimestamp();
            IReadOnlyDictionary<Guid, DeployStatus> states = projects.Count == 0 ? new Dictionary<Guid, DeployStatus>() : await Task.Run(() => iis.GetStatusAsync(projects, ct), ct).ConfigureAwait(false);
            lock (_looking)
            {
                if (look < _changedAt)
                {
                    return false;
                }

                foreach (Guid project in projects.Where(p => look >= _lookOf.GetValueOrDefault(p)))
                {
                    _asked[project] = at;
                    Take(project, states.GetValueOrDefault(project) ?? new DeployStatus(DeployState.NotDeployed), look);
                }
            }

            Changed?.Invoke(null);
            return true;
        }
        catch (DeployException)
        {
            await LookAsync(ct).ConfigureAwait(false); // the helper may be gone
            if (IsConnected)
            {
                throw;
            }

            return true;
        }
    }

    /// <summary>A card is closed: nobody asks for these projects any more.</summary>
    public void Forget(IEnumerable<Guid> projects)
    {
        foreach (Guid project in projects.Where(p => Find(p) is not { IsOver: false }))
        {
            _statuses.TryRemove(project, out _);
            DeployStates.Set(project, null);
        }
    }

    /// <summary>What IIS answered to a change of the project. Looks that began before it are not believed any more.</summary>
    internal void Keep(Guid project, DeployStatus status)
    {
        lock (_looking)
        {
            _changedAt = NextLook();
            Take(project, status, _changedAt);
        }
    }

    /// <summary>A change goes on that reaches this, so its state on the screen can be an old one.</summary>
    internal bool IsChanging(Func<DeployReach, bool> isIt)
    {
        lock (_looking)
        {
            return _changing.Any(isIt);
        }
    }

    /// <summary>
    /// Changes something in IIS and ends when the state of all that it reaches is known. Nothing else is waited for: another project can
    /// take long to answer. A second change of the same waits for no answer from before this one.
    /// </summary>
    /// <param name="change">It tells the user what went wrong itself.</param>
    internal async Task ChangeAsync(DeployReach reach, Func<Task> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        HashSet<Guid> projects = [.. reach.Projects];
        lock (_looking)
        {
            _changing.Add(reach);
            projects.UnionWith(Installed.Where(reach.Has).Select(i => i.ProjectId));
        }

        Changed?.Invoke(null);
        try
        {
            try
            {
                await Task.Run(change, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_looking)
                {
                    _changedAt = NextLook();
                }
            }

            await RefreshAsync(projects, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_looking)
            {
                _changing.Remove(reach);
            }

            Changed?.Invoke(null);
        }
    }

    /// <summary>Which version is live is known at once, also when a project takes long to answer or another program deployed it.</summary>
    private void TakeVersions(long look)
    {
        foreach ((Guid project, DeployStatus status) in _statuses.Where(s => look > _lookOf.GetValueOrDefault(s.Key)))
        {
            if (Installed.FirstOrDefault(i => i.ProjectId == project) is not { } installed)
            {
                Take(project, new DeployStatus(DeployState.NotDeployed), look);
            }
            else if (status.LiveVersion is { } live && live != installed.LiveVersion)
            {
                Take(project, status with { LiveVersion = installed.LiveVersion }, look);
            }
        }
    }

    private long NextLook() => Interlocked.Increment(ref _looks);

    private void Take(Guid project, DeployStatus status, long look)
    {
        (_lookOf[project], _statuses[project]) = (look, status);
        if (Find(project) is not { IsOver: false })
        {
            DeployStates.Set(project, status.State);
        }
    }

    private async Task LookAsync(CancellationToken ct)
    {
        if (Iis is not { } iis)
        {
            return;
        }

        IisReadiness now = await Task.Run(() => iis.LookAsync(ct), ct).ConfigureAwait(false);
        bool isNew = now != Readiness;
        Readiness = now;
        if (!now.Connected)
        {
            lock (_looking)
            {
                (_changedAt, Picture, Installed) = (NextLook(), null, []);
            }

            _asked.Clear();
            foreach (Guid project in _statuses.Keys)
            {
                _statuses.TryRemove(project, out _);
                DeployStates.Set(project, null);
            }
        }

        if (isNew)
        {
            Changed?.Invoke(null);
        }
    }

    // ---------------------------------------------------------------- publishing and deploying

    /// <summary>Runs in the background and goes on when the pad is closed. One project does one thing at a time.</summary>
    /// <returns>True when it was done; a failure is in <see cref="DeployRun.Error"/>.</returns>
    public async Task<bool> RunAsync(Guid project, DeployState state, Func<DeployRun, CancellationToken, Task> work, bool isClearing = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        var run = new DeployRun(state, isClearing);
        if (state == DeployState.Deploying && Find(project) is { State: DeployState.Publishing, IsOver: true, Error: null, Warnings: { } warnings })
        {
            run.Warn(warnings); // what the publish before it said is still true
        }

        if (_runs.AddOrUpdate(project, run, (_, old) => old.IsOver ? run : old) != run)
        {
            return false;
        }

        if (!isClearing)
        {
            DeployStates.Set(project, state);
        }

        Changed?.Invoke(project);
        try
        {
            await Task.Run(() => work(run, run.Stop.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
        {
            _runs.TryRemove(new KeyValuePair<Guid, DeployRun>(project, run)); // the user stopped it
        }
        catch (DeployException ex)
        {
            run.Error = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError("Work of a Deploy card failed: {Type}.", ex.GetType().Name); // the message could name an account
            run.Error = ex is IOException or UnauthorizedAccessException ? ex.Message : "It did not work, for a reason that Maswadda does not know.";
        }

        bool isDone = run.Error is null && !run.Stop.IsCancellationRequested;
        run.IsOver = true;
        DeployStates.Set(project, _statuses.TryGetValue(project, out DeployStatus? status) ? status.State : null);
        Changed?.Invoke(project);
        return isDone;
    }

    /// <summary>A place behind every publish that stands in line already, on any card.</summary>
    /// <returns>What ends when its turn comes, and what lets the next one go; call that in any case.</returns>
    internal (Task Before, Action Leave) StandInLine()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lineGate)
        {
            Task before = _line;
            _line = Task.WhenAll(before, done.Task); // one that leaves early lets nobody overtake those before it
            return (before, () => done.TrySetResult());
        }
    }

    internal async Task WaitAsync(Guid project, DeployRun run, Task before, CancellationToken ct)
    {
        if (before.IsCompleted)
        {
            return;
        }

        run.IsWaiting = true;
        Changed?.Invoke(project);
        await before.WaitAsync(ct).ConfigureAwait(false);
        run.IsWaiting = false;
        Changed?.Invoke(project);
    }

    public Progress ReportTo(Guid project, DeployRun run) => new(text =>
    {
        run.Add(text);
        Changed?.Invoke(project);
    });

    public void Cancel(Guid project)
    {
        if (Find(project) is { IsOver: false } run)
        {
            run.Stop.Cancel();
        }
    }

    /// <summary>The user chose the place of a project on this computer, so its next deploy asks nothing that is known.</summary>
    internal void Choose(Guid project) => _chosen[project] = true;

    internal bool IsChosen(Guid project) => _chosen.ContainsKey(project);

    /// <summary>What the user last chose; to publish when nothing was chosen yet.</summary>
    public async Task<DeployAct> LastActAsync()
    {
        _lastAct ??= _state is null ? DeployAct.Publish : (await _state.LoadAsync<DeployHabit>(LastActKey).ConfigureAwait(false))?.Act ?? DeployAct.Publish;
        return _lastAct is { } act && Enum.IsDefined(act) ? act : DeployAct.Publish;
    }

    internal async Task RememberAsync(DeployAct act)
    {
        if (_lastAct != act)
        {
            _lastAct = act;
            await (_state?.SaveAsync(LastActKey, new DeployHabit(act)) ?? Task.CompletedTask).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- the publish folders

    /// <summary>Puts a copy of a version into the publish folder that the project has now.</summary>
    /// <returns>Why it is not there, for the user; null when all is well or it has none.</returns>
    public async Task<string?> PutInFolderAsync(Guid card, Guid project, string version, IProgress<string> steps, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return await OneByOneAsync(project, async () =>
        {
            if (await ReadAsync(card, ct).ConfigureAwait(false) is not { } core || core.Find(project) is not { } found || core.FolderOf(found) is not { } to)
            {
                return null;
            }

            try
            {
                IPublishFolder folder = Folder ?? throw new DeployException("This Maswadda has no part that fills publish folders.");
                DeployVersion? published = found.Versions.FirstOrDefault(v => v.Id == version);
                string from = published is not null && FilesOf(card, project, published) is { } files && Path.Exists(files) ? files : throw new DeployException("Its files are not on this PC any more.");
                using IDisposable held = Files!.Hold(card, project, version);
                steps.Report($"Copying to {to.Path}…");
                if (published.Packed is null)
                {
                    await folder.PutAsync(from, to.Root, to.Name, project, found.Source, steps, ct).ConfigureAwait(false);
                    return null;
                }

                string unpacked = Path.Combine(Up(from, 2)!, $"{Copying}{Guid.NewGuid():N}");
                try
                {
                    using (VersionZip zip = VersionZip.Open(new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read), published))
                    {
                        Directory.CreateDirectory(unpacked);
                        zip.Unpack(unpacked, published.Packed.Hash, ct: ct);
                    }

                    await folder.PutAsync(unpacked, to.Root, to.Name, project, found.Source, steps, ct).ConfigureAwait(false);
                    return null;
                }
                finally
                {
                    if (Directory.Exists(unpacked))
                    {
                        Directory.Delete(unpacked, recursive: true);
                    }
                }
            }
            catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
            {
                return $"The version is on the card, but not in {to.Path}. {ex.Message}";
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Gives the project's publish folder its new name.</summary>
    /// <returns>Why the folder keeps its name, for the user; null when it was renamed or there is none.</returns>
    internal Task<string?> RenameFolderAsync(Guid project, DeployFolder old, string name) => Folder is not { } folder ? Task.FromResult<string?>(null) : Task.Run(() => OneByOneAsync(project, async () =>
    {
        try
        {
            return IisPlaces.Same(old.Name, name) || !Directory.Exists(old.Path) || await folder.RenameAsync(old.Root, old.Name, name, project).ConfigureAwait(false) ? null
                : $"The folder {old.Path} keeps its name, because Maswadda did not fill it. The next publish makes {Path.Combine(old.Root, name)}.";
        }
        catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
        {
            return $"The folder {old.Path} keeps its name. {ex.Message}";
        }
    }, CancellationToken.None));

    private async Task<string?> OneByOneAsync(Guid project, Func<Task<string?>> work, CancellationToken ct)
    {
        SemaphoreSlim gate = _putting.GetOrAdd(project, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    // ---------------------------------------------------------------- the cards

    internal void Open(DeployElementViewModel card)
    {
        lock (_open)
        {
            _open.Add(card);
        }
    }

    internal void Close(DeployElementViewModel card)
    {
        lock (_open)
        {
            _open.Remove(card);
        }
    }

    /// <summary>What the card holds now, or null when it is gone.</summary>
    public async Task<DeployElementCore?> ReadAsync(Guid card, CancellationToken ct = default) =>
        await _items.GetByIdAsync(card, ct).ConfigureAwait(false) is { ItemType: CanvasItemType.Deploy } item ? DeployElementCore.Load(item.TextContent) : null;

    /// <summary>Changes a card as one undo step, also when its pad is not open.</summary>
    /// <returns>False when the card is gone.</returns>
    public async Task<bool> ChangeAsync(Guid card, string description, Action<DeployElementCore> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DeployElementViewModel? open;
            lock (_open)
            {
                open = _open.FirstOrDefault(c => c.Id == card);
            }

            if (open is not null && await open.TakeChangeAsync(change).ConfigureAwait(false))
            {
                return true;
            }

            return await CardWrites.OneByOneAsync(_items, async () =>
            {
                if (await _items.GetByIdAsync(card, ct).ConfigureAwait(false) is not { ItemType: CanvasItemType.Deploy } item)
                {
                    return false;
                }

                DeployElementCore core = DeployElementCore.Load(item.TextContent);
                change(core);
                item.UpdateText(core.Save(), _clock.UtcNow);
                await _rewriter.ApplyAsync(CardGraphEdit.Of(description, [item]), ct).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    // ---------------------------------------------------------------- the published files

    /// <summary>The folder of a version; null when there is no place for one with this id.</summary>
    public string? FolderOf(Guid card, Guid project, string version)
    {
        try
        {
            return Files?.FolderOf(card, project, version);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Its files: the folder of the version, or the zip file of a packed one.</summary>
    public string? FilesOf(Guid card, Guid project, DeployVersion version) => FolderOf(card, project, version.Id) is { } folder ? version.FilesIn(folder) : null;

    /// <summary>The files of the version were looked for and are not there: they were deleted, or the card came without them.</summary>
    public bool IsGone(Guid card, Guid project, string version) => _there.TryGetValue((card, project, version), out bool isThere) && !isThere;

    /// <summary>Looks in the background which versions of a card still have their files.</summary>
    public Task LookForFilesAsync(Guid card, DeployElementData data) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(data);
        bool changed = false;
        foreach ((Guid project, DeployVersion version) in data.Projects.SelectMany(p => p.Versions.Select(v => (p.Id, v))))
        {
            bool isThere = Path.Exists(FilesOf(card, project, version));
            changed |= IsGone(card, project, version.Id) == isThere;
            _there[(card, project, version.Id)] = isThere;
        }

        if (changed)
        {
            Changed?.Invoke(null);
        }
    });

    /// <summary>Gives a copied card its own files. Asked again it does only what is missing.</summary>
    public Task CopyFilesAsync(Guid card, DeployElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.CopyOf is { } copy && Files is not null && copy.Card != card
            ? _copies.GetOrAdd(card, _ => Task.Run(() => CopyAsync(card, copy, data)))
            : Task.CompletedTask;
    }

    /// <summary>
    /// At the start of the program no undo can bring a card back, so the files of cards, projects and versions that are gone go too.
    /// </summary>
    public Task CleanUpAsync() => Task.Run(async () =>
    {
        try
        {
            // The layout is part of what IDeployFiles promises: <card>/<project>/<version>.
            if (Files is not { } files || Up(FolderOf(Guid.NewGuid(), Guid.NewGuid(), AnyVersion), 3) is not { } root || !Directory.Exists(root))
            {
                return;
            }

            foreach (string folder in Directory.EnumerateDirectories(root).Where(IsOld).ToList())
            {
                if (!Guid.TryParse(Path.GetFileName(folder), out Guid card) || !Same(Up(FolderOf(card, Guid.NewGuid(), AnyVersion), 2), folder))
                {
                    continue;
                }

                CanvasItem? item = await _items.GetByIdAsync(card).ConfigureAwait(false);
                if (item?.ItemType != CanvasItemType.Deploy)
                {
                    await files.DeleteCardAsync(card).ConfigureAwait(false);
                    continue;
                }

                DeployElementCore core = DeployElementCore.Load(item.TextContent);
                if (core.Data.Projects.Count == 0 && core.Save() != item.TextContent)
                {
                    continue; // it can't be read, so its files are not for this to judge
                }

                foreach (string version in Directory.EnumerateDirectories(folder).SelectMany(Directory.EnumerateDirectories).Where(IsOld).ToList())
                {
                    string id = Path.GetFileName(version);
                    if (id.StartsWith(Copying, StringComparison.Ordinal))
                    {
                        Directory.Delete(version, recursive: true); // Maswadda ended in the middle of a copy
                    }
                    else if (Guid.TryParse(Path.GetFileName(Path.GetDirectoryName(version)), out Guid project)
                        && core.Find(project)?.Versions.Any(v => v.Id == id) != true && Same(FolderOf(card, project, id), version))
                    {
                        await files.DeleteAsync(card, project, id).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            _logger.LogWarning(ex, "Published files of deleted Deploy cards could not be removed.");
        }

        bool IsOld(string folder) => Directory.GetLastWriteTimeUtc(folder) < _started && Directory.GetCreationTimeUtc(folder) < _started;
    });

    public void Dispose()
    {
        _history.Changed -= OnHistoryChanged;
        foreach (DeployRun run in _runs.Values.Where(r => !r.IsOver))
        {
            run.Stop.Cancel();
        }
    }

    /// <summary>Copies a published folder.</summary>
    internal static async Task CopyFolderAsync(string from, string to, CancellationToken ct)
    {
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }

        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var target = new FileStream(Path.Combine(to, Path.GetRelativePath(from, file)), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            await source.CopyToAsync(target, 1024 * 1024, ct).ConfigureAwait(false);
        }
    }

    private async Task CopyAsync(Guid card, DeployCopy copy, DeployElementData data)
    {
        if (_copies.TryGetValue(copy.Card, out Task? first))
        {
            await first.ConfigureAwait(false); // a copy of a copy that is still being made
        }

        foreach (DeployProject project in data.Projects.Where(p => copy.OldProjectOf.ContainsKey(p.Id)))
        {
            await CopyVersionsAsync(copy.Card, copy.OldProjectOf[project.Id], card, project.Id, project.Versions).ConfigureAwait(false);
        }
    }

    /// <summary>Copies the versions of a project whose id changes. The old files stay until the next start of the program, for an undo.</summary>
    /// <returns>False when one that is there could not be copied.</returns>
    internal async Task<bool> CopyVersionsAsync(Guid card, DeployElementData data, DeployProject project, Guid to)
    {
        await CopyFilesAsync(card, data).ConfigureAwait(false);
        return await Task.Run(() => CopyVersionsAsync(card, project.Id, card, to, project.Versions)).ConfigureAwait(false);
    }

    private async Task<bool> CopyVersionsAsync(Guid oldCard, Guid oldProject, Guid card, Guid project, IReadOnlyList<DeployVersion> versions)
    {
        bool isDone = true;
        foreach (DeployVersion version in versions)
        {
            if (FolderOf(oldCard, oldProject, version.Id) is not { } from || FolderOf(card, project, version.Id) is not { } to || Directory.Exists(to) || !Directory.Exists(from))
            {
                continue;
            }

            string making = Path.Combine(Path.GetDirectoryName(to)!, $"{Copying}{Guid.NewGuid():N}");
            try
            {
                using IDisposable held = Files!.Hold(oldCard, oldProject, version.Id);
                await CopyFolderAsync(from, making, CancellationToken.None).ConfigureAwait(false);
                Directory.Move(making, to);
                _there[(card, project, version.Id)] = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                isDone = false;
                _logger.LogWarning(ex, "The files of a copied Deploy card could not be copied.");
                if (Directory.Exists(making))
                {
                    Directory.Delete(making, recursive: true);
                }
            }

            Changed?.Invoke(project);
        }

        return isDone;
    }

    private void OnHistoryChanged(CanvasChangeEvent evt)
    {
        CanvasChangeSet change = evt.Kind == CanvasChangeKind.Undone ? evt.Change.Inverse() : evt.Change;
        foreach (CanvasItem item in change.ItemsAfter.Where(i => i.ItemType == CanvasItemType.Deploy))
        {
            _ = CopyFilesAsync(item.Id, DeployElementCore.Load(item.TextContent).Data);
        }
    }

    private static string? Up(string? path, int levels)
    {
        for (; levels > 0 && path is not null; levels--)
        {
            path = Path.GetDirectoryName(path);
        }

        return path;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Unlike <see cref="Progress{T}"/> it keeps the order.</summary>
    public sealed class Progress(Action<string> say) : IProgress<string>
    {
        void IProgress<string>.Report(string value) => say(value);
    }
}
