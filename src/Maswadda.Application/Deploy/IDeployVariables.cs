namespace Maswadda.Application.Deploy;

/// <summary>A project of a Deploy card, as far as its environment variables need it.</summary>
/// <param name="Source">Its folder or file; empty when it is not on this computer.</param>
/// <param name="Folder">The published files of the version that is deployed or would be; null when there are none.</param>
/// <param name="Environment">What that version was published for.</param>
/// <param name="IsDeployed">It is at its place in the IIS of this computer; before IIS was asked: it probably is.</param>
/// <param name="Pool">The pool it runs in; null when IIS is not known.</param>
public sealed record VariableProject(Guid Id, string Name, DeployKind Kind, string Source, string? Folder, string Environment, bool IsDeployed, IisPool? Pool = null)
{
    /// <summary>The files of the version that runs, when <see cref="Folder"/> is a newer one.</summary>
    public string? LiveFolder { get; init; }

    /// <summary>What else runs in its pool, by its name on a card or its place in IIS.</summary>
    public IReadOnlyList<string> PoolMates { get; init; } = [];
}

/// <summary>What the variables need of a Deploy card. The card implements it. <see cref="ConnectAsync"/> and <see cref="ChangeAsync"/> are called from any thread.</summary>
public interface IVariableCard
{
    Guid Id { get; }

    /// <summary>The key of one list of the card, see <see cref="DeployVariables.KeyOf"/>. It stays the same when the card shows another list.</summary>
    string List { get; }

    /// <summary>The projects of that list. It can be asked on any thread.</summary>
    IReadOnlyList<VariableProject> Projects { get; }

    bool IsConnected { get; }

    /// <summary>All websites of IIS that run, also those of nobody's card: they stop when IIS restarts.</summary>
    IReadOnlyList<string> Websites { get; }

    /// <summary>Asks Windows for the administrator helper. It throws a <see cref="DeployException"/> when the user says no.</summary>
    Task ConnectAsync(CancellationToken ct);

    /// <summary>Runs a change of an installed project as the card runs its own ones, so that its row shows it, and keeps the status it returns.</summary>
    Task<VariableResult> ChangeAsync(Guid project, Func<CancellationToken, Task<VariableResult>> change, CancellationToken ct);
}

/// <summary>The environment variables of Deploy cards: everything a card calls.</summary>
public interface IDeployVariables
{
    /// <summary>Opens the window for all projects of the card, or for one. It scans by itself.</summary>
    Task OpenAsync(IVariableCard card, Guid? project = null);

    /// <summary>
    /// Before a deploy, before its publish too, and before IIS is changed: once for all projects. It shows the window only when a version needs a variable that has no value yet and
    /// was not asked for.
    /// </summary>
    /// <returns>What each project would get now; null when the user cancels the deploy.</returns>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>>?> BeforeDeployAsync(IVariableCard card, IReadOnlyCollection<Guid> projects, CancellationToken ct = default);

    /// <summary>What goes into <see cref="DeployRequest.Variables"/>, right before the deploy. It never asks.</summary>
    Task<IReadOnlyList<VariableChange>> ForDeployAsync(IVariableCard card, Guid project, CancellationToken ct = default);

    /// <summary>In place of a deploy when the version runs already: brings to IIS what it would bring and what is not there. It never asks.</summary>
    /// <returns>One for each variable that was missing or different; empty when there was nothing to do.</returns>
    Task<IReadOnlyList<WishResult>> BringAsync(IVariableCard card, Guid project, CancellationToken ct = default);

    /// <summary>What goes into <see cref="PublishRequest.Variables"/>.</summary>
    Task<IReadOnlyList<VariableChange>> ForBuildAsync(IVariableCard card, Guid project, CancellationToken ct = default);

    /// <summary>After a card was copied, with the old project of each new one. The app does it by itself; asked again it does nothing.</summary>
    Task CopyAsync(Guid from, Guid to, IReadOnlyDictionary<Guid, Guid> oldProjectOf, CancellationToken ct = default);

    /// <summary>After projects were duplicated on a card, with the old one of each new one.</summary>
    /// <param name="fromList">With <paramref name="toList"/>: a whole list was duplicated, so its card values go along.</param>
    Task CopyProjectsAsync(Guid card, IReadOnlyDictionary<Guid, Guid> oldProjectOf, string? fromList = null, string? toList = null, CancellationToken ct = default);

    /// <summary>Before a project of the card gets another id: its values are there under both.</summary>
    Task KeepForAsync(Guid card, Guid project, Guid now, CancellationToken ct = default);
}
