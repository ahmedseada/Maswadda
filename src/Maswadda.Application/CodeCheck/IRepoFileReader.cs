namespace Maswadda.Application.CodeCheck;

/// <summary>Outcome of resolving a path from a stack trace or text against the linked repo folders.</summary>
public sealed record RepoPathResolution(
    string RequestedPath,
    string? FullPath,
    string? LinkedFolder,
    string? RelativePath,
    string? Problem)
{
    public bool Found => FullPath is not null && Problem is null;

    public static RepoPathResolution NotFound(string requested, string problem) => new(requested, null, null, null, problem);
}

/// <summary>Lines read around a focus line of a file inside a linked folder.</summary>
public sealed record RepoFileExcerpt(
    string FullPath,
    int StartLine,
    IReadOnlyList<string> Lines,
    int TotalLines,
    string? Problem)
{
    public bool Succeeded => Problem is null;
}

/// <summary>
/// READ-ONLY access to source files, restricted to the pad's linked folders (Folder shortcut cards or folders added in the
/// Checker). Implementations must refuse any path that resolves outside those folders: "..", absolute paths elsewhere,
/// symbolic links or junctions that point outside, device paths and alternate data streams. They never write.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent E2 builds a sandboxed repo tool for the MCP server; unify both behind one read-only file sandbox
/// (same root checks, ignore list and size caps) when the branches merge.
/// </remarks>
public interface IRepoFileReader
{
    /// <summary>
    /// Finds <paramref name="requestedPath"/> (absolute, relative, or a path from another machine such as a CI agent) inside
    /// <paramref name="linkedFolders"/>. A path outside them is matched by its trailing segments, never opened directly.
    /// </summary>
    RepoPathResolution Resolve(string requestedPath, IReadOnlyList<string> linkedFolders);

    /// <summary>
    /// Reads up to <paramref name="contextLines"/> lines either side of <paramref name="focusLine"/> (or the first lines when
    /// it is null). Re-checks that <paramref name="fullPath"/> is inside <paramref name="linkedFolders"/> before opening it.
    /// </summary>
    RepoFileExcerpt ReadExcerpt(string fullPath, IReadOnlyList<string> linkedFolders, int? focusLine, int contextLines = 8);
}
