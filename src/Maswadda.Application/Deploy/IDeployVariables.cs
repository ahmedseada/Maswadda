namespace Maswadda.Application.Deploy;

/// <summary>A project of a Deploy card, as far as its environment variables need it.</summary>
/// <param name="Source">Its folder or file; empty when it is not on this computer.</param>
/// <param name="Folder">The published files of the version that is deployed or would be; null when there are none.</param>
/// <param name="Environment">What that version was published for.</param>
/// <param name="IsDeployed">It is at its place in the IIS of this computer.</param>
/// <param name="Pool">The pool it runs in; null when IIS is not known.</param>
public sealed record VariableProject(Guid Id, string Name, DeployKind Kind, string Source, string? Folder, string Environment, bool IsDeployed, IisPool? Pool = null);

/// <summary>What the variables need of a Deploy card. The card implements it. <see cref="ConnectAsync"/> and <see cref="ChangeAsync"/> are called from any thread.</summary>
public interface IVariableCard
{
    Guid Id { get; }

    /// <summary>The key of the card's list of values, for a card that has several later; "" for a card with one.</summary>
    string List { get; }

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
    /// Before a deploy and before IIS is changed. It shows the window only when a version needs a variable that has no value yet and
    /// was not asked for.
    /// </summary>
    /// <returns>What goes into <see cref="DeployRequest.Variables"/> of each project; null when the user cancels the deploy.</returns>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>>?> BeforeDeployAsync(IVariableCard card, IReadOnlyCollection<Guid> projects, CancellationToken ct = default);

    /// <summary>What goes into <see cref="PublishRequest.Variables"/>.</summary>
    Task<IReadOnlyList<VariableChange>> ForBuildAsync(IVariableCard card, Guid project, CancellationToken ct = default);

    /// <summary>After a card was copied, with the old project of each new one. The app does it by itself; asked again it does nothing.</summary>
    Task CopyAsync(Guid from, Guid to, IReadOnlyDictionary<Guid, Guid> oldProjectOf, CancellationToken ct = default);
}
