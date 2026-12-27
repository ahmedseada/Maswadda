using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Repositories;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Teams;

/// <summary>
/// The sign-in for the Teams Chat card, with a work or school account. Microsoft offers these calls to no personal account.
/// It has a token and rights of its own; the one for Azure DevOps can't read a chat, and this one can't read a repository.
/// </summary>
public sealed class TeamsSignIn(
    RepositorySignInStore store, ISettingsService settings, IDateTimeProvider clock, ILogger<TeamsSignIn> logger,
    HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : MicrosoftSignIn(store, settings, clock, logger, handler, delay)
{
    private const string Graph = "https://graph.microsoft.com";

    /// <summary>Read the user's chats, send as the user, the user's name, and a sign-in that can be renewed. None needs an administrator by itself.</summary>
    private const string Rights = $"{Graph}/Chat.Read {Graph}/ChatMessage.Send {Graph}/User.Read offline_access";

    private static readonly Uri Me = new($"{Graph}/v1.0/me?$select=userPrincipalName");

    public override RepositoryService Service => RepositoryService.MicrosoftTeams;

    protected override string Scope => Rights;

    protected override string NoService => "Your organization has no Microsoft Teams for this account. Sign in with another account.";

    protected override string CardName => "the Teams Chat card";

    protected override RepositorySite? SiteIn(AppSettings settings) => RepositoryService.MicrosoftTeams;

    protected override DeviceAddresses AddressesOf(RepositorySite site) => base.AddressesOf(site) with { User = Me, UserName = "userPrincipalName" };
}
