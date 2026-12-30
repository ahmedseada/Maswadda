namespace Maswadda.Application.Deploy;

/// <summary>The Deploy cards of a pad, for whoever publishes into them. First <see cref="ChooseAsync"/>, then
/// <see cref="ProjectIdAsync"/>, then the files are written under both ids, and <see cref="AddVersionAsync"/> comes last.</summary>
public interface IDeployCards
{
    /// <summary>The pad's Deploy card: the only one, a new one beside <paramref name="nearCardId"/> when there is none, or
    /// the one the user picks when there are several. Null when the user picks none.</summary>
    Task<Guid?> ChooseAsync(Guid boardId, Guid nearCardId, CancellationToken ct);

    /// <summary>The id of the card's project with this source, or a new id when the card has none yet.</summary>
    Task<Guid> ProjectIdAsync(Guid boardId, Guid cardId, string source, CancellationToken ct);

    /// <summary>The environment variables that the project's build gets, see <see cref="PublishRequest.Variables"/>. It never asks.</summary>
    /// <param name="project">As it would be added; one that is on the card already keeps what it has there.</param>
    Task<IReadOnlyList<VariableChange>> BuildVariablesAsync(Guid cardId, DeployProject project, CancellationToken ct) => Task.FromResult<IReadOnlyList<VariableChange>>([]);

    /// <summary>Adds a version whose files are already there. A project with the same source is updated and keeps its id,
    /// its target and its other versions; otherwise <paramref name="project"/> is added.</summary>
    Task AddVersionAsync(Guid boardId, Guid cardId, DeployProject project, DeployVersion version, CancellationToken ct);

    /// <summary>Puts a copy of the added version into the project's publish folder, when it has one.</summary>
    /// <returns>Why it is not there, for the user; null when all is well. The version is on the card in any case.</returns>
    Task<string?> CopyToFolderAsync(Guid cardId, Guid projectId, DeployVersion version, IProgress<string> steps, CancellationToken ct) => Task.FromResult<string?>(null);
}
