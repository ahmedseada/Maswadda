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
    HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : RepositoryDeviceSignIn(store, settings, clock, logger, handler, delay)
{
    /// <summary>Azure DevOps among the services of Microsoft; the same in every tenant.</summary>
    private const string Resource = "499b84ac-1321-427f-aa17-267ca6975798";

    /// <summary>The least that can do what the cards offer, a name for the card, and a sign-in that can be renewed.</summary>
    private const string Scope = $"{Resource}/vso.work_write {Resource}/vso.code_write {Resource}/vso.build_execute openid profile offline_access";

    public override RepositoryService Service => RepositoryService.AzureDevOps;

    protected override RepositorySite? SiteIn(AppSettings settings) => RepositoryService.AzureDevOps;

    protected override string? ClientIdIn(AppSettings settings, RepositorySite site) => AzureDevOpsRegistration.ClientIdOf(settings);

    protected override DeviceAddresses AddressesOf(RepositorySite site)
    {
        string tenant = AzureDevOpsRegistration.TenantOf(Settings);
        return new(Page(tenant, "devicecode"), Page(tenant, "token"), null, string.Empty, "https://microsoft.com/devicelogin", "https://myapps.microsoft.com", Scope, Tenant: tenant);
    }

    /// <summary>In the tenant it was made in, also when another one is typed in Settings meanwhile.</summary>
    protected override (Uri Address, KeyValuePair<string, string>[] More) RenewalOf(RepositorySession session) =>
        (Page(AzureDevOpsRegistration.IsTenant(session.Tenant) ? session.Tenant : AzureDevOpsRegistration.AnyOrganization, "token"), [new("scope", Scope)]);

    /// <summary>Microsoft's own number says more than its short word, for example "AADSTS53003".</summary>
    protected override string ErrorOf(JsonElement answer) =>
        answer.Each("error_codes").Select(c => c.Raw()).FirstOrDefault(c => c.Length > 0) is { } number ? number : answer.Line("error");

    protected override string NoCode(RepositorySite site, string error) => Known(error)
        ?? "Microsoft gave no code. Check the application ID in Settings › Integrations, or try again later.";

    protected override string? Refusal(RepositorySite site, string error) => Known(error);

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

    // learn.microsoft.com/entra/identity-platform/reference-error-codes
    private static string? Known(string error) => error switch
    {
        "53003" or "530033" or "530036" => "Your organization does not allow this sign-in: its rules (Conditional Access) block it, or block signing in with a code. Its administrator can allow it, or use a token.",
        "90094" or "65001" => "An administrator of your organization has to approve Maswadda at Microsoft first.",
        "50105" => "An administrator of your organization has to give you access to Maswadda at Microsoft first.",
        "500011" or "650052" => "Your organization has no Azure DevOps at Microsoft for this account. Sign in with another account, or use a token.",
        "50020" => "This account does not belong to the organization in Settings › Integrations › Microsoft tenant.",
        "700016" or "unauthorized_client" => "Microsoft does not know the application ID here. Check it, and the tenant, in Settings › Integrations.",
        "50194" => "The application is for one organization only. Type its tenant in Settings › Integrations › Microsoft tenant.",
        "90002" => "Microsoft does not know the tenant in Settings › Integrations › Microsoft tenant.",
        "7000218" or "invalid_client" => "The application at Microsoft must allow public client flows. Turn that on there, under Authentication.",
        _ => null
    };

    private static Uri Page(string tenant, string page) => new($"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/{page}");
}
