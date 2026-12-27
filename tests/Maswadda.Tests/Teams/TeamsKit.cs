using System.Net;
using System.Net.Http;
using System.Text.Json;
using Maswadda.Application.Models;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Security;
using Maswadda.Infrastructure.Teams;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Teams;

/// <summary>Microsoft in memory: the sign-in pages and Microsoft Graph. No request leaves the test and no real sign-in is read.</summary>
internal sealed class TeamsKit : IDisposable
{
    public const string ClientId = "11111111-2222-3333-4444-555555555555";
    public const string Me = "00000000-0000-0000-0000-00000000000a";
    public const string Chat = "19:release_made-up@thread.v2";
    public const string Other = "19:sara_made-up@unq.gbl.spaces";
    public const string Graph = "https://graph.microsoft.com/v1.0/";
    public const string SignInPages = "https://login.microsoftonline.com/organizations/oauth2/v2.0";
    public const string Account = "omar@fabrikam.com";

    public static readonly string Access = $"made-up-teams-access-{new string('a', 2_000)}";
    public static readonly string Refresh = $"made-up-teams-refresh-{new string('b', 1_200)}";
    public static readonly string[] Secrets = [Access, Refresh, "made-up-device"];

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaTeams_").FullName;

    public TeamsKit(string? clientId = ClientId)
    {
        Settings = new InMemorySettingsService(AppSettings.Default with { AzureDevOpsClientId = clientId });
        Store = new RepositorySignInStore(new MaswaddaStorageOptions { DataDirectory = _folder }, new DpapiSecretProtector(), Log.For<RepositorySignInStore>());
        Tokens = new RepositoryTokenStore(Settings, new DpapiSecretProtector());
        SignIn = NewSignIn();
        Azure = new AzureDevOpsSignIn(Store, Settings, Clock, Log.For<AzureDevOpsSignIn>(), Web);
        Api = new RepositoryApi(Tokens, Clock, Web, [Azure, SignIn], Settings);
        Port = new TeamsChats(Api, SignIn, Clock, (time, _) =>
        {
            Waited.Add(time);
            Clock.UtcNow += time;
            return Task.CompletedTask;
        });
        Web.Get($"{Graph}me?$select=id", $$"""{"id":"{{Me}}"}""");
        Web.Get($"{Graph}me?$select=userPrincipalName", $$"""{"userPrincipalName":"{{Account}}"}""");
    }

    public FakeGitHub Web { get; } = new();

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));

    public InMemorySettingsService Settings { get; }

    public RecordedLog Log { get; } = new();

    public RepositorySignInStore Store { get; }

    public RepositoryTokenStore Tokens { get; }

    public TeamsSignIn SignIn { get; }

    public AzureDevOpsSignIn Azure { get; }

    public RepositoryApi Api { get; }

    public TeamsChats Port { get; }

    public List<TimeSpan> Waited { get; } = [];

    /// <summary>Holds the page where the code is typed until it is completed.</summary>
    public TaskCompletionSource? Typing { get; set; }

    public string FileText => File.ReadAllText(Path.Combine(_folder, "repository-sign-ins.json"));

    /// <summary>Requests for messages of the chat.</summary>
    public int Looks => Web.Count(HttpMethod.Get, "/messages");

    public int Sent => Web.Count(HttpMethod.Post, "/messages");

    public static string Messages(string? next, params string[] messages) => $$"""{ {{(next is null ? "" : $"\"@odata.nextLink\":\"{next}\",")}} "value":[{{string.Join(',', messages)}}]}""";

    public static string Message(int id, string text, string from = "Sara", string kind = "text", string more = "", int minute = 0)
    {
        string who = from == "Omar" ? Me : $"id-of-{from}";
        return $$$"""{"id":"{{{1_700_000_000_000 + id}}}","messageType":"message","createdDateTime":"2026-12-27T08:{{{minute:00}}}:{{{id % 60:00}}}Z","from":{"user":{"id":"{{{who}}}","displayName":"{{{from}}}"}},"body":{"contentType":"{{{kind}}}","content":{{{JsonSerializer.Serialize(text)}}} }{{{more}}} }""";
    }

    public static string ChatJson(string id, string? topic, string kind, params string[] people) =>
        $$"""{"id":"{{id}}","topic":{{JsonSerializer.Serialize(topic)}},"chatType":"{{kind}}","members":[{"userId":"{{Me}}","displayName":"Omar"}{{string.Concat(people.Select(p => $",{{\"userId\":\"id-of-{p}\",\"displayName\":\"{p}\"}}"))}}]}""";

    public TeamsSignIn NewSignIn() => new(Store, Settings, Clock, Log.For<TeamsSignIn>(), Web, async (time, ct) =>
    {
        Clock.UtcNow += time;
        await (Typing?.Task.WaitAsync(ct) ?? Task.CompletedTask);
        await Task.Yield();
    });

    public void OfferSignIn()
    {
        Web.Post($"{SignInPages}/devicecode", """{"device_code":"made-up-device","user_code":"GJJQ5VR8K","verification_uri":"https://example.com/not-here","expires_in":900,"interval":5,"message":"x"}""");
        Web.Post($"{SignInPages}/token", $$"""{"token_type":"Bearer","scope":"x","expires_in":3599999,"access_token":"{{Access}}","refresh_token":"{{Refresh}}"}""");
    }

    public async Task SignInAsync()
    {
        OfferSignIn();
        await SignIn.SignInAsync();
    }

    public void OfferChats() => Web.Get($"{Graph}me/chats?", $$"""{"value":[{{ChatJson(Chat, "Release team", "group", "Sara", "Lina")}},{{ChatJson(Other, null, "oneOnOne", "Sara")}},{{ChatJson("19:meeting_x@thread.v2", "Weekly planning", "meeting", "Lina")}}]}""");

    public void OfferMessages(params string[] newestFirst) => Web.Get($"{Graph}me/chats/{Uri.EscapeDataString(Chat)}/messages", Messages(null, newestFirst));

    /// <summary>Takes a message and answers with it.</summary>
    public void TakeMessages(int id = 900) => Web.On(HttpMethod.Post, $"{Graph}chats/{Uri.EscapeDataString(Chat)}/messages", body =>
        FakeGitHub.Json(Message(id++, JsonDocument.Parse(body).RootElement.GetProperty("body").GetProperty("content").GetString()!, "Omar", minute: 59), HttpStatusCode.Created));

    public void Dispose()
    {
        Port.Dispose();
        SignIn.Dispose();
        Azure.Dispose();
        Api.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}
