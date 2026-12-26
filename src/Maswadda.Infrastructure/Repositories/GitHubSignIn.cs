using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>The sign-in with a GitHub App (docs.github.com, "Generating a user access token for a GitHub App").</summary>
public sealed class GitHubSignIn(
    RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger<GitHubSignIn> logger,
    HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : RepositoryDeviceSignIn(store, settings, clock, logger, handler, delay)
{
    // To end a token GitHub asks for the app's secret, which Maswadda does not have.
    private static readonly DeviceAddresses Addresses = new(
        new("https://github.com/login/device/code"), new("https://github.com/login/oauth/access_token"), new("https://api.github.com/user"), "login",
        "https://github.com/login/device", "https://github.com/settings/apps/authorizations");

    public override RepositoryService Service => RepositoryService.GitHub;

    public override string? ChooseRepositoriesAddress => GitHubAppRegistration.AppNameOf(Settings) is { } name
        ? $"https://github.com/apps/{name}/installations/new"
        : "https://github.com/settings/installations";

    protected override RepositorySite? SiteIn(AppSettings settings) => RepositoryService.GitHub;

    protected override string? ClientIdIn(AppSettings settings, RepositorySite site) => GitHubAppRegistration.ClientIdOf(settings);

    protected override DeviceAddresses AddressesOf(RepositorySite site) => Addresses;

    protected override string NoCode(RepositorySite site, string error) => error switch
    {
        "device_flow_disabled" => "The GitHub App does not allow this way to sign in yet: turn on “Enable Device Flow” in its settings on GitHub.",
        "incorrect_client_credentials" or "Not Found" => "GitHub does not know the client ID of the app. Check it in Settings › Integrations.",
        _ => "GitHub gave no code. Check the client ID in Settings › Integrations, or try again later."
    };
}
