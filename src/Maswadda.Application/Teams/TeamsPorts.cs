using System.Text.RegularExpressions;
using Maswadda.Application.Repositories;

namespace Maswadda.Application.Teams;

public enum TeamsChatKind
{
    OneToOne = 0,
    Group = 1,
    Meeting = 2
}

/// <summary>A chat that the user is in.</summary>
/// <param name="Name">Its topic, or the names of the others.</param>
/// <param name="People">Everybody in it that Microsoft named (at most 25 for one answer), for the search.</param>
public sealed record TeamsChat(string Id, string Name, TeamsChatKind Kind, string People);

public enum TeamsMessageKind
{
    Message = 0,

    /// <summary>Something that happened in the chat, for example a new name.</summary>
    Event = 1,
    Deleted = 2
}

/// <summary>A piece of a message. Nothing in it is run or loaded.</summary>
/// <param name="Address">A web address to open on a click; null for plain text.</param>
/// <param name="OpensTeams">A picture, a file or a card: a click opens the message in Teams.</param>
public sealed record TeamsPart(string Text, string? Address = null, bool OpensTeams = false);

/// <param name="Id">Microsoft's own; empty when its answer had none.</param>
/// <param name="IsMine">The signed-in user wrote it.</param>
public sealed record TeamsMessage(string Id, DateTimeOffset At, string From, bool IsMine, TeamsMessageKind Kind, bool IsEdited, IReadOnlyList<TeamsPart> Parts)
{
    public string Text => string.Concat(Parts.Select(p => p.Text));
}

/// <summary>One part of a list, the newest first.</summary>
/// <param name="Next">Gives the next part; null at the end.</param>
public sealed record TeamsPage<T>(IReadOnlyList<T> Items, string? Next);

/// <summary>
/// The Teams chats of the signed-in user, through Microsoft Graph. Each call asks once and nothing here asks by itself:
/// Microsoft lets an app look for changes in Teams only once a day, so a chat is read when the user opens or refreshes it
/// (learn.microsoft.com/graph/api/resources/teams-api-overview#polling-requirements). Do not add a timer.
/// </summary>
public interface ITeamsPort
{
    /// <summary>The sign-in of this PC for Teams. It is not among the ones of the Account card.</summary>
    IRepositorySignIn SignIn { get; }

    Task<RepositoryResult<TeamsPage<TeamsChat>>> GetChatsAsync(string? next = null, CancellationToken ct = default);

    Task<RepositoryResult<TeamsPage<TeamsMessage>>> GetMessagesAsync(string chat, string? next = null, CancellationToken ct = default);

    /// <summary>Sends once. <see cref="RepositoryProblem.Unsure"/> means that it may have arrived.</summary>
    /// <param name="account">Who the user was when writing: with another account signed in meanwhile, nothing is sent.</param>
    Task<RepositoryResult<TeamsMessage>> SendAsync(string chat, string text, string account, CancellationToken ct = default);
}

public static partial class TeamsAddress
{
    /// <summary>Half of Microsoft's limit of about 100 KB for one message, also in Arabic.</summary>
    public const int LongestMessage = 20_000;

    /// <summary>An ID of Microsoft for a chat, for example "19:…@thread.v2". It becomes a part of an address, so nothing else may be in it.</summary>
    public static bool IsChat(string? id) => id is not null && ChatId().IsMatch(id);

    /// <summary>The chat in Teams, or one message of it (learn.microsoft.com/microsoftteams/platform/concepts/build-and-test/deep-link-teams).</summary>
    public static string Of(string chat, string? message = null) => message is { Length: > 0 and < 40 } && message.All(char.IsAsciiDigit)
        ? $"https://teams.microsoft.com/l/message/{Uri.EscapeDataString(chat)}/{message}?context=%7B%22contextType%22%3A%22chat%22%7D"
        : $"https://teams.microsoft.com/l/chat/{Uri.EscapeDataString(chat)}/conversations";

    [GeneratedRegex(@"\A[0-9]{1,3}:[A-Za-z0-9_\-.@]{1,300}\z")]
    private static partial Regex ChatId();
}
