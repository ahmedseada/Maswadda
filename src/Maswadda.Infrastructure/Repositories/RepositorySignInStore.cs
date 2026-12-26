using System.Security.Cryptography;
using System.Text.Json;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>A sign-in as it is saved. Its text form never shows a token, so a log or an error can't either.</summary>
public sealed record RepositorySession
{
    /// <summary>The server it belongs to. It is saved inside what is encrypted, so that it can't be given to another one.</summary>
    public string Server { get; init; } = string.Empty;

    /// <summary>The app it was made with; only that one can renew it.</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>The Microsoft tenant it was made in; empty for the other services.</summary>
    public string Tenant { get; init; } = string.Empty;

    public string Account { get; init; } = string.Empty;

    /// <summary>Null when the sign-in ended: only the name is left, to say who has to sign in again.</summary>
    public string? AccessToken { get; init; }

    /// <summary>Null when the token does not expire.</summary>
    public DateTimeOffset? AccessEnds { get; init; }

    public string? RefreshToken { get; init; }

    public DateTimeOffset? RefreshEnds { get; init; }

    public override string ToString() => "Sign-in";
}

/// <summary>
/// The sign-ins in one file of the data folder, encrypted for the Windows user (DPAPI). They are not in the app settings:
/// they are renewed in the background, and a settings window that saves an older copy must not bring an old token back.
/// </summary>
public sealed class RepositorySignInStore(MaswaddaStorageOptions options, ISecretProtector protector, ILogger<RepositorySignInStore> logger)
{
    private readonly Lock _gate = new();
    private readonly string _path = Path.Combine(options.DataDirectory, "repository-sign-ins.json");

    public RepositorySession? Load(RepositorySite site)
    {
        lock (_gate)
        {
            if (!Read().TryGetValue(KeyOf(site), out string? stored))
            {
                return null;
            }

            try
            {
                RepositorySession? session = JsonSerializer.Deserialize<RepositorySession>(protector.Unprotect(stored));
                return session is { Server: "" } && site.Service != RepositoryService.GitLab ? session with { Server = site.Server } // saved before there were servers
                    : session?.Server == site.Server ? session : null;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException or JsonException)
            {
                // Another Windows account or computer encrypted it: the user signs in again.
                logger.LogWarning("The saved sign-in at {Service} can't be read by this Windows account ({Reason}).", site.Service, ex.GetType().Name);
                return null;
            }
        }
    }

    public void Save(RepositorySite site, RepositorySession? session)
    {
        lock (_gate)
        {
            Dictionary<string, string> all = Read();
            if (session is null)
            {
                if (!all.Remove(KeyOf(site)))
                {
                    return;
                }
            }
            else
            {
                all[KeyOf(site)] = protector.Protect(JsonSerializer.Serialize(session));
            }

            Directory.CreateDirectory(options.DataDirectory);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private static string KeyOf(RepositorySite site) => site.Service == RepositoryService.GitLab ? $"{site.Service} {site.Server}" : site.Service.ToString();

    private Dictionary<string, string> Read()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (JsonException)
        {
            logger.LogWarning("The file with the sign-ins is damaged; the user has to sign in again.");
            return [];
        }
    }
}
