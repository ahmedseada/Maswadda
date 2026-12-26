using System.Security.Cryptography;
using System.Text.Json;
using Maswadda.Application.StagedWriting;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Workspaces;

/// <summary>
/// The on-disk folder of one workspace and its lock. The lock file is opened exclusively with DeleteOnClose, so it
/// exists exactly while the owning process is alive: a crash or a kill releases it and startup cleanup takes over.
/// </summary>
internal sealed class WorkspaceFolder
{
    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan YoungFolderGrace = TimeSpan.FromMinutes(2);

    private FileStream? _lock;

    private WorkspaceFolder(string path, FileStream lockStream)
    {
        Path = path;
        _lock = lockStream;
        Id = System.IO.Path.GetFileName(path);
        Directory.CreateDirectory(WorkPath);
        Directory.CreateDirectory(TempPath);
        Directory.CreateDirectory(ArtifactsPath);
        Directory.CreateDirectory(NoHooksPath);
    }

    public string Id { get; }
    public string Path { get; }
    public string WorkPath => System.IO.Path.Combine(Path, "w");
    public string TempPath => System.IO.Path.Combine(Path, "tmp");
    public string ArtifactsPath => System.IO.Path.Combine(Path, "artifacts");
    public string NoHooksPath => System.IO.Path.Combine(Path, "nohooks");

    public static WorkspaceFolder Allocate(string root)
    {
        Directory.CreateDirectory(root);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            string path = System.IO.Path.Combine(root, id);
            if (Directory.Exists(path))
            {
                continue;
            }

            Directory.CreateDirectory(path);
            try
            {
                var lockStream = new FileStream(System.IO.Path.Combine(path, IsolatedWorkspaceFactory.LockFileName), FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                return new WorkspaceFolder(path, lockStream);
            }
            catch (IOException)
            {
                // Lost a race with another instance for this id: try another.
            }
        }

        throw new IOException($"Could not allocate a workspace folder under {root}.");
    }

    public void WriteManifest(WorkspaceManifest manifest) =>
        File.WriteAllText(System.IO.Path.Combine(Path, IsolatedWorkspaceFactory.ManifestFileName), JsonSerializer.Serialize(manifest, ManifestJson));

    public static WorkspaceManifest? ReadManifest(string folder)
    {
        string file = System.IO.Path.Combine(folder, IsolatedWorkspaceFactory.ManifestFileName);
        return File.Exists(file) ? JsonSerializer.Deserialize<WorkspaceManifest>(File.ReadAllText(file), ManifestJson) : null;
    }

    /// <summary>True when no running process owns the folder (its lock is gone or can be taken).</summary>
    public static bool IsAbandoned(string folder)
    {
        string lockFile = System.IO.Path.Combine(folder, IsolatedWorkspaceFactory.LockFileName);
        if (!File.Exists(lockFile))
        {
            // The lock is taken before the manifest is written, so a manifest without a lock means the owner is gone.
            if (File.Exists(System.IO.Path.Combine(folder, IsolatedWorkspaceFactory.ManifestFileName)))
            {
                return true;
            }

            // A folder being created right now has no lock for a moment: leave young folders alone.
            try
            {
                return DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > YoungFolderGrace;
            }
            catch (IOException)
            {
                return false;
            }
        }

        try
        {
            using var probe = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false; // held by a live process
        }
        catch (UnauthorizedAccessException)
        {
            return false; // pending delete: its owner is closing it right now
        }
    }

    /// <summary>Releases the lock (the OS deletes the lock file).</summary>
    public void ReleaseLock()
    {
        FileStream? stream = Interlocked.Exchange(ref _lock, null);
        stream?.Dispose();
    }

    public async Task DeleteAsync(ILogger logger)
    {
        ReleaseLock();
        await DeleteDirectoryAsync(Path, logger).ConfigureAwait(false);
    }

    /// <summary>
    /// True for a real folder directly under <paramref name="root"/> that carries the app's marker (its manifest). Links and
    /// junctions, and folders the app did not make, are never cleaned up.
    /// </summary>
    public static bool IsOwned(string root, string folder)
    {
        string full = System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/');
        return string.Equals(System.IO.Path.GetDirectoryName(full), System.IO.Path.GetFullPath(root).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            && !IsLink(full)
            && File.Exists(System.IO.Path.Combine(full, IsolatedWorkspaceFactory.ManifestFileName));
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Deletes a folder tree (links inside it are removed, never followed), clearing read-only flags and retrying while just-killed processes let go.</summary>
    public static async Task<bool> DeleteDirectoryAsync(string path, ILogger logger)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (!Directory.Exists(path))
            {
                return true;
            }

            try
            {
                if (IsLink(path))
                {
                    logger.LogWarning("Not deleting {Path}: it is a link to another folder.", path);
                    return false;
                }

                ClearReadOnly(path);
                Directory.Delete(path, recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 7)
                {
                    logger.LogWarning(ex, "Could not delete {Path}; startup cleanup will retry.", path);
                    return false;
                }

                await Task.Delay(150 * (attempt + 1)).ConfigureAwait(false);
            }
        }

        return !Directory.Exists(path);
    }

    private static void ClearReadOnly(string path)
    {
        foreach (string file in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>Recursive copies with exclusions and a size budget; links are skipped (they could point outside).</summary>
internal static class FileCopy
{
    public static int CopyTree(string from, string to, IReadOnlySet<string> excludedNames, ref long budget, CancellationToken ct, Func<FileInfo, string, bool>? isWanted = null)
    {
        Directory.CreateDirectory(to);
        int count = 0;
        var pending = new Stack<(string From, string To)>();
        pending.Push((from, to));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (string src, string dst) = pending.Pop();
            Directory.CreateDirectory(dst);
            var dir = new DirectoryInfo(src);
            foreach (FileSystemInfo entry in dir.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                string target = Path.Combine(dst, entry.Name);
                if (entry is DirectoryInfo)
                {
                    if (!excludedNames.Contains(entry.Name))
                    {
                        pending.Push((entry.FullName, target));
                    }

                    continue;
                }

                var file = (FileInfo)entry;
                if (isWanted?.Invoke(file, Path.GetRelativePath(from, file.FullName)) != false)
                {
                    Copy(file, target, ref budget);
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Copies the named files, those that are still there. Links are not followed.</summary>
    public static int CopyFiles(string from, string to, IEnumerable<string> paths, IReadOnlySet<string> excludedNames, ref long budget, Func<FileInfo, string, bool> isWanted, CancellationToken ct)
    {
        int count = 0;
        var isPlainFolder = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in paths)
        {
            ct.ThrowIfCancellationRequested();
            string[] parts = relative.Split(Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative) || parts.Contains("..") || parts[..^1].Any(excludedNames.Contains))
            {
                continue;
            }

            var file = new FileInfo(Path.Combine(from, relative));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || !IsPlain(Path.GetDirectoryName(relative) ?? string.Empty) || !isWanted(file, relative))
            {
                continue;
            }

            string target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Copy(file, target, ref budget);
            count++;
        }

        return count;

        bool IsPlain(string folder)
        {
            if (folder.Length == 0)
            {
                return true;
            }

            if (!isPlainFolder.TryGetValue(folder, out bool isPlain))
            {
                isPlain = (new DirectoryInfo(Path.Combine(from, folder)).Attributes & FileAttributes.ReparsePoint) == 0 && IsPlain(Path.GetDirectoryName(folder) ?? string.Empty);
                isPlainFolder[folder] = isPlain;
            }

            return isPlain;
        }
    }

    private static void Copy(FileInfo file, string target, ref long budget)
    {
        budget -= file.Length;
        if (budget < 0)
        {
            throw new InvalidOperationException($"The folder is too large to copy into a sandbox (over the {FormatBytes(budget + file.Length)} limit left at {file.FullName}).");
        }

        file.CopyTo(target, overwrite: true);
        File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
    }

    private static string FormatBytes(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0.#} MB";
}

/// <summary>Files that are left out of a copy somebody else works in.</summary>
internal static class CredentialFiles
{
    private const int Longest = 1024 * 1024;

    // Only these are read for keys and passwords. Leaving out source code with the word "password" in it would break the build.
    private static readonly HashSet<string> Settings = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".config", ".xml", ".yml", ".yaml", ".ini", ".toml", ".properties", ".conf", ".cfg", ".txt", ".env", ".sh", ".ps1", ".cmd", ".bat", ".pubxml", ".user"
    };

    public static bool IsOne(FileInfo file, string relative)
    {
        if (CredentialFileDetector.Detect(relative) is not null)
        {
            return true;
        }

        if (file.Length is 0 or > Longest || !Settings.Contains(file.Extension))
        {
            return false;
        }

        try
        {
            return CredentialFileDetector.Detect(relative, File.ReadAllText(file.FullName)) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // what cannot be read is not handed on either
        }
    }
}
