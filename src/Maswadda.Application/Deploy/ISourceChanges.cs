namespace Maswadda.Application.Deploy;

/// <summary>The files of a project that were saved after a moment.</summary>
/// <param name="Count">How many; at least so many when <paramref name="IsMore"/>.</param>
/// <param name="Some">The names of the newest ones, newest first.</param>
/// <param name="IsMore">Not everything was looked at, because the project is very large.</param>
public sealed record SourceChanges(int Count, IReadOnlyList<string> Some, bool IsMore = false)
{
    public static SourceChanges None { get; } = new(0, []);
}

/// <summary>Says what was changed in a project since it was published. It only compares the times of files: nothing is built or opened but project files.</summary>
public interface ISourceChanges
{
    /// <summary>
    /// Counts the files of a project, and of the .NET projects that it refers to, that were saved after <paramref name="since"/>. What builds
    /// make, packages and hidden folders do not count. A file that was only deleted is not seen.
    /// </summary>
    /// <returns>Null when it can't be known.</returns>
    Task<SourceChanges?> FindAsync(string source, DateTimeOffset since, CancellationToken ct = default);
}
