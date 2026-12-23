using System.IO;

namespace Maswadda.App.Terminal;

/// <summary>
/// Finds the current git branch of a folder by reading <c>.git/HEAD</c> directly: no git.exe process, so it is
/// cheap enough to run on every prompt. Handles linked worktrees and submodules (a <c>.git</c> file holding
/// <c>gitdir: ...</c>) and detached HEADs (short commit id).
/// </summary>
public static class GitBranchResolver
{
    private const int MaxDepth = 64;

    /// <summary>The git directory (the folder that holds HEAD) for <paramref name="directory"/>, or null outside a repo.</summary>
    public static string? FindGitDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        try
        {
            var current = new DirectoryInfo(directory);
            for (int depth = 0; current is not null && depth < MaxDepth; depth++, current = current.Parent)
            {
                string dotGit = Path.Combine(current.FullName, ".git");
                if (Directory.Exists(dotGit))
                {
                    return File.Exists(Path.Combine(dotGit, "HEAD")) ? dotGit : null;
                }

                if (File.Exists(dotGit))
                {
                    return ReadGitDirFile(dotGit, current.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Unreadable folder: treat as outside a repository.
        }

        return null;
    }

    /// <summary>
    /// The branch checked out in the repository containing <paramref name="directory"/>: the branch name, or the
    /// first 7 characters of the commit for a detached HEAD. Null outside a repository or when HEAD is unreadable.
    /// </summary>
    public static string? TryGetBranch(string? directory)
    {
        string? gitDir = FindGitDirectory(directory);
        if (gitDir is null)
        {
            return null;
        }

        try
        {
            string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
            return ParseHead(head);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Parses the contents of a HEAD file.</summary>
    public static string? ParseHead(string? head)
    {
        if (string.IsNullOrWhiteSpace(head))
        {
            return null;
        }

        head = head.Trim();
        if (head.StartsWith("ref:", StringComparison.Ordinal))
        {
            string reference = head["ref:".Length..].Trim();
            const string heads = "refs/heads/";
            return reference.StartsWith(heads, StringComparison.Ordinal) ? reference[heads.Length..] : reference;
        }

        if (head.Length >= 7 && head.All(Uri.IsHexDigit))
        {
            return head[..7];
        }

        return null;
    }

    private static string? ReadGitDirFile(string dotGitFile, string repositoryRoot)
    {
        foreach (string line in File.ReadLines(dotGitFile))
        {
            if (!line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string target = line["gitdir:".Length..].Trim();
            if (target.Length == 0)
            {
                return null;
            }

            string full = Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(repositoryRoot, target));
            return File.Exists(Path.Combine(full, "HEAD")) ? full : null;
        }

        return null;
    }
}
