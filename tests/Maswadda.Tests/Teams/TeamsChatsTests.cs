using System.Diagnostics;
using System.Net;
using System.Net.Http;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Application.Teams;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Teams;
using Maswadda.Tests.Repositories;
using Xunit;

namespace Maswadda.Tests.Teams;

/// <summary>What is asked of Microsoft, where the sign-in goes, and what a message becomes.</summary>
public sealed class TeamsChatsTests : IDisposable
{
    private readonly TeamsKit _kit = new();

    private FakeGitHub Web => _kit.Web;

    public void Dispose() => _kit.Dispose();

    // ---------------------------------------------------------------- the sign-in

    [Fact]
    public async Task SignIn_AsksForFourRights_AndKeepsTheTokensEncrypted()
    {
        await _kit.SignInAsync();
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedIn, TeamsKit.Account), _kit.SignIn.State);
        string body = WebUtility.UrlDecode(Web.Snapshot()[0].Body);
        const string Graph = "https://graph.microsoft.com";
        Assert.EndsWith($"scope={Graph}/Chat.Read {Graph}/ChatMessage.Send {Graph}/User.Read offline_access", body, StringComparison.Ordinal);
        Assert.Contains($"client_id={TeamsKit.ClientId}", body, StringComparison.Ordinal);
        Assert.All(TeamsKit.Secrets, s => Assert.DoesNotContain(s, _kit.FileText + _kit.Log.Text + _kit.Settings.Current, StringComparison.Ordinal));
        using TeamsSignInAgain again = new(_kit);
        Assert.Equal(RepositorySignInStatus.SignedIn, await again.StatusAsync());

        // The sign-in for Azure DevOps is another one, and stays as it was.
        await _kit.Azure.LoadAsync();
        Assert.Equal(RepositorySignInStatus.SignedOut, _kit.Azure.State.Status);
        Assert.Null(await ((IRepositoryTokenSource)_kit.Azure).GetTokenAsync(RepositoryService.AzureDevOps, null, default));
    }

    [Fact]
    public async Task ATokenForAzureDevOps_IsNeverSentToTeams()
    {
        await _kit.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, "made-up-azure-token-of-the-user");
        Assert.Null(_kit.Tokens.GetToken(RepositoryService.MicrosoftTeams));
        Assert.Equal(RepositoryProblem.NeedsToken, (await _kit.Port.GetChatsAsync()).Problem);
        Assert.Equal(RepositoryProblem.NeedsToken, (await _kit.Port.GetMessagesAsync(TeamsKit.Chat)).Problem);
        Assert.Equal(RepositoryProblem.NeedsToken, (await _kit.Port.SendAsync(TeamsKit.Chat, "hello", "")).Problem);
        Assert.Empty(Web.Requests);
    }

    [Fact]
    public async Task WithoutAnApplicationId_NothingIsAsked()
    {
        using var kit = new TeamsKit(clientId: null);
        await kit.SignIn.SignInAsync();
        Assert.Equal(RepositorySignInStatus.NotSetUp, kit.SignIn.State.Status);
        Assert.Empty(kit.Web.Requests);
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public async Task Chats_HaveTheirTopic_OrTheNamesOfTheOthers()
    {
        await _kit.SignInAsync();
        _kit.OfferChats();
        TeamsPage<TeamsChat> page = (await _kit.Port.GetChatsAsync()).Value!;
        Assert.Equal(
            [("Release team", TeamsChatKind.Group, "Sara, Lina"), ("Sara", TeamsChatKind.OneToOne, "Sara"), ("Weekly planning", TeamsChatKind.Meeting, "Lina")],
            page.Items.Select(c => (c.Name, c.Kind, c.People)));
        Assert.Null(page.Next);
        await _kit.Port.GetChatsAsync();
        Assert.Equal(1, Web.Count(HttpMethod.Get, "me?$select=id")); // who the user is, once
        Assert.All(Web.Snapshot().Where(r => r.Address.Host == "graph.microsoft.com"), r => Assert.Equal(TeamsKit.Access, r.Token));
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/v1.0/me/chats?$skiptoken=x", true)]
    [InlineData("https://graph.microsoft.com/v1.0/users('abc')/chats?$skiptoken=x", true)]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages?$skiptoken=x", false)]
    [InlineData("https://graph.microsoft.com/beta/me/chats", false)]
    [InlineData("https://graph.microsoft.com.example.com/v1.0/me/chats", false)]
    [InlineData("https://graph.microsoft.com@example.com/v1.0/me/chats", false)]
    [InlineData("http://graph.microsoft.com/v1.0/me/chats", false)]
    public async Task TheNextPart_IsReadOnlyFromTheSameList(string next, bool isRead)
    {
        await _kit.SignInAsync();
        Web.Get(next, """{"value":[]}""");
        await _kit.Port.GetChatsAsync(); // fails, and asks who the user is
        int before = Web.Snapshot().Length;
        Assert.Equal(isRead, (await _kit.Port.GetChatsAsync(next)).Value is not null);
        Assert.Equal(before + (isRead ? 1 : 0), Web.Snapshot().Length);
    }

    [Fact]
    public async Task Messages_SayWhoWhenAndWhat()
    {
        await _kit.SignInAsync();
        const string Quote = """,{"id":"77","contentType":"messageReference","content":"{\"messagePreview\":\"Is it <b>out</b>?\",\"messageSender\":{\"user\":{\"displayName\":\"Lina\"}}}"}""";
        _kit.OfferMessages(
            TeamsKit.Message(6, "<attachment id=\"77\"></attachment><p>Yes</p>", "Omar", "html", $$""","lastEditedDateTime":"2026-12-27T08:10:00Z","attachments":[{"id":"f1","contentType":"reference","name":"plan.docx"}{{Quote}}]"""),
            TeamsKit.Message(5, "", "Sara", "html", ""","deletedDateTime":"2026-12-27T08:10:00Z" """),
            """{"id":"4","messageType":"unknownFutureValue","createdDateTime":"2026-12-27T08:00:04Z","from":null,"body":{"contentType":"html","content":"<systemEventMessage/>"},"eventDetail":{"@odata.type":"#microsoft.graph.chatRenamedEventMessageDetail","chatDisplayName":"Release"}}""",
            """{"id":"3","messageType":"systemEventMessage","createdDateTime":"2026-12-27T08:00:03Z","eventDetail":{"@odata.type":"#microsoft.graph.teamsAppInstalledEventMessageDetail"}}""",
            TeamsKit.Message(2, "a <b> c", "Sara"));
        TeamsPage<TeamsMessage> page = (await _kit.Port.GetMessagesAsync(TeamsKit.Chat)).Value!;
        Assert.Equal(["> Lina: Is it out?\nYes\nplan.docx", "This message was deleted.", "The chat is now called “Release”", "a <b> c"], page.Items.Select(m => m.Text));
        Assert.Equal([true, false, false, false], page.Items.Select(m => m.IsMine));
        Assert.Equal((true, TeamsMessageKind.Deleted, TeamsMessageKind.Event), (page.Items[0].IsEdited, page.Items[1].Kind, page.Items[2].Kind));
        Assert.True(page.Items[0].Parts.Single(p => p.Text == "plan.docx").OpensTeams);
        Uri asked = Web.Snapshot()[^1].Address;
        Assert.Equal($"{TeamsKit.Graph}me/chats/19%3Arelease_made-up%40thread.v2/messages?$top=20&$orderby=createdDateTime%20desc", asked.AbsoluteUri);
    }

    // ---------------------------------------------------------------- sending

    [Fact]
    public async Task AMessage_GoesAsPlainText_AndTwoNeverInOneSecond()
    {
        await _kit.SignInAsync();
        _kit.TakeMessages();
        const string Text = "<b>not bold</b> & \"so\"\nسطر ثان 👍";
        RepositoryResult<TeamsMessage> sent = await _kit.Port.SendAsync(TeamsKit.Chat, Text, TeamsKit.Account);
        Assert.Equal((Text, true), (sent.Value!.Text, sent.Value.IsMine));
        (_, Uri address, _, string body) = Web.Snapshot()[^1];
        Assert.Equal($"{TeamsKit.Graph}chats/19%3Arelease_made-up%40thread.v2/messages", address.AbsoluteUri);
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(("text", Text), (json.RootElement.GetProperty("body").GetProperty("contentType").GetString(), json.RootElement.GetProperty("body").GetProperty("content").GetString()));
        Assert.Empty(_kit.Waited);
        await _kit.Port.SendAsync(TeamsKit.Chat, "next", TeamsKit.Account);
        Assert.Equal(TimeSpan.FromMilliseconds(1_200), Assert.Single(_kit.Waited));
    }

    [Fact]
    public async Task AnAnswerThatIsLost_IsUnsure_AndIsNotSentAgain()
    {
        await _kit.SignInAsync();
        _kit.TakeMessages();
        Web.LoseAnswerOf = HttpMethod.Post;
        RepositoryResult<TeamsMessage> sent = await _kit.Port.SendAsync(TeamsKit.Chat, "once", TeamsKit.Account);
        Assert.Equal(RepositoryProblem.Unsure, sent.Problem);
        Assert.Contains("may have been sent or not", sent.Message, StringComparison.Ordinal);
        Assert.Equal(1, _kit.Sent);
    }

    [Fact]
    public async Task WhenMicrosoftSaysWait_NothingIsAskedUntilThen()
    {
        await _kit.SignInAsync();
        _kit.OfferChats();
        await _kit.Port.GetChatsAsync();
        Web.On(HttpMethod.Post, TeamsKit.Graph, _ => FakeGitHub.Json("""{"error":{"code":"TooManyRequests","message":"x"}}""", HttpStatusCode.TooManyRequests, ("Retry-After", "40")));
        Assert.Equal(RepositoryProblem.RateLimit, (await _kit.Port.SendAsync(TeamsKit.Chat, "hello", TeamsKit.Account)).Problem);
        int before = Web.Snapshot().Length;
        _kit.Clock.UtcNow += TimeSpan.FromSeconds(38);
        Assert.Equal(RepositoryProblem.RateLimit, (await _kit.Port.GetChatsAsync()).Problem);
        Assert.Equal(RepositoryProblem.RateLimit, (await _kit.Port.GetMessagesAsync(TeamsKit.Chat)).Problem);
        Assert.Equal(RepositoryProblem.RateLimit, (await _kit.Port.SendAsync(TeamsKit.Chat, "hello", TeamsKit.Account)).Problem);
        Assert.Equal(before, Web.Snapshot().Length);
        _kit.Clock.UtcNow += TimeSpan.FromSeconds(3);
        Assert.NotNull((await _kit.Port.GetChatsAsync()).Value);
    }

    [Fact]
    public async Task AnotherAccount_ANonsenseChat_AndATooLongText_SendNothing()
    {
        await _kit.SignInAsync();
        Assert.Equal(RepositoryProblem.NotAllowed, (await _kit.Port.SendAsync(TeamsKit.Chat, "hello", "eve@fabrikam.com")).Problem);
        Assert.Equal(RepositoryProblem.NotFound, (await _kit.Port.SendAsync("19:x/../../me", "hello", TeamsKit.Account)).Problem);
        Assert.Equal(RepositoryProblem.NotAllowed, (await _kit.Port.SendAsync(TeamsKit.Chat, new string('a', TeamsAddress.LongestMessage + 1), TeamsKit.Account)).Problem);
        Assert.Equal(0, _kit.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, RepositoryProblem.NoAccess, "administrator")]
    [InlineData(HttpStatusCode.NotFound, RepositoryProblem.NotFound, "did not find this chat")]
    [InlineData(HttpStatusCode.Unauthorized, RepositoryProblem.TokenRefused, "Sign in again")]
    public async Task ARefusal_IsSaidInWords(HttpStatusCode status, RepositoryProblem problem, string words)
    {
        await _kit.SignInAsync();
        Web.Get($"{TeamsKit.Graph}me/chats", """{"error":{"code":"x","message":"x"}}""", status);
        RepositoryResult<TeamsPage<TeamsChat>> result = await _kit.Port.GetChatsAsync();
        Assert.Equal(problem, result.Problem);
        Assert.Contains(words, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Azure", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("epositor", result.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the text of a message

    [Theory]
    [InlineData("<p>One</p>\n<p>Two<br>three</p>", "One\nTwo\nthree")]
    [InlineData("<div>a &lt;b&gt; &amp; c&nbsp;d</div>", "a <b> & c d")]
    [InlineData("Hi <at id=\"0\">Sara Ali</at>, <emoji id=\"like\" alt=\"👍\" title=\"Like\"></emoji>", "Hi @Sara Ali, 👍")]
    [InlineData("<ul><li>one</li><li>two</li></ul>end", "• one\n• two\nend")]
    [InlineData("<codeblock class=\"x\"><code>if (a)<br>  b();</code></codeblock>", "if (a)\n  b();")]
    [InlineData("x<script>alert(1)</script><style>p{}</style>y", "xy")]
    [InlineData("x<script>alert(1)", "x")]
    [InlineData("1 < 2 and 3 > 2", "1 < 2 and 3 > 2")]
    [InlineData("a<img src=\"https://x.example/p.png\" onerror=\"alert(1)\">b", "aPictureb")]
    [InlineData("a<img alt=\"🙂\" itemtype=\"http://schema.skype.com/Emoji\" src=\"x\">", "a🙂")]
    [InlineData("a\u202Eb\u2066c\0d", "abcd")]
    [InlineData("<b title=\"a > b\">x</b><!-- <p>no</p> -->y", "xy")]
    [InlineData("مرحبا <b>يا</b> فريق", "مرحبا يا فريق")]
    [InlineData("<p", "")]
    public void Html_BecomesText(string html, string text) => Assert.Equal(text, string.Concat(TeamsText.FromHtml(html).Select(p => p.Text)));

    [Theory]
    [InlineData("<a href=\"https://example.com/a?b=1&amp;c=2\">the plan</a>", "the plan", "https://example.com/a?b=1&c=2")]
    [InlineData("<a href='https://evil.example/x'>https://bank.example/login</a>", "https://evil.example/x", "https://evil.example/x")]
    [InlineData("<a href='https://evil.example/x'>www.bank.example</a>", "https://evil.example/x", "https://evil.example/x")]
    [InlineData("<a href=\"https://www.example.com/x\">https://example.com/x</a>", "https://example.com/x", "https://www.example.com/x")]
    [InlineData("<a href=\"javascript:alert(1)\">click</a>", "click", null)]
    [InlineData("<a href=\"file:///C:/x.exe\">click</a>", "click", null)]
    [InlineData("<a href=\"ms-settings:\">click</a>", "click", null)]
    [InlineData("<a href=\"https://bank.example@evil.example/\">click</a>", "click", null)]
    [InlineData("see https://example.com/a.", "https://example.com/a", "https://example.com/a")]
    public void ALink_OpensOnlyAWebAddress_AndShowsTheRealOne(string html, string text, string? address)
    {
        TeamsPart part = TeamsText.FromHtml(html).First(p => p.Text == text);
        Assert.Equal(address, part.Address);
        Assert.False(part.OpensTeams);
    }

    [Fact]
    public void AHugeMessage_IsReadQuickly()
    {
        string[] all = [.. new[] { "<", "<a href=\"", "<a href=\"https://x.example/\">", "<img ", "&#", "<!--", "<at>", "https://x.example/ ", "<a =\"" }.Select(p => string.Concat(Enumerable.Repeat(p, 400_000 / p.Length)))];
        long began = Stopwatch.GetTimestamp();
        Assert.All(all, h => TeamsText.FromHtml(h));
        Assert.InRange(Stopwatch.GetElapsedTime(began).TotalSeconds, 0, 4);
    }

    // ---------------------------------------------------------------- what is stored

    [Theory]
    [InlineData("19:release_made-up@thread.v2", true)]
    [InlineData("19:8ea0e38b-efb3_877@unq.gbl.spaces", true)]
    [InlineData("48:notes", true)]
    [InlineData("19:x/../../me", false)]
    [InlineData("19:x?y=1", false)]
    [InlineData("19:x%2F", false)]
    [InlineData("19:x\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyAChatId_IsKept(string? id, bool isKept)
    {
        var core = new TeamsChatElementCore();
        core.Set(id, "Release\u202E team");
        Assert.Equal(!isKept, core.IsEmpty);
        Assert.Equal(isKept, TeamsChatElementCore.Load(core.Save()).Data.Name == "Release team");
        Assert.Equal(string.Empty, core.ToPlainText());
    }

    [Fact]
    public void Links_ToTeams_GoOnlyToTeams()
    {
        Assert.Equal("https://teams.microsoft.com/l/chat/19%3Ax%40thread.v2/conversations", TeamsAddress.Of("19:x@thread.v2"));
        Assert.StartsWith("https://teams.microsoft.com/l/message/19%3Ax%40thread.v2/1700?context=", TeamsAddress.Of("19:x@thread.v2", "1700"), StringComparison.Ordinal);
        Assert.EndsWith("/conversations", TeamsAddress.Of("19:x@thread.v2", "1/../x"), StringComparison.Ordinal);
    }

    /// <summary>Another start of the app.</summary>
    private sealed class TeamsSignInAgain(TeamsKit kit) : IDisposable
    {
        private readonly TeamsSignIn _signIn = kit.NewSignIn();

        public async Task<RepositorySignInStatus> StatusAsync()
        {
            await _signIn.LoadAsync();
            return _signIn.State.Status;
        }

        public void Dispose() => _signIn.Dispose();
    }
}
