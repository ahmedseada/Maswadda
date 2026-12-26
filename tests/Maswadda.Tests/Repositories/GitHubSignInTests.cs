using System.Net;
using System.Net.Http;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Repositories;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>The device flow of a GitHub App and the renewing of its tokens, against a GitHub in memory.</summary>
public sealed class GitHubSignInTests : IDisposable
{
    private const string Pending = """{"error":"authorization_pending","error_description":"words from outside"}""";
    private static readonly RepositoryQuery Query = new(RepositoryTab.PullRequests, RepositoryFilter.Open);
    private readonly GitHubKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task TheWholeFlow_ShowsTheCode_KeepsTheInterval_SlowsDown_AndSignsIn()
    {
        _kit.OfferCode();
        _kit.Answer(Pending, """{"error":"slow_down","interval":10}""", Pending, """{"error":"slow_down"}""", GitHubKit.Pair());
        List<RepositorySignInState> seen = [];
        _kit.SignIn.Changed += () => seen.Add(_kit.SignIn.State);

        await _kit.SignIn.SignInAsync();

        Assert.Equal([5, 5, 10, 10, 15], _kit.Waits);
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedIn, "sara"), _kit.SignIn.State);
        Assert.Contains(seen, s => s is { Status: RepositorySignInStatus.Waiting, Code: "WDJB-MJHT" });
        (HttpMethod _, Uri _, string? _, string asked) = _kit.Web.Snapshot().Last(r => r.Address.AbsoluteUri == GitHubKit.TokenPage);
        Assert.Equal($"client_id={GitHubKit.ClientId}&device_code=made-up-device&grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code", asked);

        // The address of the answer is not used, and only two hosts were asked.
        Assert.Equal("https://github.com/login/device", _kit.SignIn.CodeAddress);
        Assert.All(_kit.Web.Snapshot(), r => Assert.Contains($"{r.Address.Scheme}://{r.Address.Host}", (string[])["https://github.com", "https://api.github.com"]));

        // It is there after a restart, and unreadable in its file.
        using GitHubSignIn again = _kit.NewSignIn();
        await again.LoadAsync();
        Assert.Equal((RepositorySignInStatus.SignedIn, "sara"), (again.State.Status, again.State.Account));
        AssertNoSecret(_kit.FileText + _kit.Log.Text + _kit.Settings.Current + _kit.SignIn.State + _kit.Store.Load(RepositoryService.GitHub));
        Assert.DoesNotContain("sara", _kit.FileText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"error":"access_denied"}""", "cancelled on GitHub")]
    [InlineData("""{"error":"expired_token"}""", "has expired")]
    [InlineData("""{"error":"incorrect_device_code","error_description":"words from outside"}""", "Try again with a new code")]
    [InlineData("""{"access_token":"two words"}""", "can't read")]
    public async Task ARefusal_IsSaidInPlainWords_AndNothingIsKept(string answer, string words)
    {
        _kit.OfferCode();
        _kit.Answer(Pending, answer);
        await _kit.SignIn.SignInAsync();
        Assert.Equal(RepositorySignInStatus.SignedOut, _kit.SignIn.State.Status);
        Assert.Contains(words, _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("outside", _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, _kit.FileText);
    }

    [Fact]
    public async Task ACodeThatNobodyTypes_ExpiresHereToo_AndABreakOfTheNetworkIsOnlyAPause()
    {
        _kit.OfferCode();
        _kit.Answer(Pending);
        await _kit.SignIn.SignInAsync();
        Assert.Contains("has expired", _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.Equal(900, _kit.Waits.Sum());

        _kit.Waits.Clear();
        _kit.Answer(GitHubKit.Pair());
        _kit.WhileWaiting = _ =>
        {
            _kit.Web.IsOffline = _kit.Waits.Count < 3;
            return Task.CompletedTask;
        };
        await _kit.SignIn.SignInAsync();
        Assert.Equal([5, 10, 15], _kit.Waits);
        Assert.Equal(RepositorySignInStatus.SignedIn, _kit.SignIn.State.Status);
    }

    [Fact]
    public async Task Cancel_EndsTheWaiting_AndASecondCardStartsNoSecondFlow()
    {
        _kit.OfferCode();
        _kit.Answer(Pending);
        _kit.WhileWaiting = ct => Task.Delay(Timeout.Infinite, ct);
        Task first = _kit.SignIn.SignInAsync();
        await TestDoubles.Eventually.TrueAsync(() => _kit.SignIn.State.Status == RepositorySignInStatus.Waiting);
        await _kit.SignIn.SignInAsync();
        Assert.Equal(1, _kit.Web.Count(HttpMethod.Post, GitHubKit.CodePage));
        _kit.SignIn.Cancel();
        await first;
        Assert.Equal(new RepositorySignInState(RepositorySignInStatus.SignedOut), _kit.SignIn.State);
    }

    [Fact]
    public async Task WithoutAClientId_NothingIsAsked_AndTheSettingTurnsItOn()
    {
        using var kit = new GitHubKit(clientId: null);
        await kit.SignIn.SignInAsync();
        Assert.Equal(RepositorySignInStatus.NotSetUp, kit.SignIn.State.Status);
        Assert.Empty(kit.Web.Requests);
        Assert.Equal((string.Empty, string.Empty), (GitHubAppRegistration.DefaultClientId, GitHubAppRegistration.DefaultAppName));

        await kit.Settings.SaveAsync(kit.Settings.Current with { GitHubAppClientId = $" {GitHubKit.ClientId} " });
        Assert.Equal(RepositorySignInStatus.SignedOut, kit.SignIn.State.Status);
        await kit.SignInAsync();
        Assert.Equal(RepositorySignInStatus.SignedIn, kit.SignIn.State.Status);
        Assert.Equal("https://github.com/apps/maswadda-test/installations/new", kit.SignIn.ChooseRepositoriesAddress);
        await kit.Settings.SaveAsync(kit.Settings.Current with { GitHubAppName = "../evil" });
        Assert.Equal("https://github.com/settings/installations", kit.SignIn.ChooseRepositoriesAddress);
    }

    [Theory]
    [InlineData("""{"error":"device_flow_disabled"}""", HttpStatusCode.BadRequest, "Enable Device Flow")]
    [InlineData("""{"error":"Not Found"}""", HttpStatusCode.NotFound, "does not know the client ID")]
    [InlineData("""{"device_code":"x","user_code":"<b>no code</b>"}""", HttpStatusCode.OK, "gave no code")]
    [InlineData("<html>", HttpStatusCode.OK, "can't read")]
    [InlineData("", HttpStatusCode.Found, "does not follow")]
    public async Task NoCode_SaysWhy(string answer, HttpStatusCode status, string words)
    {
        _kit.Web.Post(GitHubKit.CodePage, answer, status);
        await _kit.SignIn.SignInAsync();
        Assert.Contains(words, _kit.SignIn.State.Message, StringComparison.Ordinal);
        Assert.Single(_kit.Web.Requests);
    }

    [Fact]
    public async Task TwoCardsAtOnce_RenewOnce_AndTheNewPairIsSavedBeforeItIsUsed()
    {
        await _kit.SignInAsync();
        _kit.Web.Get("/repos/octo/tools/pulls", "[]");
        await _kit.Port.GetPageAsync(GitHubKit.Tools, Query);
        Assert.Equal(GitHubKit.Access, _kit.Web.Snapshot()[^1].Token);

        _kit.Clock.UtcNow += TimeSpan.FromHours(8);
        _kit.Answer(GitHubKit.Pair(GitHubKit.Access2, GitHubKit.Refresh2), """{"error":"bad_refresh_token"}""");
        string? savedWhenUsed = null;
        _kit.Web.On(HttpMethod.Get, "/repos/octo/tools/pulls", _ =>
        {
            savedWhenUsed ??= _kit.Store.Load(RepositoryService.GitHub)!.RefreshToken;
            return FakeGitHub.Json("[]");
        });
        _kit.Web.Wait = async ct => await Task.Delay(30, ct);
        RepositoryResult<RepositoryPage>[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => _kit.Port.GetPageAsync(GitHubKit.Tools, Query))));

        Assert.All(results, r => Assert.Equal(RepositoryProblem.None, r.Problem));
        (HttpMethod _, Uri _, string? token, string body) = Assert.Single(_kit.Web.Snapshot(), r => r.Body.Contains("refresh_token", StringComparison.Ordinal));
        Assert.Equal((null, $"client_id={GitHubKit.ClientId}&grant_type=refresh_token&refresh_token={GitHubKit.Refresh}"), (token, body));
        Assert.Equal(GitHubKit.Refresh2, savedWhenUsed);
        Assert.All(_kit.Web.Snapshot()[^8..], r => Assert.Equal(GitHubKit.Access2, r.Token));
    }

    [Fact]
    public async Task ARenewalThatFails_MeansSignInAgain_AndIsNotTriedAgain_AndNoOtherTokenTakesOver()
    {
        await _kit.Tokens.SaveTokenAsync(RepositoryService.GitHub, "pasted-token");
        await _kit.SignInAsync();
        _kit.Clock.UtcNow += TimeSpan.FromHours(9);
        _kit.Answer("""{"error":"bad_refresh_token"}""");
        int before = _kit.Web.Requests.Count;
        for (int i = 0; i < 3; i++)
        {
            RepositoryResult<RepositoryPage> result = await _kit.Port.GetPageAsync(GitHubKit.Tools, Query);
            Assert.Equal(RepositoryProblem.TokenRefused, result.Problem);
            Assert.Contains("Sign in again", result.Message, StringComparison.Ordinal);
            AssertNoSecret(result.Message);
        }

        Assert.Equal(before + 1, _kit.Web.Requests.Count);
        Assert.Equal((RepositorySignInStatus.SignInAgain, "sara"), (_kit.SignIn.State.Status, _kit.SignIn.State.Account));
        Assert.Null(_kit.Store.Load(RepositoryService.GitHub)!.RefreshToken);

        // After signing out the pasted token works as before.
        await _kit.SignIn.SignOutAsync();
        _kit.Web.Get("/repos/octo/tools/pulls", "[]");
        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitHubKit.Tools, Query)).Problem);
        Assert.Equal("pasted-token", _kit.Web.Snapshot()[^1].Token);
        Assert.Null(_kit.Store.Load(RepositoryService.GitHub));
    }

    [Fact]
    public async Task ARenewalWithoutNetwork_KeepsTheSignIn()
    {
        await _kit.SignInAsync();
        _kit.Clock.UtcNow += TimeSpan.FromHours(9);
        _kit.Web.IsOffline = true;
        Assert.Equal(RepositoryProblem.Offline, (await _kit.Port.GetPageAsync(GitHubKit.Tools, Query)).Problem);
        Assert.Equal(RepositorySignInStatus.SignedIn, _kit.SignIn.State.Status);
        _kit.Web.IsOffline = false;
        _kit.Answer(GitHubKit.Pair(GitHubKit.Access2, GitHubKit.Refresh2));
        _kit.Web.Get("/repos/octo/tools/pulls", "[]");
        Assert.Equal(RepositoryProblem.None, (await _kit.Port.GetPageAsync(GitHubKit.Tools, Query)).Problem);
    }

    [Fact]
    public async Task ARefusedToken_IsRenewedOnce_AndSentOnceMore()
    {
        await _kit.SignInAsync();
        _kit.Answer(GitHubKit.Pair(GitHubKit.Access2, GitHubKit.Refresh2));
        _kit.Web.Get("/repos/octo/tools/pulls", """{"message":"Bad credentials"}""", HttpStatusCode.Unauthorized);
        RepositoryResult<RepositoryPage> result = await _kit.Port.GetPageAsync(GitHubKit.Tools, Query);
        Assert.Equal(RepositoryProblem.TokenRefused, result.Problem);
        Assert.Equal([GitHubKit.Access, GitHubKit.Access2], _kit.Web.Snapshot().Where(r => r.Address.AbsolutePath.EndsWith("/pulls", StringComparison.Ordinal)).Select(r => r.Token));
    }

    [Fact]
    public async Task SigningOutWhileItIsRenewed_BringsNothingBack()
    {
        await _kit.SignInAsync();
        _kit.Clock.UtcNow += TimeSpan.FromHours(9);
        _kit.Answer(GitHubKit.Pair(GitHubKit.Access2, GitHubKit.Refresh2));
        var answer = new TaskCompletionSource();
        _kit.Web.Wait = ct => answer.Task.WaitAsync(ct);
        Task<RepositoryResult<RepositoryPage>> reading = Task.Run(() => _kit.Port.GetPageAsync(GitHubKit.Tools, Query));
        await TestDoubles.Eventually.TrueAsync(() => _kit.Web.Snapshot()[^1].Body.Contains("refresh_token", StringComparison.Ordinal));
        await _kit.SignIn.SignOutAsync();
        answer.SetResult();
        Assert.Equal(RepositoryProblem.TokenRefused, (await reading).Problem);
        Assert.Null(_kit.Store.Load(RepositoryService.GitHub));
        Assert.Equal(RepositorySignInStatus.SignedOut, _kit.SignIn.State.Status);
    }

    private static void AssertNoSecret(string text) => Assert.All(GitHubKit.Secrets, s => Assert.DoesNotContain(s, text, StringComparison.Ordinal));
}
