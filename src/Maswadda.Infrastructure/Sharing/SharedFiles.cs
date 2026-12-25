using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;

namespace Maswadda.Infrastructure.Sharing;

/// <inheritdoc cref="ISharedFiles"/>
public sealed class SharedFiles(IVaultStorageService vault, Func<string, string?> backgroundPath) : ISharedFiles
{
    public SharedFile? Describe(string storedPath, string? name, string salt)
    {
        try
        {
            var file = new FileInfo(vault.ResolveAbsolutePath(storedPath));
            if (!file.Exists)
            {
                return null;
            }

            string state = string.Create(CultureInfo.InvariantCulture, $"{salt}|{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
            return new SharedFile(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state)))[..32], name, file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public async Task<byte[]?> ReadAsync(string storedPath, int maxBytes, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                vault.ResolveAbsolutePath(storedPath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > maxBytes)
            {
                return null;
            }

            byte[] bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public string? BackgroundPath(string pictureKey) => backgroundPath(pictureKey);
}
