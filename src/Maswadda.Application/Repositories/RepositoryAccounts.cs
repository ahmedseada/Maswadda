using System.Text.RegularExpressions;
using Maswadda.Application.Models;

namespace Maswadda.Application.Repositories;

public enum RepositorySignInStatus
{
    SignedOut = 0,

    /// <summary>Maswadda has no client ID of its app at the service, so only a pasted token works.</summary>
    NotSetUp = 1,

    /// <summary>Asks the service for a code.</summary>
    Starting = 2,

    /// <summary>The user types the code in the browser.</summary>
    Waiting = 3,
    SignedIn = 4,

    /// <summary>The sign-in ended and can't be renewed.</summary>
    SignInAgain = 5
}

/// <summary>What the Account card shows of one service. There is never a token in it.</summary>
/// <param name="Account">The name of the account; empty when it is not known.</param>
/// <param name="Code">The short code for the browser while it is waited for.</param>
/// <param name="Message">What went wrong last, in words for the user.</param>
public sealed record RepositorySignInState(RepositorySignInStatus Status, string Account = "", string Code = "", string Message = "");

/// <summary>
/// Signs in to one service in the user's browser. The sign-in belongs to this PC and Windows user, so every Account card
/// shows the same. It replaces the pasted token of its service while it lasts.
/// </summary>
public interface IRepositorySignIn
{
    /// <summary>Where it signs in; null while the user has set no own server.</summary>
    RepositorySite? Site { get; }

    /// <summary>Kept in memory, so it can be read on the window's thread.</summary>
    RepositorySignInState State { get; }

    /// <summary>Raised on any thread.</summary>
    event Action? Changed;

    /// <summary>The service's own page where the code is typed. It is fixed: an answer can't choose it.</summary>
    string CodeAddress { get; }

    /// <summary>The service's page where the user takes Maswadda's right away.</summary>
    string RevokeAddress { get; }

    /// <summary>The service's page where the user chooses what Maswadda may see; null when it has none.</summary>
    string? ChooseRepositoriesAddress { get; }

    /// <summary>Reads the saved sign-in once.</summary>
    Task LoadAsync();

    /// <summary>Signs in, or changes the account; ends when that worked, failed or was cancelled. An older sign-in stays until then.</summary>
    Task SignInAsync();

    void Cancel();

    /// <summary>Removes the sign-in from this PC.</summary>
    /// <returns>True when the service has ended it too. If not, it keeps it until the user revokes it there.</returns>
    Task<bool> SignOutAsync();
}

/// <summary>
/// The one place that knows Maswadda's own app at GitHub. Both values are public, not secrets. They are empty until the
/// owner has registered the app (docs/SIGN-IN-REGISTRATION.md); a setting under Integrations goes before them.
/// </summary>
public static partial class GitHubAppRegistration
{
    public const string DefaultClientId = "";

    /// <summary>The app's name in its address, github.com/apps/NAME.</summary>
    public const string DefaultAppName = "";

    /// <summary>The client ID, or null while there is none.</summary>
    public static string? ClientIdOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string id = settings.GitHubAppClientId?.Trim() is { Length: > 0 } own ? own : DefaultClientId;
        return IsClientId(id) ? id : null;
    }

    public static string? AppNameOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string name = settings.GitHubAppName?.Trim() is { Length: > 0 } own ? own : DefaultAppName;
        return IsAppName(name) ? name : null;
    }

    public static bool IsClientId(string text) => ClientId().IsMatch(text);

    public static bool IsAppName(string text) => AppName().IsMatch(text);

    [GeneratedRegex(@"\A[A-Za-z0-9._\-]{8,80}\z")]
    private static partial Regex ClientId();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9\-]{0,60}\z")]
    private static partial Regex AppName();
}

/// <summary>
/// The one place that knows Maswadda's own app at Microsoft Entra, for Azure DevOps. Its client ID is public, not a secret. It
/// is empty until the owner has registered the app (docs/SIGN-IN-REGISTRATION.md).
/// </summary>
public static partial class AzureDevOpsRegistration
{
    public const string DefaultClientId = "";

    /// <summary>Any work or school account. Microsoft gives personal accounts no token for Azure DevOps in this way.</summary>
    public const string AnyOrganization = "organizations";

    public static string? ClientIdOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string id = settings.AzureDevOpsClientId?.Trim() is { Length: > 0 } own ? own : DefaultClientId;
        return IsClientId(id) ? id : null;
    }

    /// <summary>The tenant for the address of the sign-in page; one that can't be used counts as not set.</summary>
    public static string TenantOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.AzureDevOpsTenant?.Trim() is { Length: > 0 } own && IsTenant(own) ? own.ToLowerInvariant() : AnyOrganization;
    }

    public static bool IsClientId(string text) => Guid.TryParseExact(text, "D", out _);

    /// <summary>An ID or a domain such as "contoso.com". It becomes a part of an address, so nothing else may be in it.</summary>
    public static bool IsTenant(string text) => Guid.TryParseExact(text, "D", out _) || text == AnyOrganization || (text.Length <= 200 && Domain().IsMatch(text));

    [GeneratedRegex(@"\A(?:[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}\z")]
    private static partial Regex Domain();
}

/// <summary>
/// The one place that knows which GitLab servers there are: gitlab.com, and the server that the user has typed in Settings.
/// Nothing else can add one. The client IDs ("Application ID" on GitLab) are public, not secrets.
/// </summary>
public static class GitLabServers
{
    public const string Home = "gitlab.com";

    /// <summary>Maswadda's own application on gitlab.com. Empty until the owner has registered it (docs/SIGN-IN-REGISTRATION.md).</summary>
    public const string DefaultClientId = "";

    private static readonly string[] OtherServices = [Home, "github.com", "githubusercontent.com", "azure.com", "visualstudio.com", "windows.net"];

    /// <summary>The user's own server, or null.</summary>
    public static string? OwnServerOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return HostOf(settings.GitLabServer);
    }

    public static bool IsKnown(string server, AppSettings? settings) => server == Home || (settings is not null && server == OwnServerOf(settings));

    /// <summary>The client ID at one server, or null while there is none.</summary>
    public static string? ClientIdOf(AppSettings settings, string server)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string id = server == Home
            ? settings.GitLabClientId?.Trim() is { Length: > 0 } own ? own : DefaultClientId
            : server == OwnServerOf(settings) ? settings.GitLabServerClientId?.Trim() ?? string.Empty : string.Empty;
        return GitHubAppRegistration.IsClientId(id) ? id : null;
    }

    /// <summary>The host of a typed address such as "git.example.com" or "https://git.example.com/"; null when it is not one that Maswadda can use.</summary>
    public static string? HostOf(string? typed)
    {
        string text = typed?.Trim() ?? string.Empty;
        text = text.Contains("://", StringComparison.Ordinal) ? text : $"https://{text}";
        return text.Length <= 300 && Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4
            && uri.IdnHost.ToLowerInvariant() is var host && !OtherServices.Any(o => host == o || host.EndsWith($".{o}", StringComparison.Ordinal)) ? host : null;
    }
}
