using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.Infrastructure.Storage;

/// <summary>Thread-safe local vault storage storing board-scoped files with portable relative paths.</summary>
public sealed class LocalVaultStorageService : IVaultStorageService
{
    private const int IoBufferSize = 81_920;

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private readonly string _vaultRootFull;
    private readonly string _vaultRootWithSeparator;

    public LocalVaultStorageService(MaswaddaStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _vaultRootFull = Path.GetFullPath(options.VaultDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _vaultRootWithSeparator = _vaultRootFull + Path.DirectorySeparatorChar;
    }

    // Opening, copying and deleting files waits for the disk, or for a network drive that is gone: never on the caller's thread.
    public Task<string> SaveBytesAsync(Guid boardId, string fileExtension, byte[] content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Task.Run(() => SaveBytesCoreAsync(boardId, fileExtension, content, ct), ct);
    }

    private async Task<string> SaveBytesCoreAsync(Guid boardId, string fileExtension, byte[] content, CancellationToken ct)
    {
        string destinationPath = AllocateVaultFilePath(boardId, fileExtension, out string relativePath);
        try
        {
            await using FileStream stream = new(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                IoBufferSize,
                FileOptions.Asynchronous);

            await stream.WriteAsync(content, ct);
            await stream.FlushAsync(ct);
            return relativePath;
        }
        catch
        {
            TryDeletePartialFile(destinationPath);
            throw;
        }
    }

    public Task<string> CopyFileToVaultAsync(Guid boardId, string sourceFilePath, CancellationToken ct = default) =>
        Task.Run(() => CopyFileCoreAsync(boardId, sourceFilePath, ct), ct);

    private async Task<string> CopyFileCoreAsync(Guid boardId, string sourceFilePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            throw new ArgumentException("Source file path cannot be empty.", nameof(sourceFilePath));
        }

        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Source file was not found.", sourceFilePath);
        }

        string extension = Path.GetExtension(sourceFilePath);
        string destinationPath = AllocateVaultFilePath(boardId, extension, out string relativePath);

        try
        {
            await using FileStream sourceStream = new(
                sourceFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                IoBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            await using FileStream destStream = new(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                IoBufferSize,
                FileOptions.Asynchronous);

            await sourceStream.CopyToAsync(destStream, IoBufferSize, ct);
            await destStream.FlushAsync(ct);
            return relativePath;
        }
        catch
        {
            TryDeletePartialFile(destinationPath);
            throw;
        }
    }

    public string AllocateVaultFilePath(Guid boardId, string fileExtension, out string relativePath)
    {
        if (boardId == Guid.Empty)
        {
            throw new ArgumentException("BoardId cannot be empty.", nameof(boardId));
        }

        string normalizedExt = NormalizeExtension(fileExtension);
        string boardFolderName = boardId.ToString("D");
        string boardDirectory = Path.Combine(_vaultRootFull, boardFolderName);
        Directory.CreateDirectory(boardDirectory);

        string fileName = $"{Guid.NewGuid():N}{normalizedExt}";
        relativePath = $"{boardFolderName}/{fileName}";
        return Path.Combine(boardDirectory, fileName);
    }

    public string ResolveAbsolutePath(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            throw new ArgumentException("Stored path cannot be empty.", nameof(storedPath));
        }

        if (Path.IsPathRooted(storedPath))
        {
            return storedPath;
        }

        string normalizedRelative = storedPath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);

        string fullPath = Path.GetFullPath(Path.Combine(_vaultRootFull, normalizedRelative));
        EnsurePathInsideVault(fullPath);
        return fullPath;
    }

    public Task DeleteManagedFileAsync(string relativePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return Task.CompletedTask;
        }

        string candidatePath = Path.IsPathRooted(relativePath)
            ? Path.GetFullPath(relativePath)
            : ResolveAbsolutePath(relativePath);

        EnsurePathInsideVault(candidatePath);

        return Task.Run(() =>
        {
            if (File.Exists(candidatePath))
            {
                File.Delete(candidatePath);
            }
        }, ct);
    }

    public Task DeleteBoardVaultAsync(Guid boardId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (boardId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        string boardDirectory = Path.GetFullPath(Path.Combine(_vaultRootFull, boardId.ToString("D")));
        EnsurePathInsideVault(boardDirectory);

        return Task.Run(() =>
        {
            if (Directory.Exists(boardDirectory))
            {
                Directory.Delete(boardDirectory, recursive: true);
            }
        }, ct);
    }

    public bool FileExists(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return false;
        }

        try
        {
            string resolved = ResolveAbsolutePath(storedPath);
            return File.Exists(resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public long? GetFileSize(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return null;
        }

        try
        {
            string resolved = ResolveAbsolutePath(storedPath);
            return File.Exists(resolved) ? new FileInfo(resolved).Length : null;
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void EnsurePathInsideVault(string fullPath)
    {
        if (!fullPath.StartsWith(_vaultRootWithSeparator, PathComparison))
        {
            throw new UnauthorizedAccessException($"Path '{fullPath}' escapes the Maswadda vault directory.");
        }
    }

    private static string NormalizeExtension(string fileExtension)
    {
        if (string.IsNullOrWhiteSpace(fileExtension))
        {
            return ".bin";
        }

        string trimmed = Path.GetFileName(fileExtension.Trim());
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed is "." or "..")
        {
            return ".bin";
        }

        return trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : $".{trimmed.ToLowerInvariant()}";
    }

    private static void TryDeletePartialFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of partially written vault files.
        }
    }
}
