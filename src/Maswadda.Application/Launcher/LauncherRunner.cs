using System.Collections.Concurrent;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Launcher;

/// <summary>How a launch of several apps went. <see cref="Problems"/> has one line per app that did not start.</summary>
public sealed record LauncherLaunchResult(int Started, IReadOnlyList<string> Problems, bool WasCancelled);

/// <summary>
/// Starts, watches and stops apps, and writes every start and end to the history. The apps do not belong to this object:
/// <see cref="LoadAsync"/> finds those that an earlier Maswadda started, with whatever happened to them meanwhile.
/// Nothing here starts by itself; every start is a click on a card.
/// </summary>
public sealed class LauncherRunner(
    LauncherCatalog catalog, ILauncherRepository repository, ILauncherProcessPort processes, IShellLauncherPort shell, IDateTimeProvider clock,
    IShortcutReader? shortcuts = null, IVariableResolver? variables = null, ILogger<LauncherRunner>? logger = null) : IDisposable
{
    /// <summary>The next app waits this long for one that can say it is up. Covers a usual build before "Now listening on".</summary>
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The same for a program whose output can't be read.</summary>
    public static readonly TimeSpan QuietReadyTimeout = TimeSpan.FromSeconds(2);

    private const int KeptRuns = 5;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<Guid, LauncherAppStatus> _status = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<int>> _processIds = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _appGates = new();

    /// <summary>Runs whose host has not answered yet. Until then there is no state to read, and that must not look like an end.</summary>
    private readonly ConcurrentDictionary<Guid, bool> _beingStarted = new();
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly SemaphoreSlim _checking = new(1, 1);

    /// <summary>The launches that are going on.</summary>
    private readonly ConcurrentDictionary<Launch, bool> _launches = new();
    private Timer? _timer;
    private bool _isLoaded;
    private bool _isDisposed;

    /// <summary>Raised with the app's id when its status changed, on any thread.</summary>
    public event Action<Guid>? StatusChanged;

    public LauncherAppStatus StatusOf(Guid appId)
    {
        LauncherAppStatus status = _status.GetValueOrDefault(appId, LauncherAppStatus.Stopped);
        return status is { IsAlive: true, Run: { } run } && catalog.Data.App(appId) is { } app
            ? status with { NeedsRestart = run.Definition != LauncherCommand.MarkOf(app, catalog.Data.Type(app.TypeId)) }
            : status;
    }

    /// <summary>The app that a process belongs to: its own or one that it started. Answers from what was last seen.</summary>
    public LauncherApp? AppOf(int processId) =>
        _processIds.FirstOrDefault(p => p.Value.Contains(processId)) is { Value: not null } found ? catalog.Data.App(found.Key) : null;

    /// <summary>Reads the apps and finds the ones that still run. Starts nothing.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        await catalog.LoadAsync(ct).ConfigureAwait(false);
        await _loading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_isLoaded)
            {
                return;
            }

            // Oldest first, so the newest run of an app is the one that stays.
            foreach (LauncherRun run in (await repository.GetCurrentRunsAsync(ct).ConfigureAwait(false)).OrderBy(r => r.StartedAt))
            {
                if (run.Outcome == LauncherOutcome.None)
                {
                    await ApplyAsync(run, processes.Read(run.Id)).ConfigureAwait(false);
                }
                else if (!await FindAgainAsync(run).ConfigureAwait(false))
                {
                    _status[run.AppId] = Ended(run);
                }
            }

            _isLoaded = true;
        }
        finally
        {
            _loading.Release();
        }

        Watch();
    }

    /// <summary>Starts an app. One that already runs stays as it is: there is never a second copy.</summary>
    /// <param name="boardId">The pad whose variables fill the {{names}}.</param>
    /// <returns>Null when it started or already ran; otherwise what is wrong.</returns>
    public Task<string?> StartAsync(Guid appId, Guid boardId, CancellationToken ct = default) => StartAsync(appId, boardId, null, ct);

    private async Task<string?> StartAsync(Guid appId, Guid boardId, Launch? launch, CancellationToken ct)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        SemaphoreSlim gate = _appGates.GetOrAdd(appId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Asked again here: a stop that came between has had its turn already, and would miss this start.
            if (StatusOf(appId).IsAlive || launch?.Leaves(appId) == true)
            {
                return null;
            }

            return catalog.Data.App(appId) is { } app ? await StartAsync(app, boardId, ct).ConfigureAwait(false) : "This service is no longer there.";
        }
        catch (LauncherException ex)
        {
            return ex.Message;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Ends the app and everything it started.</summary>
    /// <returns>Null when it is stopped; otherwise what is wrong.</returns>
    public async Task<string?> StopAsync(Guid appId, CancellationToken ct = default)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        SemaphoreSlim gate = _appGates.GetOrAdd(appId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_status.GetValueOrDefault(appId) is not { IsAlive: true, Run: { } run })
            {
                return null;
            }

            await processes.StopAsync(run.Id, ct).ConfigureAwait(false);
            await CheckAsync(run, ct).ConfigureAwait(false);
            return null;
        }
        catch (LauncherException ex)
        {
            return ex.Message;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<string?> RestartAsync(Guid appId, Guid boardId, CancellationToken ct = default) =>
        await StopAsync(appId, ct).ConfigureAwait(false) ?? await StartAsync(appId, boardId, ct).ConfigureAwait(false);

    /// <summary>
    /// Opens the IDEs, then starts the apps one after another: each waits until the one before is up, has ended, or its
    /// time is over. Started together, builds of projects that share a library would fight over the same files.
    /// </summary>
    public async Task<LauncherLaunchResult> LaunchAsync(IReadOnlyList<LauncherEnvironmentApp> places, Guid boardId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(places);
        await LoadAsync(ct).ConfigureAwait(false);
        var launch = new Launch();
        _launches[launch] = true;
        try
        {
            List<string> problems = [];
            int started = 0;
            List<(LauncherApp App, LauncherEnvironmentApp Place)> apps =
                [.. places.Select(p => (App: catalog.Data.App(p.AppId)!, Place: p)).Where(p => p.App is not null)];
            foreach ((LauncherApp app, _) in apps.Where(a => a.Place.OpenInIde && !launch.Leaves(a.App.Id)))
            {
                Note(app, await OpenInIdeAsync(app.Id, boardId, ct).ConfigureAwait(false));
            }

            List<LauncherApp> toRun = [.. apps.Where(a => a.Place.Run && !StatusOf(a.App.Id).IsAlive).Select(a => a.App)];
            bool wasCancelled = false;
            for (int i = 0; i < toRun.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    return new LauncherLaunchResult(started, problems, WasCancelled: true);
                }

                if (launch.Leaves(toRun[i].Id))
                {
                    wasCancelled = true;
                    continue;
                }

                // Not with the token: a start that is cut in the middle would leave an app that nobody waits for.
                string? problem = await StartAsync(toRun[i].Id, boardId, launch, CancellationToken.None).ConfigureAwait(false);
                Note(toRun[i], problem);
                started += problem is null && !launch.Leaves(toRun[i].Id) ? 1 : 0;
                while (toRun.Skip(i + 1).Any(a => !launch.Leaves(a.Id)) && !ct.IsCancellationRequested && StatusOf(toRun[i].Id).State == LauncherState.Starting)
                {
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                }
            }

            return new LauncherLaunchResult(started, problems, wasCancelled);

            void Note(LauncherApp app, string? problem)
            {
                if (problem is not null)
                {
                    problems.Add($"{app.Name}: {problem}");
                }
            }
        }
        finally
        {
            _launches.TryRemove(launch, out _);
        }
    }

    /// <summary>Stops these apps and starts them again one after another, in this order.</summary>
    public async Task<LauncherLaunchResult> RestartAllAsync(IReadOnlyList<Guid> appIds, Guid boardId, CancellationToken ct = default)
    {
        IReadOnlyList<string> problems = await StopAllAsync(appIds, ct).ConfigureAwait(false);
        return problems.Count > 0
            ? new LauncherLaunchResult(0, problems, WasCancelled: false)
            : await LaunchAsync([.. appIds.Select(id => new LauncherEnvironmentApp(id))], boardId, ct).ConfigureAwait(false);
    }

    /// <summary>Ends these apps, and leaves them out of every launch that is still going on. The other apps of a launch go on.</summary>
    /// <returns>One line per app that could not be stopped.</returns>
    public async Task<IReadOnlyList<string>> StopAllAsync(IReadOnlyList<Guid> appIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(appIds);
        foreach (Launch launch in _launches.Keys)
        {
            launch.Leave(appIds);
        }

        string?[] problems = await Task.WhenAll(appIds.Select(async id => await StopAsync(id, ct).ConfigureAwait(false) is { } problem ? $"{catalog.Data.App(id)?.Name}: {problem}" : null)).ConfigureAwait(false);
        return [.. problems.OfType<string>()];
    }

    /// <summary>Opens the app's folder or its entry point file in its IDE. An IDE is never ended from here.</summary>
    /// <returns>Null when it opened; otherwise what is wrong.</returns>
    public async Task<string?> OpenInIdeAsync(Guid appId, Guid boardId, CancellationToken ct = default)
    {
        await catalog.LoadAsync(ct).ConfigureAwait(false);
        LauncherData data = catalog.Data;
        if (data.App(appId) is not { } app)
        {
            return "This service is no longer there.";
        }

        if (data.IdeOf(app) is not { } ide)
        {
            return "It has no IDE yet. Open its setup and choose one.";
        }

        try
        {
            string folder = await FolderOfAsync(app, boardId, ct).ConfigureAwait(false);
            string target = ide.UsesEntryPoint && data.Type(app.TypeId) is { EntryPoint.Length: > 0 } type ? EntryPoint(folder, type.EntryPoint) : folder;
            processes.OpenProgram(ide.Program, target, folder);
            return null;
        }
        catch (LauncherException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>The folder of an app, for a terminal and for browsing.</summary>
    /// <exception cref="LauncherException">There is no such folder.</exception>
    public async Task<string> FolderOfAsync(LauncherApp app, Guid boardId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        string path = await FillAsync(app.Path, "path", boardId, ct).ConfigureAwait(false);
        if (shortcuts?.Read(path) is { Path.Length: > 0 } target)
        {
            path = target.Path;
        }

        string? folder = LauncherCommand.IsWebAddress(path) ? null : Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        return Directory.Exists(folder) ? folder : throw new LauncherException(LauncherCommand.IsWebAddress(path) ? "A web address has no folder." : $"Not found: {path}");
    }

    public void Dispose()
    {
        _isDisposed = true;
        _timer?.Dispose();
    }

    private async Task<string?> StartAsync(LauncherApp app, Guid boardId, CancellationToken ct)
    {
        LauncherAppType? type = catalog.Data.Type(app.TypeId);
        LauncherApp filled = app with
        {
            Path = await FillAsync(app.Path, "path", boardId, ct).ConfigureAwait(false),
            Arguments = await FillAsync(app.Arguments, "arguments", boardId, ct).ConfigureAwait(false),
            StartCommand = await FillAsync(app.StartCommand, "start command", boardId, ct).ConfigureAwait(false),
            Port = await FillAsync(app.Port, "port", boardId, ct).ConfigureAwait(false)
        };
        LauncherCommand command = LauncherCommand.Create(filled, type, shortcuts);
        if (command.OpenTarget is { } target)
        {
            // Windows picks the program for it, often one that already runs: there is nothing of ours to watch or stop.
            return shell.OpenInDefaultApp(target) ? null : "Windows could not open it.";
        }

        int? port = null;
        if (filled.Port.Length > 0)
        {
            port = int.TryParse(filled.Port, out int number) && number is > 0 and < 65_536 ? number : throw new LauncherException($"\"{app.Port}\" is not a port. Use a number from 1 to 65535.");
        }

        Dictionary<string, string> environment = await EnvironmentOfAsync(app, Directory.Exists(filled.Path), boardId, ct).ConfigureAwait(false);
        var run = new LauncherRun(Guid.NewGuid(), app.Id, app.Name, clock.UtcNow, LauncherCommand.MarkOf(app, type));

        // Written first: if Maswadda ends right after the start, the next one still knows the run.
        await repository.SaveRunAsync(run, ct).ConfigureAwait(false);
        _beingStarted[run.Id] = true;
        SetStatus(run.AppId, new LauncherAppStatus(LauncherState.Starting, run));
        LauncherStartResult result;
        try
        {
            result = await processes.StartAsync(new LauncherStart(run.Id, app.Id, command.CommandLine, command.Folder, environment, port, command.CanReadOutput ? ReadyTimeout : QuietReadyTimeout), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The kind only: the message could name something of the plan.
            _logger.LogWarning("Starting the app {AppId} failed ({Error}).", app.Id, ex.GetType().Name);
            result = new LauncherStartResult(false, Problem: ex is LauncherException ? ex.Message : "Its host program could not be started.");
        }
        finally
        {
            _beingStarted.TryRemove(run.Id, out _);
        }

        if (!result.Ok)
        {
            await FinishAsync(run with { Outcome = LauncherOutcome.NotStarted, EndedAt = clock.UtcNow }).ConfigureAwait(false);
            return result.AlreadyRuns && await AdoptAsync(app.Id, ct).ConfigureAwait(false) ? null
                : result.AlreadyRuns ? "It already runs." : result.Problem ?? "It could not be started.";
        }

        await CheckAsync(run, ct).ConfigureAwait(false);
        Watch();
        await CleanUpAsync(app.Id).ConfigureAwait(false);
        return null;
    }

    /// <summary>It runs, but not as far as this Maswadda knew: another one started it, or it was taken for ended. Show and control that run.</summary>
    private async Task<bool> AdoptAsync(Guid appId, CancellationToken ct)
    {
        foreach (LauncherRun other in await repository.GetRunsAsync(appId, KeptRuns * 4, ct).ConfigureAwait(false))
        {
            if (await FindAgainAsync(other).ConfigureAwait(false))
            {
                Watch();
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes up a run without a known end, when its host says that it goes on.</summary>
    private async Task<bool> FindAgainAsync(LauncherRun run)
    {
        if (run.Outcome is not (LauncherOutcome.None or LauncherOutcome.Unknown) || processes.Read(run.Id) is not { Outcome: LauncherOutcome.None } now)
        {
            return false;
        }

        LauncherRun alive = run with { Outcome = LauncherOutcome.None, EndedAt = null, ExitCode = null };
        if (alive != run)
        {
            await repository.SaveRunAsync(alive, CancellationToken.None).ConfigureAwait(false);
        }

        await ApplyAsync(alive, now).ConfigureAwait(false);
        return true;
    }

    private async Task<Dictionary<string, string>> EnvironmentOfAsync(LauncherApp app, bool isProject, Guid boardId, CancellationToken ct)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (isProject)
        {
            // Build servers of .NET go on after the command that started them, and would make a finished app look alive.
            all["MSBUILDDISABLENODEREUSE"] = "1";
            all["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            all["UseSharedCompilation"] = "false";
        }

        foreach (LauncherVariable variable in app.Variables)
        {
            string value = catalog.Reveal(variable) ?? throw new LauncherException($"The secret {variable.Name} can't be read by this Windows user. Type its value again.");
            all[variable.Name] = await FillAsync(value, $"variable {variable.Name}", boardId, ct, allowSecrets: true).ConfigureAwait(false);
        }

        return all;
    }

    /// <summary>Fills in the {{names}} for this start. Other programs can read a command line, so a secret may only go into a variable.</summary>
    private async Task<string> FillAsync(string text, string what, Guid boardId, CancellationToken ct, bool allowSecrets = false)
    {
        if (variables is null || !text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        VariableText filled = await variables.ResolveAsync(text, boardId, withSecrets: true, ct).ConfigureAwait(false);
        if (filled.Missing.Count > 0)
        {
            throw new LauncherException($"No value for {string.Join(", ", filled.Missing.Select(m => $"{{{{{m}}}}}"))} in its {what}. Add the variable first.");
        }

        return !filled.HasSecret || allowSecrets
            ? filled.Text
            : throw new LauncherException($"Its {what} uses a secret variable. Other programs can read a command line, so put the secret in an environment variable of the service instead.");
    }

    /// <summary>Looks at the running apps while there are any.</summary>
    private void Watch()
    {
        if (!_isDisposed && _status.Values.Any(s => s.IsAlive))
        {
            _timer ??= new Timer(_ => _ = WatchOnceAsync());
            _timer.Change(Interval, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task WatchOnceAsync()
    {
        try
        {
            foreach (LauncherAppStatus status in _status.Values.Where(s => s.IsAlive && !_beingStarted.ContainsKey(s.Run!.Id)))
            {
                await CheckAsync(status.Run!, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the state of the running apps failed.");
        }

        try
        {
            Watch();
        }
        catch (ObjectDisposedException)
        {
            // Maswadda is closing; the apps go on.
        }
    }

    private async Task CheckAsync(LauncherRun run, CancellationToken ct)
    {
        await _checking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_status.GetValueOrDefault(run.AppId) is { IsAlive: true, Run: { } current } && current.Id == run.Id)
            {
                await ApplyAsync(current, processes.Read(run.Id)).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }
    }

    private async Task ApplyAsync(LauncherRun run, LauncherRunState now)
    {
        _processIds[run.AppId] = now.ProcessIds;
        if (now.Outcome == LauncherOutcome.None)
        {
            SetStatus(run.AppId, new LauncherAppStatus(now.State, run with { StartedAt = now.StartedAt ?? run.StartedAt }, PortWasTaken: now.PortWasTaken));
            return;
        }

        await FinishAsync(run with { StartedAt = now.StartedAt ?? run.StartedAt, Outcome = now.Outcome, EndedAt = now.EndedAt ?? clock.UtcNow, ExitCode = now.ExitCode }).ConfigureAwait(false);
    }

    private async Task FinishAsync(LauncherRun run)
    {
        await repository.SaveRunAsync(run, CancellationToken.None).ConfigureAwait(false);
        SetStatus(run.AppId, Ended(run));
    }

    private static LauncherAppStatus Ended(LauncherRun run) =>
        new(run.Outcome == LauncherOutcome.Crashed ? LauncherState.Crashed : LauncherState.Stopped, run);

    private void SetStatus(Guid appId, LauncherAppStatus status)
    {
        if (_status.TryGetValue(appId, out LauncherAppStatus? before) && before == status)
        {
            return;
        }

        _status[appId] = status;
        StatusChanged?.Invoke(appId);
    }

    /// <summary>The history keeps every run; the output only of the last few.</summary>
    private async Task CleanUpAsync(Guid appId)
    {
        foreach (LauncherRun old in (await repository.GetRunsAsync(appId, KeptRuns * 4).ConfigureAwait(false)).Skip(KeptRuns).Where(r => r.Outcome != LauncherOutcome.None))
        {
            processes.DeleteFiles(old.Id);
        }
    }

    /// <summary>One launch, and which of its apps were stopped before it came to them.</summary>
    private sealed class Launch
    {
        private readonly ConcurrentDictionary<Guid, bool> _left = new();

        public bool Leaves(Guid appId) => _left.ContainsKey(appId);

        public void Leave(IEnumerable<Guid> appIds)
        {
            foreach (Guid id in appIds)
            {
                _left[id] = true;
            }
        }
    }

    private static string EntryPoint(string folder, string ending)
    {
        try
        {
            // "slnx" is the newer form of a solution.
            string[] endings = ending.Equals("sln", StringComparison.OrdinalIgnoreCase) ? ["sln", "slnx"] : [ending.TrimStart('.')];
            var search = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
            return endings.SelectMany(e => Directory.EnumerateFiles(folder, $"*.{e}", search)).FirstOrDefault() ?? folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return folder;
        }
    }
}
