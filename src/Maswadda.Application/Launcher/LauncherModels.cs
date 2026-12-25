namespace Maswadda.Application.Launcher;

/// <summary>An environment variable of an app. <see cref="Stored"/> is encrypted for a secret and plain otherwise.</summary>
public sealed record LauncherVariable(string Name, string Stored, bool IsSecret)
{
    /// <summary>Name only: a record's own text would put the value in logs.</summary>
    public override string ToString() => $"variable {Name}";
}

/// <summary>
/// Something the Launcher starts: a project folder, a program, a script, another file or a web address. Path, arguments,
/// start command, port and variables may hold {{names}}; they are filled in only at the start.
/// </summary>
public sealed record LauncherApp
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public Guid? TypeId { get; init; }

    public string Arguments { get; init; } = string.Empty;

    /// <summary>The app's own start command; empty for that of its type.</summary>
    public string StartCommand { get; init; } = string.Empty;

    public string Port { get; init; } = string.Empty;

    /// <summary>Null for the default of the type.</summary>
    public Guid? IdeId { get; init; }

    /// <summary>Its start command was guessed from unclear signs; the row asks to check it until the user changes it.</summary>
    public bool IsUnsure { get; init; }

    public int Order { get; init; }

    public IReadOnlyList<LauncherVariable> Variables { get; init; } = [];

    /// <summary>Where it was imported from, so a second import does not add it again.</summary>
    public string? ImportKey { get; init; }

    public override string ToString() => $"app {Name}";
}

/// <param name="IsProject">Its path is a folder and the start command runs in it.</param>
/// <param name="EntryPoint">The ending of the file an IDE gets, without a dot; empty for the folder.</param>
public sealed record LauncherAppType(Guid Id, string Name, bool IsProject, string StartCommand = "", string EntryPoint = "", int Order = 0, string? ImportKey = null);

/// <param name="TypeId">The type it is for; null for all types.</param>
/// <param name="UsesEntryPoint">It gets the type's entry point file; otherwise the folder.</param>
public sealed record LauncherIde(Guid Id, string Name, string Program, Guid? TypeId, bool IsDefault = false, bool UsesEntryPoint = false, string? ImportKey = null);

public sealed record LauncherEnvironmentApp(Guid AppId, bool Run = true, bool OpenInIde = false);

/// <summary>A named set of apps in their own order.</summary>
public sealed record LauncherEnvironment
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public int Order { get; init; }

    public IReadOnlyList<LauncherEnvironmentApp> Apps { get; init; } = [];

    public string? ImportKey { get; init; }
}

/// <summary>Everything the user set up, as one unchanging picture.</summary>
public sealed record LauncherData(
    IReadOnlyList<LauncherAppType> Types,
    IReadOnlyList<LauncherIde> Ides,
    IReadOnlyList<LauncherApp> Apps,
    IReadOnlyList<LauncherEnvironment> Environments)
{
    public static LauncherData Empty { get; } = new([], [], [], []);

    public LauncherApp? App(Guid id) => Apps.FirstOrDefault(a => a.Id == id);

    public LauncherAppType? Type(Guid? id) => Types.FirstOrDefault(t => t.Id == id);

    public LauncherEnvironment? Environment(Guid? id) => Environments.FirstOrDefault(e => e.Id == id);

    /// <summary>The app's own IDE, else the default for its type, else the first one for it.</summary>
    public LauncherIde? IdeOf(LauncherApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Ides.FirstOrDefault(i => i.Id == app.IdeId)
            ?? Ides.Where(i => i.TypeId == app.TypeId || i.TypeId is null).OrderByDescending(i => i.TypeId == app.TypeId).ThenByDescending(i => i.IsDefault).FirstOrDefault();
    }
}

/// <summary>How a run ended. Values are stored: never renumber.</summary>
public enum LauncherOutcome
{
    /// <summary>It has not ended, as far as is known.</summary>
    None = 0,
    Stopped = 1,

    /// <summary>It ended by itself without an error.</summary>
    Ended = 2,
    Crashed = 3,

    /// <summary>It could not be started.</summary>
    NotStarted = 4,

    /// <summary>It ended and nobody saw how: the computer was turned off, or its host was ended.</summary>
    Unknown = 5
}

/// <summary>One start of an app, kept for the history.</summary>
/// <param name="Definition">A mark of what was started; it differs from the app's mark after an edit.</param>
public sealed record LauncherRun(Guid Id, Guid AppId, string AppName, DateTimeOffset StartedAt, string Definition, LauncherOutcome Outcome = LauncherOutcome.None, DateTimeOffset? EndedAt = null, int? ExitCode = null);

public enum LauncherState
{
    Stopped,
    Starting,
    Ready,

    /// <summary>It runs; whether it is up is not known.</summary>
    Running,
    Crashed
}

/// <summary>What a card shows of an app.</summary>
public sealed record LauncherAppStatus(LauncherState State, LauncherRun? Run = null, bool NeedsRestart = false, bool PortWasTaken = false)
{
    public static LauncherAppStatus Stopped { get; } = new(LauncherState.Stopped);

    public bool IsAlive => State is LauncherState.Starting or LauncherState.Ready or LauncherState.Running;
}
