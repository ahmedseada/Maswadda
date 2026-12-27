using System.IO.Enumeration;
using System.Security;
using Maswadda.Application.Git;
using Maswadda.Application.Services;
using Maswadda.Application.Validation;

namespace Maswadda.Application.Todos;

/// <summary>What was found in one file.</summary>
/// <param name="Path">From the folder on, with '/'.</param>
public sealed record TodoFile(string Path, IReadOnlyList<TodoHit> Hits);

/// <summary>How far a search is.</summary>
/// <param name="Total">Zero while the files are still being listed.</param>
public readonly record struct TodoProgress(int Read, int Total);

/// <summary>How a search ended.</summary>
/// <param name="Notice">What the user should know, or null.</param>
public sealed record TodoEnd(int Files, string? Notice = null);

/// <summary>
/// Reads the text files of a folder and gives the lines with the words. It writes nothing there. Git says which files the project ignores;
/// without Git the usual folders of build output and packages are left out.
/// </summary>
/// <param name="git">A runner that allows "git ls-files".</param>
public sealed class TodoScanner(ISandboxedCommandRunner git)
{
    public const long MaxFileBytes = 2L * 1024 * 1024;
    public const int MaxFiles = 200_000;
    public const int MaxHits = 10_000;

    private const int MaxOutput = 40_000_000;
    private const int MaxNested = 200;

    /// <summary>Never read, also when they are part of the repository.</summary>
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "node_modules" };

    // A file that is only in the cloud: reading it would download it.
    private const FileAttributes NotHere = FileAttributes.Offline | FileAttributes.Device | (FileAttributes)0x400000 | (FileAttributes)0x40000;

    /// <summary>Runs in the background. <paramref name="found"/> is called on another thread, file by file in the order of their paths.</summary>
    public Task<TodoEnd> ScanAsync(string folder, IReadOnlyList<string> words, Action<TodoFile> found, Action<TodoProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => ScanCoreAsync(folder, new TodoWords(words), found, progress, ct), ct);

    private async Task<TodoEnd> ScanCoreAsync(string folder, TodoWords words, Action<TodoFile> found, Action<TodoProgress>? progress, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
        {
            return new TodoEnd(0, "This folder is not there: it was moved, renamed or deleted.");
        }

        List<string> notices = [];
        List<string> files = [];
        int nested = 0;
        var folders = new Queue<string>([string.Empty]);
        while (folders.TryDequeue(out string? part) && files.Count < MaxFiles)
        {
            // A repository inside the folder has its own rules.
            IReadOnlyList<string>? listed = await ListAsync(Path.Combine(folder, part), ct).ConfigureAwait(false);
            if (listed is null)
            {
                notices.Add("Git is not there, so .gitignore was not read. Build output and packages are left out.");
                files.AddRange(Walk(Path.Combine(folder, part), ct).Select(f => part + f));
                continue;
            }

            foreach (string path in listed.Select(p => part + p))
            {
                ct.ThrowIfCancellationRequested();
                if (path.TrimEnd('/').Split('/').Any(Never.Contains))
                {
                    continue;
                }

                bool isFolder = IsFolder(Path.Combine(folder, path));
                if (path.EndsWith('/') || isFolder)
                {
                    if (isFolder && ++nested <= MaxNested)
                    {
                        folders.Enqueue(path.TrimEnd('/') + "/");
                    }
                }
                else
                {
                    files.Add(path);
                }
            }
        }

        string[] ordered = [.. files.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(MaxFiles)];
        if (files.Count >= MaxFiles || nested > MaxNested)
        {
            notices.Add($"Only the first {ordered.Length:N0} files were read. Choose a smaller folder for the rest.");
        }

        int read = 0;
        int hits = 0;
        int tooBig = 0;
        progress?.Invoke(new TodoProgress(0, ordered.Length));
        try
        {
            foreach (TodoFile? file in ordered.AsParallel().AsOrdered().WithCancellation(ct).WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 2, 1, 4))
                         .WithMergeOptions(ParallelMergeOptions.NotBuffered).Select(Read))
            {
                if (file is null)
                {
                    continue;
                }

                TodoFile shown = hits + file.Hits.Count <= MaxHits ? file : file with { Hits = [.. file.Hits.Take(MaxHits - hits)] };
                hits += shown.Hits.Count;
                if (shown.Hits.Count > 0)
                {
                    found(shown);
                }

                if (hits == MaxHits)
                {
                    notices.Add($"Only the first {MaxHits:N0} are shown. Choose a smaller folder or other words for the rest.");
                    break;
                }
            }
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions is [OperationCanceledException, ..])
        {
            throw new OperationCanceledException(ct);
        }

        if (tooBig > 0)
        {
            notices.Add($"{tooBig:N0} {(tooBig == 1 ? "file is" : "files are")} larger than {MaxFileBytes / 1024 / 1024} MB and {(tooBig == 1 ? "was" : "were")} not read.");
        }

        return new TodoEnd(read, notices.Count == 0 ? null : string.Join(" ", notices.Distinct()));

        TodoFile? Read(string path)
        {
            TodoFile? file = null;
            string full = Path.Combine(folder, path);
            if (IsReadable(full))
            {
                TextFileRead text = TextFile.Read(full, MaxFileBytes, ct);
                if (text.Problem == TextFileProblem.TooBig)
                {
                    Interlocked.Increment(ref tooBig);
                }
                else if (text.Problem == TextFileProblem.None && words.Find(text.Text) is { Count: > 0 } lines)
                {
                    file = new TodoFile(path, lines);
                }
            }

            progress?.Invoke(new TodoProgress(Interlocked.Increment(ref read), ordered.Length));
            return file;
        }
    }

    /// <summary>The files of a folder that .gitignore does not name, with '/'; a repository inside it ends with '/'. Null when Git is not there.</summary>
    private async Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct)
    {
        SandboxRunResult own = await GitAsync(folder, null, ct).ConfigureAwait(false);
        if (own.WasRefused)
        {
            return null;
        }

        IReadOnlyList<string> files = Paths(own);
        if (own.Succeeded && !own.OutputTruncated && files.Count > 0)
        {
            return files;
        }

        // No repository, or a folder that the repository around it ignores: an empty repository in the temp folder reads its .gitignore.
        string empty = Path.Combine(Path.GetTempPath(), $"maswadda-todo-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(empty, "objects"));
            Directory.CreateDirectory(Path.Combine(empty, "refs"));
            await File.WriteAllTextAsync(Path.Combine(empty, "HEAD"), "ref: refs/heads/main\n", ct).ConfigureAwait(false);
            SandboxRunResult plain = await GitAsync(folder, empty, ct).ConfigureAwait(false);
            return plain.Succeeded && !plain.OutputTruncated ? Paths(plain) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(empty, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows clears its temp folder.
            }
        }
    }

    private async Task<SandboxRunResult> GitAsync(string folder, string? repository, CancellationToken ct)
    {
        var environment = new Dictionary<string, string>(GitOutput.Quiet);
        if (repository is not null)
        {
            environment["GIT_DIR"] = repository;
            environment["GIT_WORK_TREE"] = folder;
        }

        var command = new SandboxCommand("git", [.. GitOutput.Safe, "-c", "core.longpaths=true", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], folder)
        {
            Timeout = TimeSpan.FromMinutes(2),
            MaxOutputChars = MaxOutput,
            ExtraEnvironment = environment
        };
        SandboxRunResult result = await git.RunAsync(command, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    private static IReadOnlyList<string> Paths(SandboxRunResult result) =>
        [.. GitOutput.WithoutWarnings(result.Output).Split('\0').Select(p => p.Trim('\n', '\r')).Where(p => p.Length > 0 && !p.Contains('\n'))];

    private static IEnumerable<string> Walk(string folder, CancellationToken ct)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Device };
        var files = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => Path.GetRelativePath(folder, e.ToFullPath()).Replace('\\', '/'), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 && !ProjectDetector.IgnoredDirectoryNames.Contains(e.FileName.ToString())
        };
        foreach (string file in files.Take(MaxFiles))
        {
            ct.ThrowIfCancellationRequested();
            yield return file;
        }
    }

    private static bool IsFolder(string path)
    {
        try
        {
            // A link to a folder is not followed: it can lead out of the folder, or back into it.
            return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsReadable(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & (NotHere | FileAttributes.Directory)) == 0 && ((attributes & FileAttributes.ReparsePoint) == 0 || new FileInfo(path).LinkTarget is null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
