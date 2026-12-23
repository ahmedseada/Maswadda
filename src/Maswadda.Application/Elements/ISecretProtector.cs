namespace Maswadda.Application.Elements;

/// <summary>
/// Encrypts secret values at rest so SQLite never stores plain text. The Windows implementation uses DPAPI scoped to the
/// current user (<c>Maswadda.Infrastructure.Security.DpapiSecretProtector</c>).
/// </summary>
public interface ISecretProtector
{
    /// <summary>Identifies the protection scheme written next to each protected value (e.g. "dpapi-user-v1").</summary>
    string Scheme { get; }

    /// <summary>Encrypts <paramref name="plaintext"/> and returns a base64 payload.</summary>
    string Protect(string plaintext);

    /// <summary>Decrypts a payload produced by <see cref="Protect"/>. Throws when the payload is corrupt or belongs to another user.</summary>
    string Unprotect(string protectedValue);
}
