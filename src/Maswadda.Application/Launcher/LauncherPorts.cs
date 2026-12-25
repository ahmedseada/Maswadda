namespace Maswadda.Application.Launcher;

/// <summary>Apps, types, IDEs, environments and past runs in the app's database. Secrets arrive already encrypted.</summary>
public interface ILauncherRepository
{
    Task<LauncherData> LoadAsync(CancellationToken ct = default);

    /// <summary>Adds or replaces everything in <paramref name="changed"/>, all or nothing.</summary>
    Task SaveAsync(LauncherData changed, CancellationToken ct = default);

    Task DeleteAppAsync(Guid id, CancellationToken ct = default);

    Task DeleteEnvironmentAsync(Guid id, CancellationToken ct = default);

    Task SaveRunAsync(LauncherRun run, CancellationToken ct = default);

    /// <summary>The runs, newest first: of one app, or of all.</summary>
    Task<IReadOnlyList<LauncherRun>> GetRunsAsync(Guid? appId = null, int limit = 100, CancellationToken ct = default);

    /// <summary>The newest run of every app, and every run that has not ended.</summary>
    Task<IReadOnlyList<LauncherRun>> GetCurrentRunsAsync(CancellationToken ct = default);
}

/// <summary>What to start. <see cref="Variables"/> can hold secrets: never log or store a plan.</summary>
public sealed record LauncherStart(Guid RunId, Guid AppId, string CommandLine, string Folder, IReadOnlyDictionary<string, string> Variables, int? Port, TimeSpan ReadyTimeout)
{
    public override string ToString() => $"start of {AppId}";
}

public sealed record LauncherStartResult(bool Ok, bool AlreadyRuns = false, string? Problem = null);

/// <summary>What is known of a run. <see cref="Outcome"/> is None while it runs.</summary>
public sealed record LauncherRunState(LauncherState State, LauncherOutcome Outcome, DateTimeOffset? StartedAt = null, DateTimeOffset? EndedAt = null, int? ExitCode = null, bool PortWasTaken = false)
{
    /// <summary>The app and everything it started, as seen in the last second or two.</summary>
    public IReadOnlyList<int> ProcessIds { get; init; } = [];
}

/// <summary>Runs apps so that they do not depend on Maswadda: they go on when it closes, and any later Maswadda finds them.</summary>
public interface ILauncherProcessPort
{
    Task<LauncherStartResult> StartAsync(LauncherStart start, CancellationToken ct = default);

    LauncherRunState Read(Guid runId);

    /// <summary>Ends the app of this run and everything it started. Returns when they are gone.</summary>
    Task StopAsync(Guid runId, CancellationToken ct = default);

    /// <summary>The output from the start, or its newest part when it is long.</summary>
    ILauncherOutput OpenOutput(Guid runId);

    /// <summary>Removes the files of a run that has ended.</summary>
    void DeleteFiles(Guid runId);

    /// <summary>Opens a program, for example an IDE, that is not watched and never ended.</summary>
    void OpenProgram(string program, string argument, string folder);
}

/// <summary>Reads the output of a run while it grows.</summary>
public interface ILauncherOutput : IDisposable
{
    /// <summary>The lines since the last call; empty when there is nothing new.</summary>
    IReadOnlyList<string> ReadNew();
}

/// <summary>Where a Windows shortcut (.lnk) leads.</summary>
public sealed record ShortcutTarget(string Path, string Arguments, string Folder);

public interface IShortcutReader
{
    /// <summary>Null when <paramref name="path"/> is not a shortcut, or leads to something that has no path.</summary>
    ShortcutTarget? Read(string path);
}

/// <summary>Reads what the owner's older tool EnvLauncher has. The file is opened for reading only.</summary>
public interface IEnvLauncherReader
{
    /// <summary>Its types, IDEs, apps and environments, with their import keys. Its notes are not read.</summary>
    /// <exception cref="LauncherException">The file is not such a database.</exception>
    Task<LauncherData> ReadAsync(string databasePath, CancellationToken ct = default);
}

/// <summary>A problem to show to the user as it is.</summary>
public sealed class LauncherException : Exception
{
    public LauncherException(string message)
        : base(message)
    {
    }

    public LauncherException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public LauncherException()
    {
    }
}
