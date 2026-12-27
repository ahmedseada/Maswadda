using System.Text.Json;
using Maswadda.Application.Calendar;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Application.Teams;
using Maswadda.Infrastructure.Repositories;

namespace Maswadda.Infrastructure.Teams;

/// <summary>
/// Microsoft Graph v1.0 for the Teams Chat card: the user's chats, the messages of one, and sending. Every call is asked for by
/// the user. When Microsoft says to wait (429 with Retry-After), nothing at all is asked until then.
/// </summary>
public sealed class TeamsChats : ITeamsPort, IDisposable
{
    private const string Root = "https://graph.microsoft.com/v1.0/";
    private const string Read = "Chat.Read";
    private const string Send = "ChatMessage.Send";
    private const int MessagesAtOnce = 20;
    private const int LongestAttachments = 50;

    /// <summary>Microsoft takes one message a second from a user (learn.microsoft.com/graph/throttling-limits).</summary>
    private static readonly TimeSpan BetweenSends = TimeSpan.FromMilliseconds(1_200);

    /// <summary>When Microsoft does not say how long to wait.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestRest = TimeSpan.FromHours(1);

    private readonly RepositoryApi _api;
    private readonly TeamsSignIn _signIn;
    private readonly IDateTimeProvider _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly Lock _gate = new();
    private DateTimeOffset _restUntil;
    private DateTimeOffset _sentAt;
    private (string Account, string Id)? _me;

    /// <param name="delay">Waits between two messages; tests replace it.</param>
    public TeamsChats(RepositoryApi api, TeamsSignIn signIn, IDateTimeProvider clock, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _signIn = signIn;
        _clock = clock;
        _delay = delay ?? Task.Delay;
        _signIn.Changed += OnSignInChanged;
    }

    public IRepositorySignIn SignIn => _signIn;

    public void Dispose()
    {
        _signIn.Changed -= OnSignInChanged;
        _sending.Dispose();
    }

    public Task<RepositoryResult<TeamsPage<TeamsChat>>> GetChatsAsync(string? next = null, CancellationToken ct = default) => AskAsync(async () =>
    {
        string me = await MeAsync(ct).ConfigureAwait(false);
        string path = next is null
            ? "me/chats?$expand=members&$top=50&$orderby=lastMessagePreview/createdDateTime%20desc"
            : NextPath(next, p => p is "chats" or "me/chats" || (p.StartsWith("users", StringComparison.Ordinal) && p.EndsWith("/chats", StringComparison.Ordinal)));
        JsonElement json = (await _api.GetAsync(RepositoryService.MicrosoftTeams, path, Read, ct).ConfigureAwait(false)).Json;
        return new TeamsPage<TeamsChat>([.. json.Each("value").Select(c => Chat(c, me)).OfType<TeamsChat>()], NextOf(json));
    });

    public Task<RepositoryResult<TeamsPage<TeamsMessage>>> GetMessagesAsync(string chat, string? next = null, CancellationToken ct = default) => AskAsync(async () =>
    {
        CheckChat(chat);
        string me = await MeAsync(ct).ConfigureAwait(false);
        string path = next is null
            ? $"me/chats/{Uri.EscapeDataString(chat)}/messages?$top={MessagesAtOnce}&$orderby=createdDateTime%20desc"
            : NextPath(next, p => p.EndsWith($"chats/{chat}/messages", StringComparison.Ordinal) || p.EndsWith($"chats('{chat}')/messages", StringComparison.Ordinal));
        JsonElement json = (await _api.GetAsync(RepositoryService.MicrosoftTeams, path, Read, ct).ConfigureAwait(false)).Json;
        return new TeamsPage<TeamsMessage>([.. json.Each("value").Select(m => Message(m, me)).OfType<TeamsMessage>()], NextOf(json));
    });

    public Task<RepositoryResult<TeamsMessage>> SendAsync(string chat, string text, string account, CancellationToken ct = default) => AskAsync(async () =>
    {
        CheckChat(chat);
        if (string.IsNullOrWhiteSpace(text) || text.Length > TeamsAddress.LongestMessage)
        {
            throw new RepositoryException(RepositoryProblem.NotAllowed, $"A message can have up to {TeamsAddress.LongestMessage:N0} characters.");
        }

        await _sending.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckRest(); // the message before this one may have been told to wait
            TimeSpan wait = _sentAt + BetweenSends - _clock.UtcNow;
            if (wait > TimeSpan.Zero && wait <= BetweenSends)
            {
                await _delay(wait, ct).ConfigureAwait(false);
            }

            string me = await MeAsync(ct).ConfigureAwait(false);
            if (_signIn.State.Account != account)
            {
                throw new RepositoryException(RepositoryProblem.NotAllowed, "Another account is signed in now. Nothing was sent.");
            }

            try
            {
                // As text: Teams shows every sign in it as it was typed, and nothing in it is HTML.
                RepositoryAnswer answer = await _api.ChangeAsync(
                    RepositoryService.MicrosoftTeams, HttpMethod.Post, $"chats/{Uri.EscapeDataString(chat)}/messages", new { body = new { contentType = "text", content = text } }, Send, ct).ConfigureAwait(false);
                return Message(answer.Json, me) ?? new TeamsMessage(string.Empty, _clock.UtcNow, string.Empty, true, TeamsMessageKind.Message, false, TeamsText.FromText(text));
            }
            catch (RepositoryException ex) when (ex.Problem == RepositoryProblem.Unsure)
            {
                throw new RepositoryException(RepositoryProblem.Unsure, "Microsoft Teams did not answer, so this may have been sent or not. Look in the chat before you send it again.");
            }
            finally
            {
                _sentAt = _clock.UtcNow;
            }
        }
        finally
        {
            _sending.Release();
        }
    });

    private static void CheckChat(string chat)
    {
        if (!TeamsAddress.IsChat(chat))
        {
            throw new RepositoryException(RepositoryProblem.NotFound, "This is not a Teams chat. Choose one.");
        }
    }

    /// <summary>The address that Microsoft gave for the next part, only when it is the same list on the same server.</summary>
    private static string NextPath(string next, Func<string, bool> isSame) =>
        next.StartsWith(Root, StringComparison.Ordinal) && Uri.TryCreate(next, UriKind.Absolute, out Uri? address) && isSame(Uri.UnescapeDataString(address.AbsolutePath)["/v1.0/".Length..])
            ? next[Root.Length..]
            : throw new RepositoryException(RepositoryProblem.Failed, "Microsoft Teams sent an answer that Maswadda can't read. Try again later.");

    private static string? NextOf(JsonElement json) => json.At("@odata.nextLink").Raw() is { Length: > 0 and < 8_000 } next ? next : null;

    private static TeamsChat? Chat(JsonElement json, string me)
    {
        string id = json.At("id").Raw();
        if (!TeamsAddress.IsChat(id))
        {
            return null;
        }

        TeamsChatKind kind = json.Line("chatType") switch
        {
            "oneOnOne" => TeamsChatKind.OneToOne,
            "meeting" => TeamsChatKind.Meeting,
            _ => TeamsChatKind.Group
        };
        string[] others = [.. json.Each("members").Where(m => m.Line("userId") != me).Select(m => m.Line("displayName")).Where(n => n.Length > 0)];
        string people = string.Join(", ", others);
        string name = json.Line("topic") is { Length: > 0 } topic ? topic
            : others.Length > 4 ? $"{string.Join(", ", others[..3])} and {others.Length - 3} more"
            : people.Length > 0 ? people
            : kind switch { TeamsChatKind.OneToOne => "A chat", TeamsChatKind.Meeting => "A meeting", _ => "A group" };
        return new TeamsChat(id, name, kind, people);
    }

    /// <summary>Null for what is not worth a line, for example a technical event.</summary>
    private static TeamsMessage? Message(JsonElement json, string me)
    {
        string id = json.Line("id");
        if (id.Length == 0 || json.Date("createdDateTime") is not { } at)
        {
            return null;
        }

        string from = json.Line("from", "user", "displayName") is { Length: > 0 } user ? user
            : json.Line("from", "application", "displayName") is { Length: > 0 } app ? app
            : "Unknown";
        bool isMine = me.Length > 0 && json.Line("from", "user", "id") == me;
        if (json.Line("messageType") is not ("message" or ""))
        {
            return EventText(json.At("eventDetail")) is { } text ? new TeamsMessage(id, at, string.Empty, false, TeamsMessageKind.Event, false, [new TeamsPart(text)]) : null;
        }

        if (json.Date("deletedDateTime") is not null)
        {
            return new TeamsMessage(id, at, from, isMine, TeamsMessageKind.Deleted, false, [new TeamsPart("This message was deleted.")]);
        }

        TeamsAttachment[] attachments = [.. json.Each("attachments").Take(LongestAttachments).Select(Attachment)];
        string content = json.At("body", "content").Raw();
        IReadOnlyList<TeamsPart> parts = string.Equals(json.Line("body", "contentType"), "html", StringComparison.OrdinalIgnoreCase) ? TeamsText.FromHtml(content, attachments) : TeamsText.FromText(content, attachments);
        return new TeamsMessage(id, at, from, isMine, TeamsMessageKind.Message, json.Date("lastEditedDateTime") is not null, parts.Count > 0 ? parts : [new TeamsPart("Something that only Teams can show", OpensTeams: true)]);
    }

    private static TeamsAttachment Attachment(JsonElement json)
    {
        string id = json.Line("id");
        string kind = json.Line("contentType");
        if (kind == "messageReference")
        {
            try
            {
                using JsonDocument quoted = JsonDocument.Parse(json.At("content").Raw());
                string who = quoted.RootElement.Line("messageSender", "user", "displayName");
                string what = OutsideText.Clean(string.Concat(TeamsText.FromHtml(quoted.RootElement.At("messagePreview").Raw()).Select(p => p.Text)), 200);
                return new TeamsAttachment(id, who.Length > 0 ? $"{who}: {what}" : what, IsQuote: true);
            }
            catch (JsonException)
            {
                return new TeamsAttachment(id, "An earlier message", IsQuote: true);
            }
        }

        string name = json.Line("name");
        return new TeamsAttachment(id, name.Length > 0 ? name : kind == "reference" ? "File" : "Card", IsQuote: false);
    }

    private static string? EventText(JsonElement detail) => detail.Line("@odata.type") switch
    {
        "#microsoft.graph.chatRenamedEventMessageDetail" => detail.Line("chatDisplayName") is { Length: > 0 } name ? $"The chat is now called “{name}”" : "The chat got another name",
        "#microsoft.graph.membersAddedEventMessageDetail" or "#microsoft.graph.membersJoinedEventMessageDetail" => "Somebody came into the chat",
        "#microsoft.graph.membersDeletedEventMessageDetail" or "#microsoft.graph.membersLeftEventMessageDetail" => "Somebody left the chat",
        "#microsoft.graph.callStartedEventMessageDetail" => "A call started",
        "#microsoft.graph.callEndedEventMessageDetail" => "A call ended",
        _ => null
    };

    private void OnSignInChanged()
    {
        lock (_gate)
        {
            if (_me is { } me && (_signIn.State.Status != RepositorySignInStatus.SignedIn || _signIn.State.Account != me.Account))
            {
                _me = null;
            }
        }
    }

    /// <summary>The user's ID, asked once for each account: it tells the user's own messages from those of others.</summary>
    private async Task<string> MeAsync(CancellationToken ct)
    {
        if (!await _api.HasTokenAsync(RepositoryService.MicrosoftTeams, ct).ConfigureAwait(false))
        {
            throw new RepositoryException(RepositoryProblem.NeedsToken, "Sign in to Microsoft Teams first.");
        }

        string account = _signIn.State.Account;
        lock (_gate)
        {
            if (_me is { } known && known.Account == account)
            {
                return known.Id;
            }
        }

        string id = (await _api.GetAsync(RepositoryService.MicrosoftTeams, "me?$select=id", "User.Read", ct).ConfigureAwait(false)).Json.Line("id");
        lock (_gate)
        {
            _me = _signIn.State.Account == account ? (account, id) : null;
        }

        return id;
    }

    private void CheckRest()
    {
        DateTimeOffset until;
        lock (_gate)
        {
            until = _restUntil;
        }

        if (_clock.UtcNow < until)
        {
            throw new RepositoryException(RepositoryProblem.RateLimit, $"Microsoft Teams allows no more requests for now. Try again after {until.ToLocalTime():T}.", until);
        }
    }

    private async Task<RepositoryResult<T>> AskAsync<T>(Func<Task<T>> call)
    {
        RepositoryResult<T> result = await RepositoryApi.ResultOfAsync(() =>
        {
            CheckRest();
            return call();
        }).ConfigureAwait(false);
        if (result.Problem == RepositoryProblem.RateLimit)
        {
            DateTimeOffset now = _clock.UtcNow;
            DateTimeOffset until = result.RetryAt ?? now + Rest;
            lock (_gate)
            {
                _restUntil = until < now + LongestRest ? until : now + LongestRest;
            }
        }

        return result;
    }
}
