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
    RepositoryService Service { get; }

    /// <summary>Kept in memory, so it can be read on the window's thread.</summary>
    RepositorySignInState State { get; }

    /// <summary>Raised on any thread.</summary>
    event Action? Changed;

    /// <summary>The service's own page where the code is typed. It is fixed: an answer can't choose it.</summary>
    string CodeAddress { get; }

    /// <summary>The service's page where the user takes Maswadda's right away.</summary>
    string RevokeAddress { get; }

    /// <summary>The service's page where the user chooses what Maswadda may see.</summary>
    string ChooseRepositoriesAddress { get; }

    /// <summary>Reads the saved sign-in once.</summary>
    Task LoadAsync();

    /// <summary>Signs in, or changes the account; ends when that worked, failed or was cancelled. An older sign-in stays until then.</summary>
    Task SignInAsync();

    void Cancel();

    /// <summary>Removes the sign-in from this PC. The service keeps it until the user revokes it there.</summary>
    Task SignOutAsync();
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
