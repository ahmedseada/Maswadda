using Maswadda.Application.Elements;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Deploy;

/// <summary>What a row wants.</summary>
/// <param name="Project">Null for the card.</param>
/// <param name="Value">For <see cref="VariableState.Set"/>.</param>
public sealed record VariableWish(string Name, Guid? Project, VariableState State, string? Value, bool IsSecret)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>What came of it in one project.</summary>
/// <param name="Problem">Why it does not have the new values; null when it has.</param>
public sealed record WishResult(Guid Project, string Name, string? Problem);

/// <summary>Reads and sets the variables of a card: its file, IIS and Windows. It has no window.</summary>
public sealed class VariableSetter(IVariableStore store, IIisVariables iis, IWindowsVariables windows, ISecretProtector protector, IDateTimeProvider clock)
{
    public IWindowsVariables Windows => windows;

    /// <summary>System variables were changed since IIS started, so its apps do not have them yet.</summary>
    public bool NeedsRestart { get; private set; }

    /// <summary>Scans the projects and asks IIS when the card is connected.</summary>
    /// <param name="known">What was read before: its scan is used again.</param>
    public async Task<(DeployVariables Variables, IReadOnlyList<SheetProject> Projects)> ReadAsync(IVariableCard card, IReadOnlyCollection<Guid>? only = null, IReadOnlyList<SheetProject>? known = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        VariableProject[] projects = [.. card.Projects.Where(p => only is null || only.Contains(p.Id))];
        DeployVariables variables = await store.ReadAsync(card.Id, ct).ConfigureAwait(false);
        List<SheetProject> all = [];
        foreach (VariableProject project in projects)
        {
            AppVariables found = known?.FirstOrDefault(k => k.Project.Id == project.Id)?.Found ?? await Task.Run(() => Scan(project, ct), ct).ConfigureAwait(false);
            all.Add(new SheetProject(project, found, await InIisAsync(card, project, ct).ConfigureAwait(false)));
        }

        return (variables.OnlyFor([.. projects.Select(p => p.Id)]), all);
    }

    public Task<DeployVariables> ChooseAsync(Guid card, VariableTarget target, CancellationToken ct = default) => store.ChangeAsync(card, v => v with { SetFor = target }, ct);

    /// <summary>Only after a click on the eye.</summary>
    public async Task<string?> RevealAsync(IVariableCard card, SheetRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(row);
        if (row.From is { } from)
        {
            return await iis.RevealVariableAsync(from, row.Name, ct).ConfigureAwait(false);
        }

        DeployVariables variables = await store.ReadAsync(card.Id, ct).ConfigureAwait(false);
        StoredVariable? stored = (row.Project is { } project && variables.OfProject(project, row.Name) is { State: VariableState.Set } own ? own : null) ?? variables.OfCard(card.List, row.Name);
        return stored is null ? null : ValueOf(stored);
    }

    /// <summary>
    /// Keeps the wishes on the card and gives them to the installed apps, one after another. An app that does not start with them has
    /// its old values again, and the others go on.
    /// </summary>
    public async Task<IReadOnlyList<WishResult>> SetAsync(IVariableCard card, IReadOnlyList<VariableWish> wishes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        DeployVariables before = await store.ReadAsync(card.Id, ct).ConfigureAwait(false);
        DeployVariables now = await KeepAsync(card, wishes, ct).ConfigureAwait(false);
        Dictionary<Guid, IReadOnlyList<VariableChange>> todo = Todo();
        if (todo.Count > 0 && !card.IsConnected)
        {
            await card.ConnectAsync(ct).ConfigureAwait(false);
            todo = Todo(); // only now it is known what really is in IIS
        }

        List<WishResult> results = [];
        foreach ((Guid project, IReadOnlyList<VariableChange> changes) in todo)
        {
            string? problem;
            try
            {
                problem = (await card.ChangeAsync(project, stop => iis.SetVariablesAsync(project, changes, stop), ct).ConfigureAwait(false)).Refused;
            }
            catch (DeployException ex)
            {
                problem = ex.Message;
            }

            results.AddRange(changes.Select(c => new WishResult(project, c.Name, problem)));
        }

        // What no app took is not kept either: the next deploy would only fail with it.
        foreach (VariableWish wish in wishes.Where(w => results.Where(r => VariableRules.Same(r.Name, w.Name) && (w.Project is null || r.Project == w.Project)).ToArray() is { Length: > 0 } of && of.All(r => r.Problem is not null)))
        {
            StoredVariable? old = wish.Project is { } id ? before.OfProject(id, wish.Name) : before.OfCard(card.List, wish.Name);
            await store.ChangeAsync(card.Id, v => old is null ? v.Without(card.List, wish.Project, wish.Name) : v.With(card.List, wish.Project, old), CancellationToken.None).ConfigureAwait(false);
        }

        return results;

        Dictionary<Guid, IReadOnlyList<VariableChange>> Todo() => card.Projects.Where(p => p is { Kind: DeployKind.AspNetCore, IsDeployed: true }).Select(p => (p.Id, Changes: (IReadOnlyList<VariableChange>)
        [
            .. ChangesOf(now, card.List, p.Id).Where(c => wishes.Any(w => VariableRules.Same(w.Name, c.Name) && (w.Project == p.Id || (w.Project is null && !c.IsOfProject))))
        ])).Where(p => p.Changes.Count > 0).ToDictionary(p => p.Id, p => p.Changes);
    }

    /// <summary>Only on the card: before a deploy, which brings them to IIS.</summary>
    public Task<DeployVariables> KeepAsync(IVariableCard card, IReadOnlyList<VariableWish> wishes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(wishes);
        foreach (VariableWish wish in wishes)
        {
            if ((VariableRules.ProblemOfName(wish.Name) ?? (wish.Value is null ? null : VariableRules.ProblemOfValue(wish.Value))) is { } problem)
            {
                throw new DeployException(problem);
            }
        }

        DateTimeOffset at = clock.UtcNow;
        return store.ChangeAsync(card.Id, v => wishes.Aggregate(v, (all, w) => all.With(card.List, w.Project, Stored(w)).WithoutCarriedSecret(w.Name)), ct);

        StoredVariable Stored(VariableWish wish) => new(
            wish.Name, wish.State, wish is { State: VariableState.Set, IsSecret: false } ? wish.Value : null, wish is { State: VariableState.Set, IsSecret: true, Value: { } secret } ? protector.Protect(secret) : null, wish.IsSecret, at);
    }

    public Task AskedAsync(Guid card, IReadOnlyDictionary<Guid, IReadOnlyList<string>> names, CancellationToken ct = default) =>
        store.ChangeAsync(card, v => names.Aggregate(v, (all, n) => all.WithAsked(n.Key, n.Value)), ct);

    /// <summary>What IIS should have in a project, for the helper.</summary>
    public IReadOnlyList<VariableChange> ChangesOf(DeployVariables variables, string list, Guid project)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return
        [
            .. variables.For(project, list).Select(v => new VariableChange(v.Variable.Name, v.Variable.State == VariableState.Set ? ValueOf(v.Variable) : null, v.Variable.IsSecret, v.Variable.SetAt, v.IsOfProject, v.Decides))
        ];
    }

    /// <summary>What a deploy of the project brings to IIS.</summary>
    public async Task<IReadOnlyList<VariableChange>> ForDeployAsync(IVariableCard card, Guid project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Projects.FirstOrDefault(p => p.Id == project) is { Kind: DeployKind.AspNetCore } ? ChangesOf(await store.ReadAsync(card.Id, ct).ConfigureAwait(false), card.List, project) : [];
    }

    /// <summary>For a build: what is set for this project, and of the card's values only those that it reads, because a build can put them into files that everybody gets.</summary>
    public async Task<IReadOnlyList<VariableChange>> ForBuildAsync(IVariableCard card, Guid project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Projects.FirstOrDefault(p => p.Id == project) is not { Kind: DeployKind.Static } one)
        {
            return [];
        }

        IReadOnlyList<VariableChange> all = ChangesOf(await store.ReadAsync(card.Id, ct).ConfigureAwait(false), card.List, project);
        if (all.Count == 0)
        {
            return [];
        }

        AppVariables found = await Task.Run(() => Scan(one, ct), ct).ConfigureAwait(false);
        return [.. all.Where(c => c.Value is not null && (c.IsOfProject || found.Needed.Any(n => VariableRules.Same(n.Name, c.Name))))];
    }

    public Task CopyAsync(Guid from, Guid to, IReadOnlyDictionary<Guid, Guid> oldProjectOf, CancellationToken ct = default) => Task.Run(async () =>
    {
        // Asked again it does nothing, so what was changed in the copy since then stays. That also goes for a copy that got none.
        if (!store.Has(to))
        {
            DeployVariables old = await store.ReadAsync(from, ct).ConfigureAwait(false);
            await store.ChangeAsync(to, now => store.Has(to) ? now : old.ForCopy(oldProjectOf), ct).ConfigureAwait(false);
        }
    }, ct);

    public Task CopyProjectsAsync(Guid card, IReadOnlyDictionary<Guid, Guid> oldProjectOf, string? fromList = null, string? toList = null, CancellationToken ct = default) =>
        ChangeWhenThereAsync(card, v => (fromList is not null && toList is not null ? v.WithList(fromList, toList) : v).WithCopies(oldProjectOf), ct);

    public Task KeepForAsync(Guid card, Guid project, Guid now, CancellationToken ct = default) => ChangeWhenThereAsync(card, v => v.WithSame(project, now), ct);

    /// <summary>A card without any values gets no file for it.</summary>
    private Task ChangeWhenThereAsync(Guid card, Func<DeployVariables, DeployVariables> change, CancellationToken ct) => Task.Run(async () =>
    {
        if (store.Has(card))
        {
            await store.ChangeAsync(card, change, ct).ConfigureAwait(false);
        }
    }, ct);

    /// <summary>What an export of the card takes along: called with true, secret values go in clear.</summary>
    /// <param name="listOf">The key of the list that a project is in.</param>
    public async Task<Func<bool, DeployVariables>> ForExportAsync(Guid card, Func<Guid, string> listOf, IReadOnlyList<VariableProject> projects, CancellationToken ct = default)
    {
        DeployVariables all = (await store.ReadAsync(card, ct).ConfigureAwait(false)).OnlyFor([.. projects.Select(p => p.Id)]);
        SheetProject[] read = await Task.Run(() => projects.Select(p => new SheetProject(p, Scan(p, ct))).ToArray(), ct).ConfigureAwait(false);
        return withSecrets => VariableExport.Of(all, listOf, read, windows, Reveal, withSecrets);

        string? Reveal(StoredVariable stored)
        {
            try
            {
                return ValueOf(stored);
            }
            catch (DeployException)
            {
                return null; // another Windows user kept it; the server asks for it
            }
        }
    }

    // ---------------------------------------------------------------- Windows

    /// <summary>Windows' system variables. Apps in IIS get them only after IIS restarts.</summary>
    public async Task SetOfComputerAsync(IVariableCard card, IReadOnlyList<VariableWish> wishes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!card.IsConnected)
        {
            await card.ConnectAsync(ct).ConfigureAwait(false);
        }

        await iis.SetComputerVariablesAsync([.. wishes.Select(w => new VariableChange(w.Name, w.Value, w.IsSecret, clock.UtcNow))], ct).ConfigureAwait(false);
        NeedsRestart = true;
        await ForgetCarriedAsync(card, wishes, ct).ConfigureAwait(false);
    }

    public async Task SetOfUserAsync(IVariableCard card, IReadOnlyList<VariableWish> wishes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        await Task.Run(() =>
        {
            foreach (VariableWish wish in wishes)
            {
                ct.ThrowIfCancellationRequested();
                windows.SetOfUser(wish.Name, wish.Value ?? string.Empty);
            }
        }, ct).ConfigureAwait(false);
        await ForgetCarriedAsync(card, wishes, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComputerVariable>> ChangedOfComputerAsync(IVariableCard card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.IsConnected ? await iis.GetComputerVariablesAsync(ct).ConfigureAwait(false) : [];
    }

    public async Task PutBackAsync(string name, CancellationToken ct = default)
    {
        await iis.PutComputerVariableBackAsync(name, ct).ConfigureAwait(false);
        NeedsRestart = true;
    }

    public async Task RestartIisAsync(CancellationToken ct = default)
    {
        await iis.RestartIisAsync(ct).ConfigureAwait(false);
        NeedsRestart = false;
    }

    private static AppVariables Scan(VariableProject project, CancellationToken ct)
    {
        try
        {
            return AppVariableScan.Read(project.Kind, project.Source, project.Folder, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AppVariables([], new Dictionary<string, string>(), new Dictionary<string, string>(), [], project.Kind == DeployKind.Static, "Its files can't be read, so nothing was found.");
        }
    }

    private async Task ForgetCarriedAsync(IVariableCard card, IReadOnlyList<VariableWish> wishes, CancellationToken ct)
    {
        if ((await store.ReadAsync(card.Id, ct).ConfigureAwait(false)).Suggested.Any(s => s is { IsSecret: true, Value: not null } && wishes.Any(w => VariableRules.Same(w.Name, s.Name))))
        {
            await store.ChangeAsync(card.Id, v => wishes.Aggregate(v, (all, w) => all.WithoutCarriedSecret(w.Name)), ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<IisVariable>?> InIisAsync(IVariableCard card, VariableProject project, CancellationToken ct)
    {
        if (!card.IsConnected || project is not { IsDeployed: true, Kind: DeployKind.AspNetCore })
        {
            return null;
        }

        try
        {
            return await iis.GetVariablesAsync(project.Id, ct).ConfigureAwait(false);
        }
        catch (DeployException)
        {
            return null; // the window then shows what the card has
        }
    }

    private string ValueOf(StoredVariable stored)
    {
        if (!stored.IsSecret || stored.Protected is null)
        {
            return stored.Value ?? string.Empty;
        }

        try
        {
            return protector.Unprotect(stored.Protected);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new DeployException($"{stored.Name} was kept by another Windows user and can't be read. Set it again.");
        }
    }
}
