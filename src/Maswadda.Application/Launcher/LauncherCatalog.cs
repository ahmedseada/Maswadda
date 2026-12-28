using System.Security.Cryptography;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Launcher;

/// <summary>A variable as the row gives it. <see cref="Value"/> null keeps the stored value, which is how a stored secret is never shown.</summary>
public sealed record LauncherVariableEdit(string Name, string? Value, bool IsSecret)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>
/// The apps, types, IDEs and environments of the whole app, in memory, with every change saved at once. All Launcher cards
/// share it, so an edit in one shows in the others. Secrets are decrypted only by <see cref="Reveal"/>, for a start.
/// </summary>
public sealed class LauncherCatalog(ILauncherRepository repository, ISecretProtector protector)
{
    public const int MaxText = 2_000;
    public const int MaxName = 100;
    public const int MaxVariables = 100;

    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile LauncherData _data = LauncherData.Empty;
    private bool _isLoaded;

    /// <summary>Raised after every change, on any thread.</summary>
    public event Action? Changed;

    public LauncherData Data => _data;

    /// <summary>Reads the database once; a new one gets the default types.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _isLoaded))
        {
            return;
        }

        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_isLoaded)
            {
                return;
            }

            LauncherData data = await repository.LoadAsync(ct).ConfigureAwait(false);
            if (data.Types.Count == 0)
            {
                data = data with { Types = LauncherGuess.DefaultTypes };
                await repository.SaveAsync(LauncherData.Empty with { Types = data.Types }, ct).ConfigureAwait(false);
            }

            _data = data;
            Volatile.Write(ref _isLoaded, true);
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>Adds or changes an app; <paramref name="variables"/> null keeps those it has.</summary>
    /// <exception cref="LauncherException">Something in it can't be used; the message says what.</exception>
    public async Task<LauncherApp> SaveAppAsync(LauncherApp app, IReadOnlyList<LauncherVariableEdit>? variables = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        app = Clean(app);
        LauncherApp? saved = null;
        await ChangeAsync(now =>
        {
            LauncherApp? before = now.App(app.Id);
            saved = app with
            {
                Variables = variables is null ? before?.Variables ?? app.Variables : Store(variables, before),
                Order = before?.Order ?? NextOrder(now.Apps.Select(a => a.Order))
            };
            return LauncherData.Empty with { Apps = [saved] };
        }, ct).ConfigureAwait(false);
        return saved!;
    }

    /// <summary>
    /// Adds what is new, after the apps that are there, and puts all of them into the environment. An app with the same
    /// path and command is known already: it is not there twice.
    /// </summary>
    /// <param name="newName">Makes the environment with this name when it is not there yet.</param>
    /// <returns>The ids here, in the same order.</returns>
    public async Task<IReadOnlyList<Guid>> AddAppsAsync(IReadOnlyList<LauncherApp> apps, Guid? environmentId, CancellationToken ct = default, string? newName = null)
    {
        ArgumentNullException.ThrowIfNull(apps);
        List<Guid> ids = [];
        await ChangeAsync(now =>
        {
            ids.Clear();
            List<LauncherApp> added = [];
            foreach (LauncherApp app in apps)
            {
                LauncherApp? known = now.Apps.Concat(added).FirstOrDefault(a => IsSame(a, app));
                if (known is null)
                {
                    known = Clean(app) with { Order = NextOrder(now.Apps.Concat(added).Select(a => a.Order)) };
                    added.Add(known);
                }

                ids.Add(known.Id);
            }

            return LauncherData.Empty with { Apps = added, Environments = WithApps(now, environmentId, ids, newName) };
        }, ct).ConfigureAwait(false);
        return ids;

        static bool IsSame(LauncherApp a, LauncherApp b) =>
            string.Equals(Path.TrimEndingDirectorySeparator(a.Path), Path.TrimEndingDirectorySeparator(b.Path), StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.StartCommand, b.StartCommand, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Puts apps that are known already into an environment; <paramref name="newName"/> makes it when it is not there yet.</summary>
    public async Task PutInAsync(IReadOnlyList<Guid> appIds, Guid environmentId, string? newName = null, CancellationToken ct = default) =>
        await ChangeAsync(now => LauncherData.Empty with { Environments = WithApps(now, environmentId, appIds.Where(id => now.App(id) is not null), newName) }, ct).ConfigureAwait(false);

    /// <summary>Makes an environment with the services of another one. Nothing happens when it is there already, or the other one is gone.</summary>
    public async Task CopyEnvironmentAsync(Guid from, Guid to, CancellationToken ct = default)
    {
        if (Data.Environment(to) is null && Data.Environment(from) is not null)
        {
            await ChangeAsync(now => now.Environment(to) is null && now.Environment(from) is { } source
                ? LauncherData.Empty with { Environments = [NewEnvironment(now, to, source.Name) with { Apps = source.Apps }] }
                : LauncherData.Empty, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Makes this command the one of the type, so every app of it without its own command starts with it.</summary>
    public async Task SetTypeCommandAsync(Guid typeId, string command, CancellationToken ct = default) =>
        await ChangeAsync(now => now.Type(typeId) is { } type ? LauncherData.Empty with { Types = [type with { StartCommand = Line(command, MaxText) }] } : LauncherData.Empty, ct).ConfigureAwait(false);

    /// <summary>Makes this IDE the default of the type.</summary>
    public async Task SetDefaultIdeAsync(Guid ideId, Guid? typeId, CancellationToken ct = default) =>
        await ChangeAsync(now => LauncherData.Empty with
        {
            Ides = [.. now.Ides.Where(i => i.TypeId == typeId || i.Id == ideId).Select(i => i with { IsDefault = i.Id == ideId })]
        }, ct).ConfigureAwait(false);

    public Task DeleteAppAsync(Guid id, CancellationToken ct = default) =>
        ReplaceAsync(async now =>
        {
            await repository.DeleteAppAsync(id, ct).ConfigureAwait(false);
            return now with
            {
                Apps = [.. now.Apps.Where(a => a.Id != id)],
                Environments = [.. now.Environments.Select(e => e with { Apps = [.. e.Apps.Where(a => a.AppId != id)] })]
            };
        }, ct);

    /// <summary>Moves an app to a place in the list: of the environment, or of all apps when that is null.</summary>
    public async Task MoveAppAsync(Guid appId, int index, Guid? environmentId, CancellationToken ct = default) =>
        await ChangeAsync(now =>
        {
            if (environmentId is null)
            {
                List<LauncherApp> apps = [.. now.Apps];
                return ListReorder.Move(apps, a => a.Id == appId, index) ? LauncherData.Empty with { Apps = [.. apps.Select((a, i) => a with { Order = i })] } : LauncherData.Empty;
            }

            List<LauncherEnvironmentApp> places = [.. now.Environment(environmentId)?.Apps ?? []];
            return ListReorder.Move(places, a => a.AppId == appId, index)
                ? LauncherData.Empty with { Environments = [now.Environment(environmentId)! with { Apps = places }] }
                : LauncherData.Empty;
        }, ct).ConfigureAwait(false);

    /// <summary>Adds an IDE; the first one for a type is its default.</summary>
    public async Task<LauncherIde> AddIdeAsync(string program, Guid? typeId, CancellationToken ct = default)
    {
        LauncherIde? added = null;
        await ChangeAsync(now =>
        {
            added = now.Ides.FirstOrDefault(i => i.TypeId == typeId && string.Equals(i.Program, program, StringComparison.OrdinalIgnoreCase));
            if (added is not null)
            {
                return LauncherData.Empty;
            }

            bool isVisualStudio = Path.GetFileName(program).Equals("devenv.exe", StringComparison.OrdinalIgnoreCase);
            added = new LauncherIde(Guid.NewGuid(), Line(Path.GetFileNameWithoutExtension(program), MaxName), program, typeId, now.Ides.All(i => i.TypeId != typeId), isVisualStudio);
            return LauncherData.Empty with { Ides = [added] };
        }, ct).ConfigureAwait(false);
        return added!;
    }

    /// <summary>Adds or changes an environment; apps that no longer exist are left out.</summary>
    public async Task<LauncherEnvironment> SaveEnvironmentAsync(LauncherEnvironment environment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        LauncherEnvironment? saved = null;
        await ChangeAsync(now =>
        {
            string name = Line(environment.Name, MaxName);
            saved = environment with
            {
                Name = name.Length > 0 ? name : "Environment",
                Order = now.Environment(environment.Id)?.Order ?? NextOrder(now.Environments.Select(e => e.Order)),
                Apps = [.. environment.Apps.Where(a => now.App(a.AppId) is not null).DistinctBy(a => a.AppId)]
            };
            return LauncherData.Empty with { Environments = [saved] };
        }, ct).ConfigureAwait(false);
        return saved!;
    }

    /// <summary>Changes the place of one app in an environment; <paramref name="change"/> gives null to take it out.</summary>
    public async Task ChangePlaceAsync(Guid environmentId, Guid appId, Func<LauncherEnvironmentApp, LauncherEnvironmentApp?> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await ChangeAsync(now => now.Environment(environmentId) is { } environment
            ? LauncherData.Empty with { Environments = [environment with { Apps = [.. environment.Apps.Select(a => a.AppId == appId ? change(a) : a).OfType<LauncherEnvironmentApp>()] }] }
            : LauncherData.Empty, ct).ConfigureAwait(false);
    }

    public Task DeleteEnvironmentAsync(Guid id, CancellationToken ct = default) =>
        ReplaceAsync(async now =>
        {
            await repository.DeleteEnvironmentAsync(id, ct).ConfigureAwait(false);
            return now with { Environments = [.. now.Environments.Where(e => e.Id != id)] };
        }, ct);

    /// <summary>Adds what is new in <paramref name="read"/>. It is compared again here, so nothing is added twice.</summary>
    public async Task<LauncherImport> ImportAsync(LauncherData read, CancellationToken ct = default)
    {
        LauncherImport? import = null;
        await ChangeAsync(now => (import = LauncherImport.Plan(read, now)).New, ct).ConfigureAwait(false);
        return import!;
    }

    /// <summary>The value of a variable for a start; null when this Windows user can't decrypt it.</summary>
    internal string? Reveal(LauncherVariable variable)
    {
        if (!variable.IsSecret || variable.Stored.Length == 0)
        {
            return variable.Stored;
        }

        try
        {
            return protector.Unprotect(variable.Stored);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static IReadOnlyList<LauncherEnvironment> WithApps(LauncherData now, Guid? environmentId, IEnumerable<Guid> appIds, string? newName)
    {
        LauncherEnvironment? environment = now.Environment(environmentId) ?? (environmentId is { } id && newName is not null ? NewEnvironment(now, id, newName) : null);
        List<LauncherEnvironmentApp> places = environment is null ? [] : [.. appIds.Distinct().Where(a => environment.Apps.All(p => p.AppId != a)).Select(a => new LauncherEnvironmentApp(a))];
        return places.Count == 0 ? [] : [environment! with { Apps = [.. environment.Apps, .. places] }];
    }

    /// <summary>"Shop", or "Shop 2" when that name is taken.</summary>
    private static LauncherEnvironment NewEnvironment(LauncherData now, Guid id, string name)
    {
        string wanted = Line(name, MaxName - 5) is { Length: > 0 } text ? text : "Environment";
        string free = Enumerable.Range(1, now.Environments.Count + 1).Select(n => n == 1 ? wanted : $"{wanted} {n}")
            .First(n => now.Environments.All(e => !string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase)));
        return new LauncherEnvironment { Id = id, Name = free, Order = NextOrder(now.Environments.Select(e => e.Order)) };
    }

    private static LauncherApp Clean(LauncherApp app)
    {
        app = app with
        {
            Name = Line(app.Name, MaxName),
            Path = Line(app.Path, MaxText).Trim('"'),
            Arguments = Line(app.Arguments, MaxText),
            StartCommand = Line(app.StartCommand, MaxText),
            Port = Line(app.Port, MaxName)
        };
        if (app.Path.Length == 0)
        {
            throw new LauncherException("It needs a folder, a file or a web address.");
        }

        return app.Name.Length > 0 ? app : app with { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(app.Path)) is { Length: > 0 } name ? Line(name, MaxName) : "Service" };
    }

    private IReadOnlyList<LauncherVariable> Store(IReadOnlyList<LauncherVariableEdit> edits, LauncherApp? before)
    {
        var stored = new List<LauncherVariable>();
        foreach (LauncherVariableEdit edit in edits.Take(MaxVariables))
        {
            string name = edit.Name.Trim();
            if (name.Length == 0 && string.IsNullOrEmpty(edit.Value))
            {
                continue;
            }

            if (name.Length is 0 or > MaxName || name.Contains('=', StringComparison.Ordinal) || name.Any(char.IsControl))
            {
                throw new LauncherException("A variable needs a name without \"=\".");
            }

            if (stored.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new LauncherException($"The variable {name} is there twice.");
            }

            if (edit.Value is { Length: > MaxText } || edit.Value?.Contains('\0', StringComparison.Ordinal) == true)
            {
                throw new LauncherException($"The value of {name} is too long. The limit is {MaxText:N0} characters.");
            }

            // A stored secret keeps its encrypted text, and only as a secret: nothing here turns it into plain text.
            LauncherVariable? kept = edit.Value is null
                ? before?.Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase) && v.IsSecret == edit.IsSecret)
                : null;
            if (kept is null && edit.Value is null)
            {
                throw new LauncherException($"Type the value of {name} again.");
            }

            stored.Add(kept is not null ? kept with { Name = name } : new LauncherVariable(name, edit is { IsSecret: true, Value.Length: > 0 } ? protector.Protect(edit.Value!) : edit.Value!, edit.IsSecret));
        }

        return stored;
    }

    private static int NextOrder(IEnumerable<int> orders) => orders.DefaultIfEmpty(-1).Max() + 1;

    private static string Line(string? text, int max)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return line.Length > max ? line[..max] : line;
    }

    private Task ChangeAsync(Func<LauncherData, LauncherData> changesOf, CancellationToken ct) => ReplaceAsync(async now =>
    {
        LauncherData changes = changesOf(now);
        if (changes.Types.Count + changes.Ides.Count + changes.Apps.Count + changes.Environments.Count == 0)
        {
            return now;
        }

        await repository.SaveAsync(changes, ct).ConfigureAwait(false);
        return new LauncherData(
            [.. Merge(now.Types, changes.Types, t => t.Id).OrderBy(t => t.Order)],
            Merge(now.Ides, changes.Ides, i => i.Id),
            [.. Merge(now.Apps, changes.Apps, a => a.Id).OrderBy(a => a.Order)],
            [.. Merge(now.Environments, changes.Environments, e => e.Id).OrderBy(e => e.Order)]);
    }, ct);

    private async Task ReplaceAsync(Func<LauncherData, Task<LauncherData>> change, CancellationToken ct)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LauncherData next = await change(_data).ConfigureAwait(false);
            if (ReferenceEquals(next, _data))
            {
                return;
            }

            _data = next;
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
    }

    private static List<T> Merge<T>(IReadOnlyList<T> now, IReadOnlyList<T> changed, Func<T, Guid> idOf)
    {
        Dictionary<Guid, T> next = changed.ToDictionary(idOf);
        return [.. now.Select(n => next.Remove(idOf(n), out T? other) ? other : n), .. changed.Where(c => next.ContainsKey(idOf(c)))];
    }
}
