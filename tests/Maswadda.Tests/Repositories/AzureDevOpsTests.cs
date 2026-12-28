using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>Azure DevOps and Microsoft's sign-in in memory, with a data folder of their own and no network.</summary>
internal sealed class AzureDevOpsKit : IDisposable
{
    public const string ClientId = "11111111-2222-3333-4444-555555555555";
    public const string Me = "d6245f20-2af8-44f4-9451-8107cb2767db";
    public const string Head = "abc1234567890abc1234567890abc1234567890a";
    public const string Root = "https://dev.azure.com/fabrikam/My%20Project";
    public const string Git = $"{Root}/_apis/git/repositories/web";
    public const string SignInPages = "https://login.microsoftonline.com/organizations/oauth2/v2.0";

    // As long as Microsoft's are.
    public static readonly string Access = $"made-up-entra-access-1-{new string('a', 2_400)}";
    public static readonly string Refresh = $"made-up-entra-refresh-1-{new string('b', 1_500)}";
    public static readonly string Access2 = $"made-up-entra-access-2-{new string('c', 2_400)}";
    public static readonly string Refresh2 = $"made-up-entra-refresh-2-{new string('d', 1_500)}";
    public static readonly string[] Secrets = [Access, Refresh, Access2, Refresh2, "made-up-device"];
    public static readonly RepositoryAddress Web1 = RepositoryAddress.Parse("https://dev.azure.com/fabrikam/My%20Project/_git/web")!;

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaAzure_").FullName;

    public AzureDevOpsKit()
    {
        Settings = new InMemorySettingsService(AppSettings.Default with { AzureDevOpsClientId = ClientId });
        Store = new RepositorySignInStore(new MaswaddaStorageOptions { DataDirectory = _folder }, new DpapiSecretProtector(), Log.For<RepositorySignInStore>());
        Tokens = new RepositoryTokenStore(Settings, new DpapiSecretProtector());
        SignIn = NewSignIn();
        Api = new RepositoryApi(Tokens, Clock, Web, [SignIn], Settings);
        Port = new AzureDevOpsRepository(Api);
        Control = new RepositoryControl([new AzureDevOpsControl(Api)]);
        Web.Get("https://dev.azure.com/fabrikam/_apis/connectionData", $$$"""{"authenticatedUser":{"id":"{{{Me}}}","providerDisplayName":"Sara","properties":{"Account":{"$type":"System.String","$value":"sara@fabrikam.com"} } } }""");
    }

    public FakeGitHub Web { get; } = new();

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    public InMemorySettingsService Settings { get; }

    public RecordedLog Log { get; } = new();

    public RepositorySignInStore Store { get; }

    public RepositoryTokenStore Tokens { get; }

    public AzureDevOpsSignIn SignIn { get; }

    public RepositoryApi Api { get; }

    public AzureDevOpsRepository Port { get; }

    public RepositoryControl Control { get; }

    public Func<CancellationToken, Task>? WhileWaiting { get; set; }

    public string FileText => File.ReadAllText(Path.Combine(_folder, "repository-sign-ins.json"));

    public static string Pair(string access, string refresh)
    {
        string claims = Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"preferred_username":"sara@fabrikam.com","name":"Sara"}"""));
        return $$"""{"token_type":"Bearer","scope":"x","expires_in":3599,"access_token":"{{access}}","refresh_token":"{{refresh}}","id_token":"e30.{{claims}}.x"}""";
    }

    public AzureDevOpsSignIn NewSignIn() => new(Store, Settings, Clock, Log.For<AzureDevOpsSignIn>(), Web, async (time, ct) =>
    {
        Clock.UtcNow += time;
        if (WhileWaiting is { } work)
        {
            await work(ct);
        }

        ct.ThrowIfCancellationRequested();
        await Task.Yield();
    });

    public void OfferCode(string pages = SignInPages) => Web.Post(
        $"{pages}/devicecode", """{"device_code":"made-up-device","user_code":"GJJQ5VR8K","verification_uri":"https://example.com/not-here","expires_in":900,"interval":5,"message":"x"}""");

    public async Task SignInAsync()
    {
        OfferCode();
        Web.Post($"{SignInPages}/token", Pair(Access, Refresh));
        await SignIn.SignInAsync();
    }

    public void Dispose()
    {
        SignIn.Dispose();
        Api.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}

/// <summary>Azure DevOps: signing in at Microsoft, what is read, and where a token goes.</summary>
public sealed class AzureDevOpsTests : IDisposable
{
    private const string Root = AzureDevOpsKit.Root;
    private const string Git = AzureDevOpsKit.Git;
    private readonly AzureDevOpsKit _kit = new();

    private FakeGitHub Web => _kit.Web;

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task SignIn_AsksForTheLeast_ShowsTheName_AndKeepsTheTokensEncrypted()
    {
        await _kit.SignInAsync();
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedIn, "sara@fabrikam.com"), _kit.SignIn.State);
        Assert.Equal("https://microsoft.com/devicelogin", _kit.SignIn.CodeAddress);

        (HttpMethod _, Uri address, string? token, string body) = Web.Snapshot()[0];
        Assert.Equal((AzureDevOpsKit.SignInPages + "/devicecode", null), (address.AbsoluteUri, token));
        string scope = WebUtility.UrlDecode(body.Split("scope=")[1]);
        const string Azure = "499b84ac-1321-427f-aa17-267ca6975798";
        Assert.Equal($"{Azure}/vso.work_write {Azure}/vso.code_write {Azure}/vso.build_execute openid profile offline_access", scope);
        Assert.DoesNotContain("secret", string.Concat(Web.Snapshot().Select(r => r.Body)), StringComparison.Ordinal);
        Assert.All(AzureDevOpsKit.Secrets, s => Assert.DoesNotContain(s, _kit.FileText + _kit.Log.Text + _kit.Settings.Current, StringComparison.Ordinal));

        // Another start of the app reads the same sign-in, and it goes to Azure DevOps as Bearer, unlike a pasted token.
        using AzureDevOpsSignIn again = _kit.NewSignIn();
        await again.LoadAsync();
        Assert.Equal(RepositorySignInStatus.SignedIn, again.State.Status);
        Web.Get($"{Git}/pullrequests", """{"value":[]}""");
        await _kit.Port.GetPageAsync(AzureDevOpsKit.Web1, new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.Open));
        Assert.Equal(("dev.azure.com", AzureDevOpsKit.Access), (Web.Snapshot()[^1].Address.Host, Web.Snapshot()[^1].Token));
        Assert.All(Web.Snapshot().Where(r => r.Address.Host != "dev.azure.com"), r => Assert.Null(r.Token));
    }

    [Fact]
    public async Task ASignIn_IsRenewedInItsOwnTenant_AndEndsWhenMicrosoftSaysNo()
    {
        const string Contoso = "https://login.microsoftonline.com/contoso.com/oauth2/v2.0";
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsTenant = " Contoso.com " });
        _kit.OfferCode(Contoso);
        Web.Post($"{Contoso}/token", AzureDevOpsKit.Pair(AzureDevOpsKit.Access, AzureDevOpsKit.Refresh));
        await _kit.SignIn.SignInAsync();
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsTenant = null });

        _kit.Clock.UtcNow += TimeSpan.FromMinutes(58);
        Web.Post($"{Contoso}/token", AzureDevOpsKit.Pair(AzureDevOpsKit.Access2, AzureDevOpsKit.Refresh2));
        Assert.Equal(AzureDevOpsKit.Access2, await _kit.SignIn.GetTokenAsync(RepositoryService.AzureDevOps, null, default));
        string body = Web.Snapshot()[^1].Body;
        Assert.Contains("grant_type=refresh_token", body, StringComparison.Ordinal);
        Assert.Contains("offline_access", body, StringComparison.Ordinal);

        _kit.Clock.UtcNow += TimeSpan.FromMinutes(58);
        Web.Post($"{Contoso}/token", """{"error":"invalid_grant","error_codes":[530036]}""", HttpStatusCode.BadRequest);
        await Assert.ThrowsAnyAsync<Exception>(() => _kit.SignIn.GetTokenAsync(RepositoryService.AzureDevOps, null, default));
        Assert.Equal((RepositorySignInStatus.SignInAgain, "sara@fabrikam.com"), (_kit.SignIn.State.Status, _kit.SignIn.State.Account));
        Assert.False(await _kit.SignIn.SignOutAsync());
        Assert.Equal("https://myapps.microsoft.com", _kit.SignIn.RevokeAddress);
    }

    [Theory]
    [InlineData("""{"error":"authorization_declined"}""", "cancelled")]
    [InlineData("""{"error":"access_denied","error_codes":[53003]}""", "does not allow this sign-in")]
    [InlineData("""{"error":"invalid_grant","error_codes":[90094]}""", "administrator of your organization has to approve")]
    [InlineData("""{"error":"invalid_client","error_codes":[7000218]}""", "allow public client flows")]
    [InlineData("""{"error":"other","error_description":"secret detail"}""", "refused the sign-in")]
    public async Task ARefusal_IsSaidInPlainWords(string answer, string words)
    {
        _kit.OfferCode();
        Web.Post($"{AzureDevOpsKit.SignInPages}/token", answer, HttpStatusCode.BadRequest);
        await _kit.SignIn.SignInAsync();
        Assert.Equal(RepositorySignInStatus.SignedOut, _kit.SignIn.State.Status);
        Assert.Contains(words, _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("detail", _kit.SignIn.State.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"error":"invalid_request","error_codes":[50059],"error_description":"secret detail"}""", "Directory (tenant) ID")]
    [InlineData("""{"error":"invalid_request","error_codes":[50194]}""", "Directory (tenant) ID")]
    [InlineData("""{"error":"invalid_request","error_codes":[123456],"error_description":"secret detail"}""", "gave no code (error AADSTS123456). Check")]
    [InlineData("""{"error":"secret detail"}""", "gave no code. Check")]
    public async Task NoCode_SaysWhy_OrGivesMicrosoftsNumber(string answer, string words)
    {
        Web.Post($"{AzureDevOpsKit.SignInPages}/devicecode", answer, HttpStatusCode.BadRequest);
        await _kit.SignIn.SignInAsync();
        Assert.Contains(words, _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("detail", _kit.SignIn.State.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAnApplicationId_NothingIsAsked_AndAWrongOneIsNamed()
    {
        Assert.Null(AzureDevOpsRegistration.ClientIdOf(AppSettings.Default));
        Web.Post($"{AzureDevOpsKit.SignInPages}/devicecode", """{"error":"unauthorized_client","error_codes":[700016]}""", HttpStatusCode.BadRequest);
        await _kit.SignIn.SignInAsync();
        Assert.Contains("does not know the application ID", _kit.SignIn.State.Message, StringComparison.Ordinal);

        int before = Web.Snapshot().Length;
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = null });
        await _kit.SignIn.SignInAsync();
        Assert.Equal((RepositorySignInStatus.NotSetUp, before), (_kit.SignIn.State.Status, Web.Snapshot().Length));
    }

    [Theory]
    [InlineData("contoso.com", true)]
    [InlineData("contoso.onmicrosoft.com", true)]
    [InlineData("72f988bf-86f1-41af-91ab-2d7cd011db47", true)]
    [InlineData("organizations", true)]
    [InlineData("common", false)]
    [InlineData("consumers", false)]
    [InlineData("contoso.com/../evil", false)]
    [InlineData("contoso.com?x=1", false)]
    [InlineData("evil.example.com#", false)]
    public void ATenant_CanNotChangeTheAddress(string tenant, bool isOne) => Assert.Equal(isOne, AzureDevOpsRegistration.IsTenant(tenant));

    [Fact]
    public async Task Details_SayWhatCanBeDone_AndMineUsesTheAccount()
    {
        await _kit.SignInAsync();
        Web.Get($"{Root}/_apis/wit/workitemtypes?", """{"value":[{"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Done","category":"Completed"}]}]}""");
        Web.Get($"{Root}/_apis/wit/workitems/7?", """{"id":7,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash","System.State":"New"}}""");
        Assert.True((await DetailsAsync(RepositoryTab.Issues, "7")).IsOpen);
        Web.Get($"{Root}/_apis/wit/workitems/7?", """{"id":7,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash","System.State":"Done"}}""");
        Assert.False((await DetailsAsync(RepositoryTab.Issues, "7")).IsOpen);

        Web.Get($"{Git}/pullrequests/5?", $$$"""{"pullRequestId":5,"title":"Add","status":"active","lastMergeSourceCommit":{"commitId":"{{{AzureDevOpsKit.Head}}}"}}""");
        RepositoryDetails request = await DetailsAsync(RepositoryTab.PullRequests, "5");
        Assert.Equal((true, AzureDevOpsKit.Head), (request.IsOpen, request.Commit));

        Web.Get($"{Root}/_apis/build/builds/8?", """{"id":8,"status":"completed","result":"canceled","definition":{"name":"CI"}}""");
        RepositoryDetails build = await DetailsAsync(RepositoryTab.Builds, "8");
        Assert.Equal((false, false, true), (build.IsOpen, build.HasFailed, build.WasStopped));

        Web.Get($"{Git}/pullrequests?searchCriteria.status=active&searchCriteria.creatorId={AzureDevOpsKit.Me}&$top=30", """{"value":[]}""");
        Assert.True(_kit.Port.CanShowMine(RepositoryTab.PullRequests) && !_kit.Port.CanShowMine(RepositoryTab.Builds));
        Assert.Empty((await _kit.Port.GetPageAsync(AzureDevOpsKit.Web1, new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.Open, Mine: true))).Value!.Items);
    }

    [Fact]
    public async Task Branches_Comparison_Overview_AndTheLogOfTheFailedStep()
    {
        await _kit.SignInAsync();
        Assert.Equal((true, false), (_kit.Port.HasTab(RepositoryTab.Branches), _kit.Port.HasTab(RepositoryTab.Releases)));
        Web.On(HttpMethod.Get, $"{Git}/refs?filter=heads/&$top=30", _ => FakeGitHub.Json("""{"value":[{"name":"refs/heads/feature/one"},{"name":"refs/heads/main","isLocked":true}]}""", headers: ("x-ms-continuationtoken", "more")));
        RepositoryPage branches = (await _kit.Port.GetPageAsync(AzureDevOpsKit.Web1, new RepositoryQuery(RepositoryTab.Branches, RepositoryFilter.Open))).Value!;
        Assert.Equal([("feature/one", string.Empty), ("main", "Locked")], branches.Items.Select(b => (b.Title, b.State)));
        Assert.Equal(("more", "https://dev.azure.com/fabrikam/My%20Project/_git/web?version=GBfeature%2Fone"), (branches.Next, branches.Items[0].WebAddress));

        Web.Get($"{Git}?api", """{"id":"r-1","defaultBranch":"refs/heads/main"}""");
        Web.Get($"{Git}/diffs/commits?baseVersion=main&baseVersionType=branch&targetVersion=feature%2Fone&targetVersionType=branch&diffCommonCommit=true", """
            {"allChangesIncluded":true,"aheadCount":1,"behindCount":2,"changes":[{"item":{"path":"/src","isFolder":true},"changeType":"edit"},{"item":{"path":"/src/a.cs"},"changeType":"add"}]}
            """);
        RepositoryDetails branch = await DetailsAsync(RepositoryTab.Branches, "feature/one");
        Assert.Equal(["feature/one compared with main", "1 commit ahead, 2 behind"], branch.Facts);
        Assert.Equal("src/a.cs (add)", branch.Text.Trim().Replace("  ", " ", StringComparison.Ordinal));
        Assert.Equal(RepositoryProblem.NotFound, (await _kit.Port.CompareAsync(AzureDevOpsKit.Web1, "main", "a..b")).Problem);

        Web.Get($"{Root}/_apis/build/builds?repositoryId=r-1&repositoryType=TfsGit&branchName=refs%2Fheads%2Fmain&", """{"value":[{"status":"completed","result":"succeeded","definition":{"name":"CI"}}]}""");
        RepositoryOverview top = (await _kit.Port.GetOverviewAsync(AzureDevOpsKit.Web1)).Value!;
        Assert.Equal(("main", new RepositoryCheck("CI", "Succeeded", RepositoryTone.Good), null, 4), (top.Branch, top.LastBuild, top.OpenIssues, top.MergeMethods.Count));

        Web.Get($"{Root}/_apis/build/builds/8/timeline?", """
            {"records":[{"id":"j","type":"Job","name":"Test"},{"id":"b","parentId":"j","type":"Task","name":"Late","result":"failed","finishTime":"2026-12-01T11:00:00Z","log":{"id":9}},
              {"id":"a","parentId":"j","type":"Task","name":"Unit","result":"failed","finishTime":"2026-12-01T10:00:00Z","log":{"id":7}}]}
            """);
        Web.On(HttpMethod.Get, $"{Root}/_apis/build/builds/8/logs/7?", _ => new HttpResponseMessage { Content = new StringContent("2026-12-24T10:00:12.5Z Start\n2026-12-24T10:00:13.5Z ##[error]Expected 4, was 5") });
        RepositoryText log = (await _kit.Port.GetFailedLogAsync(AzureDevOpsKit.Web1, "8")).Value!;
        Assert.Equal(("Test › Unit", "Start\n##[error]Expected 4, was 5"), (log.Title, log.Text));

        Web.Get($"{Root}/_apis/build/builds/8/timeline?", """{"records":[]}""");
        Assert.Contains("No step", (await _kit.Port.GetFailedLogAsync(AzureDevOpsKit.Web1, "8")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErrorsOfASignIn_DoNotSpeakOfGitHub_AndNoTokenFollowsARedirect()
    {
        await _kit.SignInAsync();
        var query = new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.Open);
        foreach (HttpStatusCode status in (HttpStatusCode[])[HttpStatusCode.Forbidden, HttpStatusCode.NotFound])
        {
            Web.Get($"{Git}/pullrequests", "{}", status);
            string message = (await _kit.Port.GetPageAsync(AzureDevOpsKit.Web1, query)).Message;
            Assert.DoesNotContain("GitHub", message, StringComparison.Ordinal);
            Assert.DoesNotContain("Choose repositories", message, StringComparison.Ordinal);
        }

        Web.On(HttpMethod.Get, $"{Git}/pullrequests", _ => FakeGitHub.Json("{}", HttpStatusCode.Found, ("Location", "https://spsprodcus1.vssps.visualstudio.com/_signin")));
        Assert.Equal(RepositoryProblem.TokenRefused, (await _kit.Port.GetPageAsync(AzureDevOpsKit.Web1, query)).Problem);
        Assert.All(Web.Snapshot(), r => Assert.Contains(r.Address.Host, (string[])["dev.azure.com", "login.microsoftonline.com"]));
    }

    [Fact]
    public void ACard_DoesNotStayOnReleases()
    {
        var core = RepositoryElementCore.Load("""{"address":"https://github.com/octo/tools","tab":4}""");
        Assert.Equal(RepositoryTab.Releases, core.Data.Tab);
        core.SetRepository(AzureDevOpsKit.Web1);
        Assert.Equal(RepositoryTab.Issues, core.Data.Tab);
    }

    private async Task<RepositoryDetails> DetailsAsync(RepositoryTab tab, string id)
    {
        RepositoryResult<RepositoryDetails> result = await _kit.Port.GetDetailsAsync(AzureDevOpsKit.Web1, tab, id);
        return result.Value ?? throw new InvalidOperationException(result.Message);
    }
}
