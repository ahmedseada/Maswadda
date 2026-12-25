using System.Globalization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Git;

/// <summary>Reads what git prints with <c>-z</c>, where names are never quoted.</summary>
public static partial class GitParsers
{
    /// <summary>A diff longer than this is cut: more lines help nobody and slow the window down.</summary>
    public const int MaxDiffLines = 5000;

    /// <summary>The fields of one commit, for <c>git log -z --decorate=full</c>.</summary>
    public const string LogFormat = "--format=%H%x1f%P%x1f%an%x1f%aI%x1f%D%x1f%s%x1f%b";

    /// <summary>"git status --porcelain=v2 --branch -z".</summary>
    public static GitStatus Status(string text, GitLocation location, GitOperation operation)
    {
        ArgumentNullException.ThrowIfNull(text);
        string? head = null, branch = null, upstream = null;
        int? ahead = null, behind = null;
        var staged = new List<GitFile>();
        var notStaged = new List<GitFile>();
        string[] entries = text.Split('\0');
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i].TrimStart('\n', '\r');
            if (entry.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                head = entry[13..] is var oid && oid.StartsWith('(') ? null : oid;
            }
            else if (entry.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = entry[14..] is "(detached)" ? null : entry[14..];
            }
            else if (entry.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = entry[18..];
            }
            else if (entry.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                string[] counts = entry[12..].Split(' ');
                ahead = int.Parse(counts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                behind = -int.Parse(counts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            }
            else if (entry.StartsWith("? ", StringComparison.Ordinal))
            {
                notStaged.Add(new GitFile(entry[2..], GitFileKind.Untracked));
            }
            else if (entry.StartsWith("u ", StringComparison.Ordinal) && entry.Split(' ', 11) is { Length: 11 } conflict)
            {
                notStaged.Add(new GitFile(conflict[10], GitFileKind.Conflict));
            }
            else if (entry.StartsWith("1 ", StringComparison.Ordinal) && entry.Split(' ', 9) is { Length: 9 } changed)
            {
                Add(changed[1], changed[8], null);
            }
            else if (entry.StartsWith("2 ", StringComparison.Ordinal) && entry.Split(' ', 10) is { Length: 10 } renamed && i + 1 < entries.Length)
            {
                Add(renamed[1], renamed[9], entries[++i]);
            }
        }

        return new GitStatus(location, head, branch, upstream, ahead, behind, operation, staged, notStaged);

        void Add(string letters, string path, string? oldPath)
        {
            if (letters[0] != '.')
            {
                staged.Add(File(letters[0], path, oldPath));
            }

            if (letters[1] != '.')
            {
                notStaged.Add(File(letters[1], path, oldPath));
            }
        }
    }

    /// <summary>"git diff-tree -r -z --name-status".</summary>
    public static IReadOnlyList<GitFile> NameStatus(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var files = new List<GitFile>();
        string[] entries = text.Split('\0');
        for (int i = 0; i + 1 < entries.Length; i++)
        {
            string letter = entries[i].Trim();
            if (letter.Length == 0)
            {
                continue;
            }

            string first = entries[++i];
            string? second = letter[0] is 'R' or 'C' && i + 1 < entries.Length ? entries[++i] : null;
            files.Add(File(letter[0], second ?? first, second is null ? null : first));
        }

        return files;
    }

    /// <summary>"git log -z --decorate=full" with <see cref="LogFormat"/>.</summary>
    public static IReadOnlyList<GitCommit> Log(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var commits = new List<GitCommit>();
        foreach (string entry in text.Split('\0'))
        {
            string[] fields = entry.TrimStart('\n', '\r').Split('\x1f', 7);
            if (fields.Length == 7)
            {
                commits.Add(new GitCommit(
                    fields[0],
                    fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    fields[2],
                    DateTimeOffset.TryParse(fields[3], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset date) ? date : default,
                    [.. fields[4].Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(Label).OfType<GitLabel>()],
                    fields[5],
                    fields[6].Trim()));
            }
        }

        return commits;
    }

    /// <summary>One file's unified diff. What comes before the first hunk is git's own description and is left out.</summary>
    public static GitDiff Diff(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<GitDiffLine>();
        int oldLine = 0, newLine = 0;
        bool inHunk = false;
        foreach (string line in text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                inHunk = false; // the other half of a rename, or a file that became a link
            }
            else if (HunkStart().Match(line) is { Success: true } hunk)
            {
                inHunk = true;
                oldLine = int.Parse(hunk.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                newLine = int.Parse(hunk.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
                lines.Add(new GitDiffLine(GitDiffLineKind.Heading, line));
            }
            else if (!inHunk)
            {
                if (line.StartsWith("Binary files ", StringComparison.Ordinal))
                {
                    return new GitDiff([], "This is not a text file, so its lines are not shown.");
                }
            }
            else
            {
                lines.Add(line.Length == 0 ? new GitDiffLine(GitDiffLineKind.Context, string.Empty, oldLine++, newLine++) : line[0] switch
                {
                    '+' => new GitDiffLine(GitDiffLineKind.Added, line[1..], null, newLine++),
                    '-' => new GitDiffLine(GitDiffLineKind.Removed, line[1..], oldLine++),
                    '\\' => new GitDiffLine(GitDiffLineKind.Heading, line[1..].Trim()),
                    ' ' => new GitDiffLine(GitDiffLineKind.Context, line[1..], oldLine++, newLine++),
                    _ => new GitDiffLine(GitDiffLineKind.Context, line) // a lone carriage return inside a line
                });
            }

            if (lines.Count >= MaxDiffLines)
            {
                return new GitDiff(lines, $"Only the first {MaxDiffLines:N0} lines are shown.");
            }
        }

        return new GitDiff(lines, lines.Count == 0 ? "No line changed: the file was only moved, is empty, or has other rights or line ends." : null);
    }

    /// <summary>A new file as a diff: every line was added.</summary>
    public static GitDiff NewFile(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string all = text.ReplaceLineEndings("\n");
        if (all.Length == 0)
        {
            return new GitDiff([], "This new file is empty.");
        }

        string[] lines = (all.EndsWith('\n') ? all[..^1] : all).Split('\n');
        return new GitDiff(
            [.. lines.Take(MaxDiffLines).Select((line, i) => new GitDiffLine(GitDiffLineKind.Added, line, null, i + 1))],
            lines.Length > MaxDiffLines ? $"Only the first {MaxDiffLines:N0} lines are shown." : null);
    }

    private static GitFile File(char letter, string path, string? oldPath) => letter switch
    {
        'A' or 'C' => new GitFile(path, GitFileKind.Added),
        'D' => new GitFile(path, GitFileKind.Deleted),
        'R' => new GitFile(path, GitFileKind.Renamed, oldPath),
        _ => new GitFile(path, GitFileKind.Modified)
    };

    private static GitLabel? Label(string name)
    {
        const string Current = "HEAD -> ";
        bool isCurrent = name.StartsWith(Current, StringComparison.Ordinal);
        string reference = isCurrent ? name[Current.Length..] : name;
        return reference switch
        {
            "HEAD" => new GitLabel("HEAD", GitLabelKind.Head),
            _ when After(reference, "refs/heads/") is { } branch => new GitLabel(branch, isCurrent ? GitLabelKind.CurrentBranch : GitLabelKind.Branch),
            _ when After(reference, "tag: refs/tags/") is { } tag => new GitLabel(tag, GitLabelKind.Tag),
            _ when After(reference, "refs/remotes/") is { } remote => remote.EndsWith("/HEAD", StringComparison.Ordinal) ? null : new GitLabel(remote, GitLabelKind.RemoteBranch),
            _ => null
        };
    }

    private static string? After(string text, string start) => text.StartsWith(start, StringComparison.Ordinal) ? text[start.Length..] : null;

    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkStart();
}
