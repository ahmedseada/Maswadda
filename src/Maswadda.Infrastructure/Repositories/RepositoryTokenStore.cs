using System.Security.Cryptography;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The tokens in <see cref="AppSettings"/>, encrypted as the GIPHY key is. A GitLab token is saved behind the name of its
/// server, so that it is never sent to another server that is typed later.
/// </summary>
public sealed class RepositoryTokenStore(ISettingsService settings, ISecretProtector protector) : IRepositoryTokenStore
{
    private const int MaxLength = 1_000;

    public string? GetToken(RepositorySite site)
    {
        string? stored = site.StoredToken(settings.Current);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        try
        {
            string start = StartOf(site);
            return protector.Unprotect(stored) is { } text && text.StartsWith(start, StringComparison.Ordinal) && text[start.Length..] is var token && IsToken(token) ? token : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            // Another Windows user or computer encrypted it: Settings asks for it again.
            return null;
        }
    }

    public async Task<bool> SaveTokenAsync(RepositorySite site, string? token, CancellationToken ct = default)
    {
        string trimmed = token?.Trim() ?? string.Empty;
        if (site.Service == RepositoryService.MicrosoftTeams || (trimmed.Length > 0 && !IsToken(trimmed)))
        {
            return false;
        }

        string? stored = trimmed.Length == 0 ? null : protector.Protect(StartOf(site) + trimmed);
        await settings.SaveAsync(
            site switch
            {
                { Service: RepositoryService.GitHub } => settings.Current with { GitHubTokenProtected = stored },
                { IsOwnServer: true } => settings.Current with { GitLabServerTokenProtected = stored },
                { Service: RepositoryService.GitLab } => settings.Current with { GitLabTokenProtected = stored },
                _ => settings.Current with { AzureDevOpsTokenProtected = stored }
            },
            ct).ConfigureAwait(false);
        return true;
    }

    // No token and no server has a space.
    private static string StartOf(RepositorySite site) => site.Service == RepositoryService.GitLab ? $"{site.Server} " : string.Empty;

    // It goes into a header, so it must be one word of plain characters.
    internal static bool IsToken(string token, int max = MaxLength) => token.Length > 0 && token.Length <= max && token.All(c => c is > ' ' and < '\u007f');
}
