using System.Security.Cryptography;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>The tokens in <see cref="AppSettings"/>, encrypted as the GIPHY key is.</summary>
public sealed class RepositoryTokenStore(ISettingsService settings, ISecretProtector protector) : IRepositoryTokenStore
{
    private const int MaxLength = 1_000;

    public string? GetToken(RepositoryService service)
    {
        string? stored = service == RepositoryService.GitHub ? settings.Current.GitHubTokenProtected : settings.Current.AzureDevOpsTokenProtected;
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        try
        {
            return protector.Unprotect(stored) is { } token && IsToken(token) ? token : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            // Another Windows user or computer encrypted it: Settings asks for it again.
            return null;
        }
    }

    public async Task<bool> SaveTokenAsync(RepositoryService service, string? token, CancellationToken ct = default)
    {
        string trimmed = token?.Trim() ?? string.Empty;
        if (trimmed.Length > 0 && !IsToken(trimmed))
        {
            return false;
        }

        string? stored = trimmed.Length == 0 ? null : protector.Protect(trimmed);
        await settings.SaveAsync(
            service == RepositoryService.GitHub ? settings.Current with { GitHubTokenProtected = stored } : settings.Current with { AzureDevOpsTokenProtected = stored },
            ct).ConfigureAwait(false);
        return true;
    }

    // It goes into a header, so it must be one word of plain characters.
    internal static bool IsToken(string token) => token.Length is > 0 and <= MaxLength && token.All(c => c is > ' ' and < '\u007f');
}
