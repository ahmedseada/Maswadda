using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Validation;

namespace Maswadda.Application.ClaudeCode;

/// <summary>A project file that fits a task.</summary>
/// <param name="RelativePath">Its path in the project, '/'-separated.</param>
/// <param name="Symbols">Names it declares that share words with the task.</param>
public sealed record ProjectFileMatch(string RelativePath, IReadOnlyList<string> Symbols);

/// <summary>The files found for a task.</summary>
/// <param name="Files">Best first.</param>
/// <param name="HasSearchWords">False when the task has no word to search for: code is searched by Latin words only.</param>
/// <param name="IsPartial">True when the project has more source files than are searched.</param>
public sealed record ProjectFileMatches(IReadOnlyList<ProjectFileMatch> Files, bool HasSearchWords, bool IsPartial);

/// <summary>
/// The few files of a project that fit a task, by the words they share: <see cref="IRepoFileList"/> lists them and
/// <see cref="SymbolFileIndex"/> ranks them. Reads only; files that usually hold keys or passwords are never read or named.
/// </summary>
public sealed class ProjectFileFinder(IRepoFileList files, IKeywordSearchPort keywords)
{
    public const int MaxResults = 6;
    private const int MaxListedFiles = 50_000;

    // Screens, styles and queries: a task can be about them, though they declare no code symbols.
    private static readonly string[] OtherExtensions =
        [".xaml", ".razor", ".cshtml", ".html", ".css", ".scss", ".sql", ".vue", ".svelte", ".ps1", ".php", ".rb", ".swift", ".c", ".h", ".cpp", ".hpp"];

    private static readonly string[] OtherSkippedFolders = ["packages", "artifacts", "build", "vendor"];

    /// <summary>Runs in the background. Cancelling returns at once.</summary>
    public Task<ProjectFileMatches> FindAsync(string root, string task, CancellationToken ct = default) =>
        SymbolFileIndex.Terms(task).Count == 0
            ? Task.FromResult(new ProjectFileMatches([], HasSearchWords: false, IsPartial: false))
            : Task.Run(() => FindCoreAsync(root, task, ct), ct).WaitAsync(ct);

    /// <summary>
    /// The project's files, '/'-separated, without build output, packages, tool folders and files that usually hold keys or passwords.
    /// </summary>
    public IEnumerable<string> List(string root) => ListAll(root).Where(MayBeOffered);

    /// <summary>
    /// The same project as source files, files left out because they usually hold keys or passwords, and how many files are neither.
    /// </summary>
    public (IReadOnlyList<string> Sources, IReadOnlyList<string> ForKeys, int Others) ListSources(string root)
    {
        var sources = new List<string>();
        var forKeys = new List<string>();
        int others = 0;
        foreach (string path in ListAll(root).Where(p => !IsInToolFolder(p)))
        {
            if (CredentialFileDetector.Detect(path) is not null)
            {
                forKeys.Add(path);
            }
            else if (SymbolFileIndex.CanParse(path) || OtherExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                sources.Add(path);
            }
            else
            {
                others++;
            }
        }

        return (sources, forKeys, others);
    }

    private IReadOnlyList<string> ListAll(string root)
    {
        // Tool folders at the top (.git, .claude and its worktrees, …) can hold whole copies of the project.
        IEnumerable<string> toolFolders = Directory.EnumerateDirectories(root, ".*").Select(d => Path.GetFileName(d));
        string[] skipped = [.. ProjectDetector.IgnoredDirectoryNames.Concat(OtherSkippedFolders).Concat(toolFolders).Distinct(StringComparer.OrdinalIgnoreCase)];
        return files.List(root, skipped, MaxListedFiles);
    }

    private async Task<ProjectFileMatches> FindCoreAsync(string root, string task, CancellationToken ct)
    {
        List<string> listed = [.. List(root)];
        ct.ThrowIfCancellationRequested();

        SymbolFileIndex index = SymbolFileIndex.Build(root, keywords, ct, listed, OtherExtensions);
        IReadOnlyList<CodeSearchHit> hits = await index.SearchAsync(task, MaxResults, ct).ConfigureAwait(false);
        return new ProjectFileMatches([.. hits.Select(h => new ProjectFileMatch(h.RelativePath, h.MatchedSymbols))], HasSearchWords: true, index.IsPartial);
    }

    private static bool MayBeOffered(string path) => !IsInToolFolder(path) && CredentialFileDetector.Detect(path) is null;

    private static bool IsInToolFolder(string path) => path.Split('/').SkipLast(1).Any(folder => folder.StartsWith('.'));
}
