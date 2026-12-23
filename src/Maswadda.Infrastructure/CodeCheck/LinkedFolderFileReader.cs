using System.Text;
using Maswadda.Application.CodeCheck;

namespace Maswadda.Infrastructure.CodeCheck;

/// <summary>
/// READ-ONLY, folder-restricted implementation of <see cref="IRepoFileReader"/>. Every path is normalized and must stay
/// inside one of the linked folders after "..", symbolic links and junctions are resolved; device paths and alternate data
/// streams are refused. Files are opened for reading only (shared, never locked for writing) and capped at 2 MB.
/// </summary>
/// <remarks>WAVE2-MERGE: unify with agent E2's sandboxed repo tool (one read-only sandbox for MCP and the Checker).</remarks>
public sealed class LinkedFolderFileReader : IRepoFileReader
{
    public const long MaxFileBytes = 2L * 1024 * 1024;
    private const int MaxScannedEntries = 60_000;
    private const int MaxDepth = 16;
    private static readonly TimeSpan IndexLifetime = TimeSpan.FromSeconds(60);

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", ".vscode", ".idea", "node_modules", "target", "dist", "build", "out", "__pycache__",
        ".venv", "venv", "env", "packages", ".next", ".nuget", "TestResults", ".pytest_cache", ".mypy_cache", ".gradle",
        ".angular", "coverage", ".tox"
    };

    private readonly object _indexGate = new();
    private readonly Dictionary<string, (DateTimeOffset BuiltAt, Dictionary<string, List<string>> ByName)> _indexes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public RepoPathResolution Resolve(string requestedPath, IReadOnlyList<string> linkedFolders)
    {
        string requested = requestedPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(requested))
        {
            return RepoPathResolution.NotFound(requested, "Empty path.");
        }

        IReadOnlyList<string> roots = NormalizeRoots(linkedFolders);
        if (roots.Count == 0)
        {
            return RepoPathResolution.NotFound(
                requested,
                "No linked folder. Add a Folder shortcut card for the repo to this pad, or use \"Add folder\" in the Checker.");
        }

        string path = StackTraceParser.NormalizePath(requested);
        if (IsForbiddenSyntax(path, out string forbidden))
        {
            return RepoPathResolution.NotFound(requested, forbidden);
        }

        string[] segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s != ".")
            .ToArray();
        if (segments.Length == 0)
        {
            return RepoPathResolution.NotFound(requested, "Empty path.");
        }

        if (Path.IsPathRooted(path))
        {
            // An absolute path: open it only when it is inside a linked folder; otherwise (another machine, a CI agent or
            // a container) match it by its trailing segments below.
            if (Path.IsPathFullyQualified(path) && SafeFullPath(path) is { } full && FindContainingRoot(full, roots) is { } root
                && File.Exists(full))
            {
                return IsRealPathInside(full, root, roots)
                    ? Found(requested, full, root)
                    : RepoPathResolution.NotFound(requested, "Refused: a link in this path points outside the linked folders.");
            }

            segments = segments
                .Select(s => s.Length >= 2 && s[1] == ':' ? s[2..] : s)
                .Where(s => s.Length > 0 && s != "..")
                .ToArray();
        }
        else
        {
            foreach (string root in roots)
            {
                string? candidate = SafeFullPath(Path.Combine(root, path));
                if (candidate is null)
                {
                    continue;
                }

                if (!IsInside(candidate, root))
                {
                    return RepoPathResolution.NotFound(requested, "Refused: the path leaves the linked folder (\"..\").");
                }

                if (File.Exists(candidate))
                {
                    return IsRealPathInside(candidate, root, roots)
                        ? Found(requested, candidate, root)
                        : RepoPathResolution.NotFound(requested, "Refused: a link in this path points outside the linked folders.");
                }
            }

            if (segments.Contains(".."))
            {
                return RepoPathResolution.NotFound(requested, $"Not found in {DescribeRoots(roots)}.");
            }
        }

        if (segments.Length == 0)
        {
            return RepoPathResolution.NotFound(requested, $"Not found in {DescribeRoots(roots)}.");
        }

        (string Full, string Root)? best = FindBySuffix(segments, roots);
        return best is { } hit
            ? Found(requested, hit.Full, hit.Root)
            : RepoPathResolution.NotFound(requested, $"Not found in {DescribeRoots(roots)}.");
    }

    /// <inheritdoc />
    public RepoFileExcerpt ReadExcerpt(string fullPath, IReadOnlyList<string> linkedFolders, int? focusLine, int contextLines = 8)
    {
        IReadOnlyList<string> roots = NormalizeRoots(linkedFolders);
        string path = fullPath ?? string.Empty;
        if (IsForbiddenSyntax(path, out string forbidden))
        {
            return Failed(path, forbidden);
        }

        string? full = SafeFullPath(path);
        if (full is null || !Path.IsPathFullyQualified(full))
        {
            return Failed(path, "Refused: not a valid absolute path.");
        }

        string? root = FindContainingRoot(full, roots);
        if (root is null)
        {
            return Failed(full, "Refused: the file is outside the linked folders.");
        }

        if (!IsRealPathInside(full, root, roots))
        {
            return Failed(full, "Refused: a link in this path points outside the linked folders.");
        }

        try
        {
            var info = new FileInfo(full);
            if (!info.Exists)
            {
                return Failed(full, "File not found.");
            }

            if (info.Length > MaxFileBytes)
            {
                return Failed(full, $"File is larger than {MaxFileBytes / (1024 * 1024)} MB; not read.");
            }

            byte[] bytes;
            using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n == 0)
                    {
                        break;
                    }

                    read += n;
                }

                if (read < bytes.Length)
                {
                    Array.Resize(ref bytes, read);
                }
            }

            if (LooksBinary(bytes))
            {
                return Failed(full, "Binary file; not read.");
            }

            string text = DecodeText(bytes);
            string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            int total = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
            if (total == 0)
            {
                return new RepoFileExcerpt(full, 1, [], 0, null);
            }

            int context = Math.Clamp(contextLines, 0, 200);
            int start;
            int end;
            if (focusLine is int focus)
            {
                int f = Math.Clamp(focus, 1, total);
                start = Math.Max(1, f - context);
                end = Math.Min(total, f + context);
            }
            else
            {
                start = 1;
                end = Math.Min(total, Math.Max(context * 2 + 1, 40));
            }

            return new RepoFileExcerpt(full, start, lines[(start - 1)..end], total, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Failed(full, $"Could not read the file: {ex.Message}");
        }
    }

    /// <summary>Normalized, existing linked folders without trailing separators (duplicates removed).</summary>
    public static IReadOnlyList<string> NormalizeRoots(IReadOnlyList<string>? linkedFolders)
    {
        if (linkedFolders is null || linkedFolders.Count == 0)
        {
            return [];
        }

        var roots = new List<string>();
        foreach (string folder in linkedFolders)
        {
            if (string.IsNullOrWhiteSpace(folder) || IsForbiddenSyntax(folder, out _))
            {
                continue;
            }

            string? full = SafeFullPath(folder.Trim().Trim('"'));
            if (full is null || !Path.IsPathFullyQualified(full) || !Directory.Exists(full))
            {
                continue;
            }

            full = Path.TrimEndingDirectorySeparator(full);
            if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(full);
            }
        }

        return roots;
    }

    /// <summary>True when <paramref name="fullPath"/> equals <paramref name="root"/> or lies below it (string check, no I/O).</summary>
    public static bool IsInside(string fullPath, string root)
    {
        string r = Path.TrimEndingDirectorySeparator(root);
        string p = Path.TrimEndingDirectorySeparator(fullPath);
        return string.Equals(p, r, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(r + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static RepoPathResolution Found(string requested, string full, string root) =>
        new(requested, full, root, Path.GetRelativePath(root, full).Replace('\\', '/'), null);

    private static RepoFileExcerpt Failed(string path, string problem) => new(path, 1, [], 0, problem);

    private static string DescribeRoots(IReadOnlyList<string> roots) =>
        roots.Count == 1 ? $"the linked folder {roots[0]}" : $"the {roots.Count} linked folders";

    private static bool IsForbiddenSyntax(string path, out string reason)
    {
        if (path.IndexOf('\0') >= 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            reason = "Refused: the path contains invalid characters.";
            return true;
        }

        string p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)
            || p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            reason = "Refused: device paths are not allowed.";
            return true;
        }

        // A colon anywhere but after a drive letter selects an NTFS alternate data stream (or is a URL).
        if (path.Length > 2 && path.IndexOf(':', 2) >= 0)
        {
            reason = "Refused: alternate data streams and URLs are not allowed.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static string? SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string? FindContainingRoot(string fullPath, IReadOnlyList<string> roots) =>
        roots.Where(r => IsInside(fullPath, r)).OrderByDescending(r => r.Length).FirstOrDefault();

    /// <summary>Walks from the file up to its root and refuses any symbolic link or junction whose target leaves the roots.</summary>
    private static bool IsRealPathInside(string fullPath, string root, IReadOnlyList<string> roots)
    {
        try
        {
            FileSystemInfo? current = new FileInfo(fullPath);
            while (current is not null && IsInside(current.FullName, root)
                   && !string.Equals(Path.TrimEndingDirectorySeparator(current.FullName), root, StringComparison.OrdinalIgnoreCase))
            {
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    // Cloud placeholders (OneDrive) are reparse points but not links: they resolve to null and are fine.
                    FileSystemInfo? target = current.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is not null && FindContainingRoot(Path.GetFullPath(target.FullName), roots) is null)
                    {
                        return false;
                    }
                }

                current = current is FileInfo file ? file.Directory : ((DirectoryInfo)current).Parent;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private (string Full, string Root)? FindBySuffix(string[] segments, IReadOnlyList<string> roots)
    {
        // Fast path: the longest trailing part of the path that exists directly under a root.
        for (int take = segments.Length; take >= 1; take--)
        {
            string relative = Path.Combine(segments[^take..]);
            foreach (string root in roots)
            {
                string? candidate = SafeFullPath(Path.Combine(root, relative));
                if (candidate is not null && IsInside(candidate, root) && File.Exists(candidate) && IsRealPathInside(candidate, root, roots))
                {
                    return (candidate, root);
                }
            }

            if (take == 1)
            {
                break;
            }
        }

        // Slow path: search the folders by file name and keep the candidate sharing the most trailing segments.
        string fileName = segments[^1];
        (string Full, string Root, int Score, int Depth)? best = null;
        foreach (string root in roots)
        {
            foreach (string candidate in GetIndex(root).GetValueOrDefault(fileName) ?? [])
            {
                string[] candidateSegments = Path.GetRelativePath(root, candidate).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
                int score = 0;
                while (score < segments.Length && score < candidateSegments.Length
                       && string.Equals(segments[^(score + 1)], candidateSegments[^(score + 1)], StringComparison.OrdinalIgnoreCase))
                {
                    score++;
                }

                if (score == 0 || !IsRealPathInside(candidate, root, roots))
                {
                    continue;
                }

                if (best is null || score > best.Value.Score || (score == best.Value.Score && candidateSegments.Length < best.Value.Depth))
                {
                    best = (candidate, root, score, candidateSegments.Length);
                }
            }
        }

        return best is { } b ? (b.Full, b.Root) : null;
    }

    private Dictionary<string, List<string>> GetIndex(string root)
    {
        lock (_indexGate)
        {
            if (_indexes.TryGetValue(root, out var cached) && DateTimeOffset.UtcNow - cached.BuiltAt < IndexLifetime)
            {
                return cached.ByName;
            }

            Dictionary<string, List<string>> byName = BuildIndex(root);
            _indexes[root] = (DateTimeOffset.UtcNow, byName);
            return byName;
        }
    }

    private static Dictionary<string, List<string>> BuildIndex(string root)
    {
        var byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Device
        };

        int scanned = 0;
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0 && scanned < MaxScannedEntries)
        {
            (string dir, int depth) = pending.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*", options))
                {
                    if (++scanned > MaxScannedEntries)
                    {
                        break;
                    }

                    string name = Path.GetFileName(file);
                    if (!byName.TryGetValue(name, out List<string>? list))
                    {
                        list = [];
                        byName[name] = list;
                    }

                    list.Add(file);
                }

                if (depth >= MaxDepth)
                {
                    continue;
                }

                foreach (string sub in Directory.EnumerateDirectories(dir, "*", options))
                {
                    if (!IgnoredDirectories.Contains(Path.GetFileName(sub)))
                    {
                        pending.Push((sub, depth + 1));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip unreadable folders.
            }
        }

        return byName;
    }

    private static bool LooksBinary(byte[] bytes)
    {
        int length = Math.Min(bytes.Length, 8000);
        bool utf16 = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
        if (utf16)
        {
            return false;
        }

        for (int i = 0; i < length; i++)
        {
            if (bytes[i] == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string DecodeText(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
