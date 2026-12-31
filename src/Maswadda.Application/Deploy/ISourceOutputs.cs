namespace Maswadda.Application.Deploy;

/// <summary>A folder with published files that the user wants to be rid of.</summary>
/// <param name="WhyStays">Null when it can go; otherwise why it is left alone, for the user.</param>
public sealed record ClearableFolder(string Path, int Files, long Bytes, string? WhyStays = null);

/// <summary>What builds and publishes left in the folder of a project's source. The source itself is never touched.</summary>
public interface ISourceOutputs
{
    /// <summary>The folders with published files in the project's own folder; what could be source has a reason to stay.</summary>
    /// <exception cref="DeployException">The project can't be read, with the reason.</exception>
    Task<IReadOnlyList<ClearableFolder>> FindAsync(string source, CancellationToken ct = default);

    /// <summary>Looks at the folder again and puts it into the Recycle Bin.</summary>
    /// <returns>False when it is not there any more.</returns>
    /// <exception cref="DeployException">It stays, with the reason.</exception>
    Task<bool> RecycleAsync(string source, string folder, CancellationToken ct = default);
}

/// <summary>The Recycle Bin of Windows.</summary>
public interface IRecycleBin
{
    /// <summary>Puts the folder there, or leaves it where it is; it never deletes for good.</summary>
    /// <exception cref="DeployException">The folder stays, with the reason.</exception>
    void Put(string folder);
}
