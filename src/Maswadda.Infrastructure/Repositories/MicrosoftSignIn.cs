using System.Text.Json;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// A sign-in with a work or school account at Microsoft Entra (learn.microsoft.com/entra/identity-platform/v2-oauth2-device-code).
/// The app is a public client: it has no secret. Each service of Microsoft has a sign-in, a token and rights of its own; the
/// application ID and the tenant in Settings are the same for all.
/// </summary>
public abstract class MicrosoftSignIn(
    RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger logger,
    HttpMessageHandler? handler, Func<TimeSpan, CancellationToken, Task>? delay) : RepositoryDeviceSignIn(store, settings, clock, logger, handler, delay)
{
    /// <summary>What is asked for, separated by spaces.</summary>
    protected abstract string Scope { get; }

    /// <summary>Said when the organization does not have the service.</summary>
    protected abstract string NoService { get; }

    /// <summary>What else the user can do when the organization blocks the sign-in.</summary>
    protected virtual string OtherWay => string.Empty;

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
        ?? $"Microsoft gave no code{Number(error)}. Check the application ID and the tenant in Settings › Integrations, or try again later.";

    protected override string? Refusal(RepositorySite site, string error) => Known(error);

    // learn.microsoft.com/entra/identity-platform/reference-error-codes
    private string? Known(string error) => error switch
    {
        "53003" or "530033" or "530036" => $"Your organization does not allow this sign-in: its rules (Conditional Access) block it, or block signing in with a code. Its administrator can allow it{OtherWay}.",
        "90094" or "65001" => "An administrator of your organization has to approve Maswadda at Microsoft first.",
        "50105" => "An administrator of your organization has to give you access to Maswadda at Microsoft first.",
        "500011" or "650052" => NoService,
        "50020" => "This account does not belong to the organization in Settings › Integrations › Microsoft tenant.",
        "700016" or "unauthorized_client" => "Microsoft does not know the application ID here. Check it, and the tenant, in Settings › Integrations.",
        "50194" or "50059" => "The application is for one organization only. Copy its Directory (tenant) ID at Microsoft, and paste it in Settings › Integrations › Microsoft tenant.",
        "90002" => "Microsoft does not know the tenant in Settings › Integrations › Microsoft tenant.",
        "7000218" or "invalid_client" => "The application at Microsoft must allow public client flows. Turn that on there, under Authentication.",
        _ => null
    };

    /// <summary>For an error that is not known here, so that the user can look it up. Nothing else of the answer is shown.</summary>
    private static string Number(string error) => error.Length is > 0 and <= 10 && error.All(char.IsAsciiDigit) ? $" (error AADSTS{error})" : string.Empty;

    private static Uri Page(string tenant, string page) => new($"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/{page}");
}
