using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;

namespace Maswadda.Application.Sharing;

/// <summary>
/// The link of a shared pad: where the owner's Maswadda listens, the key that opens it and the fingerprint of the
/// certificate it must show. <c>maswadda://join/{version}/{address:port}/{key}/{fingerprint}</c>.
/// </summary>
public sealed record ShareLink(IPEndPoint Address, string Key, string Fingerprint)
{
    /// <summary>Links and messages of another version are refused with a clear text.</summary>
    public const int Version = 1;

    public const int MaxLength = 400;

    private const string Scheme = "maswadda://join/";
    private const int KeyBytes = 32;

    public static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyBytes));

    public static string FingerprintOf(ReadOnlySpan<byte> certificate) => Base64Url.EncodeToString(SHA256.HashData(certificate));

    /// <summary>Compares two secrets in the same time whatever they hold.</summary>
    public static bool Same(string? a, string? b) =>
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(a ?? string.Empty), System.Text.Encoding.UTF8.GetBytes(b ?? string.Empty))
        && !string.IsNullOrEmpty(a);

    public string Write() => $"{Scheme}{Version}/{Address}/{Key}/{Fingerprint}";

    /// <summary>The key stays out of logs and debuggers.</summary>
    public override string ToString() => $"{Scheme}{Version}/{Address}/…";

    public static bool LooksLikeOne(string? text) => text?.Trim().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Reads a pasted link; <paramref name="problem"/> says in plain words what is wrong with it.</summary>
    public static ShareLink? Read(string? text, out string? problem)
    {
        text = text?.Trim() ?? string.Empty;
        problem = "This is not the link of a shared pad. It starts with maswadda://join/. Ask the owner to copy it again.";
        if (text.Length > MaxLength || !LooksLikeOne(text) || text[Scheme.Length..].TrimEnd('/').Split('/') is not [string version, .. string[] rest])
        {
            return null;
        }

        if (int.TryParse(version, out int number) && number != Version)
        {
            problem = VersionProblem;
            return null;
        }

        if (number != Version || rest is not [string address, string key, string fingerprint]
            || !IPEndPoint.TryParse(address, out IPEndPoint? endPoint) || endPoint.Port == 0
            || !IsSecret(key) || !IsSecret(fingerprint))
        {
            problem = "This link is not complete. Ask the owner to copy it again.";
            return null;
        }

        problem = null;
        return new ShareLink(endPoint, key, fingerprint);
    }

    public const string VersionProblem = "The owner uses another version of Maswadda. Both sides need the same version.";

    private static bool IsSecret(string text)
    {
        Span<byte> bytes = stackalloc byte[KeyBytes];
        return text.Length == 43 && Base64Url.TryDecodeFromChars(text, bytes, out int written) && written == KeyBytes;
    }
}
