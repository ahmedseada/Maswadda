using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The sign-in at gitlab.com, or at the user's own GitLab server (docs.gitlab.com/api/oauth2, "Device authorization grant
/// flow", GitLab 17.9 or later). The application is public: it has no secret. There is one of these for each site.
/// </summary>
/// <param name="ofOwnServer">For the server in Settings instead of gitlab.com.</param>
public sealed class GitLabSignIn(
    bool ofOwnServer, RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger<GitLabSignIn> logger,
    HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : RepositoryDeviceSignIn(store, settings, clock, logger, handler, delay)
{
    public override RepositoryService Service => RepositoryService.GitLab;

    protected override string? NoDeviceFlow =>
        "This GitLab server does not let apps sign in with a code in the browser: that needs GitLab 17.9 or later. A token works: “Use a token”.";

    protected override RepositorySite? SiteIn(AppSettings settings) =>
        !ofOwnServer ? RepositoryService.GitLab : GitLabServers.OwnServerOf(settings) is { } server ? new RepositorySite(Service, server) : null;

    protected override string? ClientIdIn(AppSettings settings, RepositorySite site) => GitLabServers.ClientIdOf(settings, site.Server);

    // "api" is the least that can change an issue or merge request; GitLab has no smaller right for it.
    protected override DeviceAddresses AddressesOf(RepositorySite site) => new(
        new($"https://{site.Server}/oauth/authorize_device"), new($"https://{site.Server}/oauth/token"), new($"https://{site.Server}/api/v4/user"), "username",
        $"https://{site.Server}/oauth/device", $"https://{site.Server}/-/user_settings/applications", "api", new($"https://{site.Server}/oauth/revoke"));

    protected override string NoCode(RepositorySite site, string error) => error switch
    {
        "invalid_client" => $"{site.Name} does not accept the application ID. Check it in Settings › Integrations, and that “Confidential” is off for the application on GitLab.",
        "invalid_scope" => $"The application on {site.Name} lacks the scope “api”. Turn it on there.",
        "unauthorized_client" or "unsupported_grant_type" => $"The application on {site.Name} may not sign in with a code. Allow the device grant for it there.",
        _ => $"{site.Name} gave no code. Check the application ID in Settings › Integrations, or try again later."
    };
}
