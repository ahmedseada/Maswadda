using System.Security.Cryptography;
using System.Text;

namespace Maswadda.Application.StagedWriting;

/// <summary>Byte-level helpers: binary detection, BOM-aware decoding and content hashes.</summary>
public static class FileBytes
{
    /// <summary>Files larger than this are compared but not diffed line by line.</summary>
    public const int MaxDiffBytes = 2 * 1024 * 1024;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>True when the first 8 KB contain a NUL byte (and no UTF-16 BOM explains it).</summary>
    public static bool LooksBinary(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return false;
        }

        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return false;
        }

        int length = Math.Min(bytes.Length, 8000);
        return Array.IndexOf(bytes, (byte)0, 0, length) >= 0;
    }

    public static bool HasUtf8Bom(byte[]? bytes) => bytes is { Length: >= 3 } && bytes.AsSpan(0, 3).SequenceEqual(Utf8Bom);

    /// <summary>Decodes text: UTF-8 (BOM stripped) unless a UTF-16 BOM says otherwise.</summary>
    public static string Decode(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return string.Empty;
        }

        if (HasUtf8Bom(bytes))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>UTF-8 bytes, with a BOM when <paramref name="withBom"/>.</summary>
    public static byte[] Encode(string text, bool withBom)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        if (!withBom)
        {
            return body;
        }

        byte[] result = new byte[body.Length + 3];
        Utf8Bom.CopyTo(result, 0);
        body.CopyTo(result, 3);
        return result;
    }

    public static bool SameContent(byte[]? a, byte[]? b) =>
        a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>SHA-256 of the content ("absent" for a missing file), used to notice a file changed between check and apply.</summary>
    public static string Fingerprint(byte[]? bytes) => bytes is null ? "absent" : Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Reads a file, or null when it does not exist.</summary>
    public static async Task<byte[]?> ReadOrNullAsync(string path, CancellationToken ct)
    {
        try
        {
            return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false) : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Writes through a temporary file in the same folder, then moves it into place.</summary>
    public static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = path + ".maswadda-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
