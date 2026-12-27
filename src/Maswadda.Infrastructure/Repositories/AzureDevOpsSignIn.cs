using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The sign-in for Azure DevOps with a work or school account at Microsoft Entra
/// (learn.microsoft.com/entra/identity-platform/v2-oauth2-device-code). The app is a public client: it has no secret.
/// Microsoft gives personal accounts no token for Azure DevOps in this way; they use a pasted one.
/// </summary>
public sealed class AzureDevOpsSignIn(
    RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger<AzureDevOpsSignIn> logger,
    HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : MicrosoftSignIn(store, settings, clock, logger, handler, delay)
{
    /// <summary>Azure DevOps among the services of Microsoft; the same in every tenant.</summary>
    private const string Resource = "499b84ac-1321-427f-aa17-267ca6975798";

    /// <summary>The least that can do what the cards offer, a name for the card, and a sign-in that can be renewed.</summary>
    private const string Rights = $"{Resource}/vso.work_write {Resource}/vso.code_write {Resource}/vso.build_execute openid profile offline_access";

    public override RepositoryService Service => RepositoryService.AzureDevOps;

    protected override RepositorySite? SiteIn(AppSettings settings) => RepositoryService.AzureDevOps;

    protected override string Scope => Rights;

    /// <summary>
    /// The name from the ID token. Its signature is not checked: it came straight from Microsoft over HTTPS, and it is only
    /// shown. The access token is not looked into; Microsoft may change what is in it.
    /// </summary>
    protected override string AccountIn(JsonElement answer)
    {
        string[] parts = answer.At("id_token").Raw().Split('.');
        try
        {
            using JsonDocument claims = JsonDocument.Parse(parts.Length == 3 ? Base64Url.DecodeFromChars(parts[1]) : Encoding.UTF8.GetBytes("{}"));
            return claims.RootElement.Line("preferred_username") is { Length: > 0 } name ? name : claims.RootElement.Line("name");
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return string.Empty; // the sign-in works without a name
        }
    }

    protected override string NoService => "Your organization has no Azure DevOps at Microsoft for this account. Sign in with another account, or use a token.";

    protected override string OtherWay => ", or use a token";
}
