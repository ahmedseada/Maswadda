namespace Maswadda.Application.Deploy;

public interface IPublishFolder
{
    /// <summary>Why the project's published files can't go to root\name; null when they can. Reads the disk: call it in the background.</summary>
    string? ProblemOf(string root, string name, Guid projectId, string source);
    /// <summary>Puts a copy of the version there in place of the one before. After a failure or a cancel the old files are still there.</summary>
    Task PutAsync(string from, string root, string name, Guid projectId, string source, IProgress<string>? steps = null, CancellationToken ct = default);
    /// <summary>Renames the project's folder, when Maswadda filled it itself. False when it was left alone.</summary>
    Task<bool> RenameAsync(string root, string oldName, string newName, Guid projectId, CancellationToken ct = default);
    /// <summary>What <see cref="RemoveAsync"/> would delete, or why it would not; null when nothing is there. Reads the disk: call it in the background.</summary>
    ClearableFolder? Look(string root, string name, Guid projectId, string source, CancellationToken ct = default);
    /// <summary>Deletes root\name, when Maswadda filled it for the project and nobody changed it since. The root always stays.</summary>
    /// <returns>False when nothing was there.</returns>
    /// <exception cref="DeployException">The folder stays, with the reason.</exception>
    Task<bool> RemoveAsync(string root, string name, Guid projectId, string source, CancellationToken ct = default);
}
