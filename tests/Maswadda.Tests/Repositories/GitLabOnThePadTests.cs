using System.Net.Http;
using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Repositories.AccountsOnThePadTests;

namespace Maswadda.Tests.Repositories;

/// <summary>The Account and Repository cards with GitLab, on a pad in a temp folder, against a GitLab in memory.</summary>
[Collection(PauseTests.Name)]
[OneAtATime]
public sealed class GitLabOnThePadTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly string Root = GitLabKit.Root();
    private readonly GitLabKit _kit = new();
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly List<string> _opened = [];
    private PadWorkspaceHarness? _open;
    private Board _pad = null!;

    private PadWorkspaceHarness H => _open!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_open is not null)
        {
            await _open.DisposeAsync();
        }

        _kit.Dispose();
    }

    [Fact]
    public void TheAccountCard_HasARowForEachServer_AndSignsInAndOut() => ElementScreen.OnUi(async () =>
    {
        AccountElementViewModel card = await AccountAsync();
        Assert.Equal(["GitHub", "GitLab", "GitLab (git.example.com)", "Azure DevOps"], card.Rows.Select(r => r.Name));
        AccountRow own = card.Rows[2];
        Assert.True(own.CanSignIn && own.CanUseToken && !own.CanChooseRepositories);

        _kit.OfferCode(GitLabKit.OwnHost);
        _kit.Web.Post("https://git.example.com/oauth/token", GitLabKit.Pair());
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(card.SignInCommand, own);
        await Eventually.TrueAsync(() => own.IsWaiting);
        card.OpenCodePageCommand.Execute(own);
        Assert.Equal("https://git.example.com/oauth/device", Assert.Single(_opened));
        Assert.False(card.Rows[1].IsWaiting);
        typed.SetResult();
        await signIn;
        await Eventually.TrueAsync(() => own.Text == "sara.own");

        // The server ends it: no page is needed. If it says no, its page opens.
        _kit.Web.Post("https://git.example.com/oauth/revoke", "{}");
        await Run(card.SignOutCommand, own);
        await Eventually.TrueAsync(() => own.CanSignIn);
        Assert.Single(_opened);
        _kit.WhileWaiting = null;
        await _kit.SignInAsync(GitLabKit.OwnHost);
        await Eventually.TrueAsync(() => own.IsSignedIn);
        _kit.Web.Post("https://git.example.com/oauth/revoke", """{"error":"x"}""");
        await Run(card.SignOutCommand, own);
        Assert.Equal("https://git.example.com/-/user_settings/applications", _opened[^1]);

        // Without a server in Settings its row is gone; without an application ID the row says so and a token works.
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = null, GitLabClientId = null });
        await Eventually.TrueAsync(() => card.Rows.Count == 3 && card.Rows[1].HasNote);
        Assert.Contains("has no application ID for it. A pasted token works", card.Rows[1].Note, StringComparison.Ordinal);
        await _kit.Tokens.SaveTokenAsync(RepositoryService.GitLab, "pasted-token");
        await Eventually.TrueAsync(() => card.Rows[1].Text == "Connected with a token");
    });

    [Fact]
    public void AnOlderAnswer_DoesNotBringBackTheOldRows() => ElementScreen.OnUi(async () =>
    {
        AccountElementViewModel card = await AccountAsync();
        for (int i = 0; i < 40; i++)
        {
            await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = i % 2 == 0 ? null : GitLabKit.OwnHost });
        }

        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = null });
        await Eventually.TrueAsync(() => card.Rows.Count == 3);
        await Task.Delay(300);
        Assert.Equal(3, card.Rows.Count);
    });

    [Fact]
    public async Task TheRepositoryCard_UsesGitLabsWords_AndChangesOnlyWhenAllowed()
    {
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        Assert.Equal(["Issues", "Merge requests", "Pipelines", "Branches", "Releases"], card.Tabs.Select(t => t.Label));
        await Eventually.TrueAsync(() => card.HasOverview);
        Assert.Equal("main · 4 issues · 1 merge request", card.OverviewText);
        Assert.False(card.IsControlOn || card.CanCreate);
        card.ToggleControlCommand.Execute(null);

        await Run(card.SelectTabCommand, card.Tabs[4]);
        Assert.Equal("+ New release", card.NewLabel);
        card.NewCommand.Execute(null);
        (card.Form!.Branch, card.Form.Title) = ("v9", "Nine");
        _kit.Web.Post($"{Root}/releases", "{}", System.Net.HttpStatusCode.Created);
        await Run(card.SubmitFormCommand);
        Assert.Contains("sees the release at once", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);

        await Run(card.SelectTabCommand, card.Tabs[1]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Equal(["Merge…", "Squash and Merge…"], card.MergeChoices.Select(c => c.Label));
        _kit.Web.On(HttpMethod.Put, $"{Root}/merge_requests/4/merge", _ => FakeGitHub.Json("""{"state":"merged"}"""));
        await Run(card.MergeChoices[0].Command!);
        Assert.Contains($"\"sha\":\"{GitLabKit.Head}\"", _kit.Web.Snapshot().Single(r => r.Method == HttpMethod.Put).Body, StringComparison.Ordinal);

        await Run(card.SelectTabCommand, card.Tabs[2]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.True(card.CanRerunFailed && !card.CanRerun && card.CanReadLog && !card.Open!.CanCopy);
        Assert.Null(card.Items[0].Dragged);

        string stored = (await H.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.Contains("https://gitlab.com/octo/web/tools", stored, StringComparison.Ordinal);
        string all = stored + card.ToMarkdown() + card.SearchText + card.Notice + _kit.Log.Text + _kit.Settings.Current + string.Join('\n', _dialogs.Asked);
        Assert.All(GitLabKit.Secrets, s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
    }

    [Fact]
    public async Task APastedLinkOfAnUnknownServer_IsRefused_AndACardWithOneAsksNothing()
    {
        RepositoryElementViewModel card = await AddAsync<RepositoryElementViewModel>(CanvasItemType.Repository, new RepositoryElementCore().Save());
        card.Address = "https://evil.example.com/octo/tools";
        await Run(card.ShowAddressCommand);
        Assert.False(card.HasRepository);
        Assert.Contains("type that server in Settings", card.Notice, StringComparison.Ordinal);

        RepositoryElementViewModel foreign = await AddAsync<RepositoryElementViewModel>(CanvasItemType.Repository, """{"address":"https://evil.example.com/octo/tools"}""");
        Assert.Equal("GitLab (evil.example.com)", foreign.ServiceName);
        await Run(foreign.LoadCommand);
        Assert.Contains("is not your GitLab server", foreign.Notice, StringComparison.Ordinal);
        Assert.True(foreign.CanOpenSettings);
        Assert.Empty(_kit.Web.Requests);
        Assert.Equal(GitLabKit.OwnHost, GitLabServers.OwnServerOf(_kit.Settings.Current));

        card.Address = "https://git.example.com/octo/web/tools/-/issues";
        _kit.Web.Get($"{GitLabKit.Root(GitLabKit.OwnHost)}/issues", "[]");
        await Run(card.ShowAddressCommand);
        Assert.Equal("octo/web/tools", card.RepositoryLabel);
    }

    [Fact]
    public void ASlowGitLab_DoesNotStopTheWindow() => ElementScreen.OnUi(async () =>
    {
        await _kit.SignInAsync();
        AccountElementViewModel account = await AccountAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        _kit.Web.On(HttpMethod.Put, $"{Root}/issues/7", _ => FakeGitHub.Json("{}"));

        // Hangs the calling thread, as a stalled proxy lookup would.
        _kit.Web.Wait = async ct =>
        {
            Thread.Sleep(300);
            await Task.Delay(300, ct);
        };
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task change = Run(card.CloseIssueCommand);
            await Run(card.SelectTabCommand, card.Tabs[1]);
            await change;
            await Run(card.SelectTabCommand, card.Tabs[2]);
            await Run(card.OpenItemCommand, card.Items[0]);
            await Run(card.ReadLogCommand);
            await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabServer = "other.example.com" });
            await Run(account.SignOutCommand, account.Rows[1]);
        });
        output.WriteLine($"Longest pause of the window: {pause.TotalMilliseconds:F0} ms");
        Assert.True(pause < TimeSpan.FromMilliseconds(100), $"{pause.TotalMilliseconds:F0} ms");
        await Eventually.TrueAsync(() => account.Rows.Any(r => r.Name == "GitLab (other.example.com)"));
        account.Dispose();
        card.Dispose();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCards_AreDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        AccountElementViewModel account = await AccountAsync();
        await DrawAsync(account, "gitlab-account", theme);
        await _kit.SignInAsync();
        await _kit.Tokens.SaveTokenAsync(GitLabKit.Own.Site, "own-token");
        _kit.OfferCode(GitLabKit.OwnHost);
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(account.SignInCommand, account.Rows[2]);
        await Eventually.TrueAsync(() => account.Rows[2].IsWaiting && account.Rows[1].IsSignedIn);
        Assert.Contains("0A44L90H", await DrawAsync(account, "gitlab-account-code", theme), StringComparison.Ordinal);
        account.CancelCommand.Execute(account.Rows[2]);
        await signIn;
        await Eventually.TrueAsync(() => account.Rows[2].Dot == AccountDot.On);
        await DrawAsync(account, "gitlab-account-arabic", theme, FlowDirection.RightToLeft);
        await _kit.SignIn.SignOutAsync();
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabClientId = null });
        await Eventually.TrueAsync(() => account.Rows[1].HasNote);
        await DrawAsync(account, "gitlab-account-not-set-up", theme);
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitLabClientId = GitLabKit.ClientId });
        _kit.WhileWaiting = null;
        await _kit.SignInAsync();

        RepositoryElementViewModel empty = await AddAsync<RepositoryElementViewModel>(CanvasItemType.Repository, new RepositoryElementCore().Save());
        await DrawAsync(empty, "gitlab-repository-empty", theme);
        RepositoryElementViewModel card = await RepositoryAsync();
        await Eventually.TrueAsync(() => card.HasOverview);
        Assert.Contains("1 merge request", await DrawAsync(card, "gitlab-repository-list", theme), StringComparison.Ordinal);
        await DrawAsync(card, "gitlab-repository-arabic", theme, FlowDirection.RightToLeft);
        card.ToggleControlCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[1]);
        await Run(card.OpenItemCommand, card.Items[0]);
        await DrawAsync(card, "gitlab-repository-request", theme);
        card.BackCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[2]);
        await Run(card.OpenItemCommand, card.Items[0]);
        string pipeline = await DrawAsync(card, "gitlab-repository-pipeline", theme);
        Assert.Contains("Pipeline #55", pipeline, StringComparison.Ordinal);
        await Run(card.ReadLogCommand);
        Assert.True(card.HasReading, card.Notice);
        await DrawAsync(card, "gitlab-repository-log", theme);
        await Run(card.SelectTabCommand, card.Tabs[4]);
        card.NewCommand.Execute(null);
        Assert.Contains("New release", await DrawAsync(card, "gitlab-repository-release", theme), StringComparison.Ordinal);
        foreach (CanvasItemViewModel drawn in (CanvasItemViewModel[])[card, empty, account])
        {
            drawn.Dispose(); // on the thread that drew it
        }
    });

    /// <summary>Runs inside the test, so that the pad's background steps end on the test's own thread.</summary>
    private async Task OpenAsync()
    {
        _open = await PadWorkspaceHarness.CreateAsync(tools: new ElementTools(dialogs: _dialogs), appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(_kit.Clock).Add<IEnumerable<IRepositoryPort>>([_kit.Port]).Add(_kit.Control)
            .Add<IEnumerable<IRepositorySignIn>>([_kit.SignIn, _kit.OwnSignIn]).Add<IRepositoryTokenStore>(_kit.Tokens).Add<ISettingsService>(_kit.Settings).Add<IClipboardPort>(h.Clipboard));
        H.Bus.Window = WindowOrNone();
        _pad = await H.CreatePadAsync("Pad");
        await H.Main.InitializeAsync();
        await H.Main.OpenPadAsync(_pad.Id);
        const string Issue = """{"iid":7,"title":"Crash at start when the settings are empty","description":"Steps:\n1. Start","state":"opened","author":{"username":"sam"},"created_at":"2026-12-24T08:00:00Z","labels":["bug"]}""";
        const string Request = $$"""{"iid":4,"title":"Fix the sums","description":"Adds a test.","state":"opened","sha":"{{GitLabKit.Head}}","author":{"username":"sam"},"created_at":"2026-12-24T08:00:00Z","source_branch":"feature","target_branch":"main","detailed_merge_status":"mergeable"}""";
        const string Pipeline = """{"id":55,"status":"failed","ref":"feature","source":"push","created_at":"2026-12-24T10:00:00Z","user":{"username":"sam"}}""";
        FakeGitHub web = _kit.Web;
        web.Get(Root, """{"default_branch":"main","open_issues_count":4,"squash_option":"default_off"}""");
        web.Get($"{Root}/issues", $"[{Issue},{"""{"iid":6,"title":"خلل في قائمة الملفات","state":"opened","author":{"username":"sam"}}"""}]");
        web.Get($"{Root}/issues/7", Issue);
        web.Get($"{Root}/merge_requests", $"[{Request}]");
        web.Get($"{Root}/merge_requests/4", Request);
        web.Get($"{Root}/pipelines", $"[{Pipeline}]");
        web.Get($"{Root}/pipelines/55", Pipeline);
        web.Get($"{Root}/pipelines/55/jobs", """[{"id":2,"name":"unit","stage":"test","status":"failed"},{"id":1,"name":"app","stage":"build","status":"success"}]""");
        web.On(HttpMethod.Get, $"{Root}/jobs/2/trace", _ => new HttpResponseMessage { Content = new StringContent("2026-12-24T10:00:12.5Z 00O Running 120 tests\n2026-12-24T10:00:13.5Z 00O Failed Sums.Adds: expected 4, was 5") });
        web.Get($"{Root}/releases", "[]");
        web.Get($"{Root}/releases/v9", "{}", System.Net.HttpStatusCode.NotFound);
        web.Get($"{Root}/repository/branches", """[{"name":"main","protected":true}]""");
    }

    private async Task<AccountElementViewModel> AccountAsync()
    {
        AccountElementViewModel card = await AddAsync<AccountElementViewModel>(CanvasItemType.Account, null);
        card.OpenAddress = _opened.Add;
        await Eventually.TrueAsync(() => card.Rows.All(r => !r.IsLoading));
        return card;
    }

    private async Task<RepositoryElementViewModel> RepositoryAsync()
    {
        RepositoryElementViewModel card = await AddAsync<RepositoryElementViewModel>(
            CanvasItemType.Repository, new RepositoryElementCore(new RepositoryElementData { Address = GitLabKit.Tools.WebAddress }).Save());
        await Run(card.LoadCommand);
        Assert.True(card.Items.Count > 0, card.Notice);
        return card;
    }

    private async Task<T> AddAsync<T>(CanvasItemType type, string? text)
        where T : CanvasItemViewModel
    {
        if (_open is null)
        {
            await OpenAsync();
        }

        return Assert.IsType<T>(await H.Board.CreateElementAtAsync(type, 0, 0, textContent: text, enterEditMode: false));
    }
}
