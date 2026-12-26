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

/// <summary>The Account and Repository cards with Azure DevOps, on a pad in a temp folder, against one in memory.</summary>
[Collection(PauseTests.Name)]
[OneAtATime]
public sealed class AzureDevOpsOnThePadTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Root = AzureDevOpsKit.Root;
    private const string Git = AzureDevOpsKit.Git;
    private readonly AzureDevOpsKit _kit = new();
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly List<string> _opened = [];
    private PadWorkspaceHarness? _open;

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
    public void TheAccountCard_SignsInAtMicrosoft_AndATokenStillWorks() => ElementScreen.OnUi(async () =>
    {
        AccountElementViewModel card = await AccountAsync();
        AccountRow row = card.Rows.Single(r => r.Service == RepositoryService.AzureDevOps);
        Assert.True(row is { CanSignIn: true, CanUseToken: true, OpenLabel: "Open Microsoft" });
        _kit.OfferCode();
        _kit.Web.Post($"{AzureDevOpsKit.SignInPages}/token", AzureDevOpsKit.Pair(AzureDevOpsKit.Access, AzureDevOpsKit.Refresh));
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(card.SignInCommand, row);
        await Eventually.TrueAsync(() => row.IsWaiting);
        Assert.Equal("GJJQ5VR8K", row.Code);
        card.OpenCodePageCommand.Execute(row);
        Assert.Equal("https://microsoft.com/devicelogin", Assert.Single(_opened));
        typed.SetResult();
        await signIn;
        await Eventually.TrueAsync(() => row.Text == "sara@fabrikam.com");

        await Run(card.SignOutCommand, row);
        await Eventually.TrueAsync(() => row.CanSignIn);
        Assert.Equal("https://myapps.microsoft.com", _opened[^1]);
        Assert.Contains("Microsoft still lists Maswadda", _dialogs.Asked[^1].Message, StringComparison.Ordinal);

        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = null });
        await Eventually.TrueAsync(() => row.HasNote && !row.CanSignIn);
        Assert.Contains("has no application ID for it. A pasted token works", row.Note, StringComparison.Ordinal);
        await _kit.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, "pasted-token");
        await Eventually.TrueAsync(() => row.Text == "Connected with a token");
    });

    [Fact]
    public async Task TheRepositoryCard_UsesAzuresWords_AndChangesOnlyWhenAllowed()
    {
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        Assert.Equal(["Work items", "Pull requests", "Builds", "Branches"], card.Tabs.Select(t => t.Label));
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.False(card.IsControlOn || card.CanCreate || card.CanComment || card.CanCloseIssue);
        card.ToggleControlCommand.Execute(null);
        Assert.Equal(("Close work item…", "+ New work item", true), (card.CloseIssueLabel, card.NewLabel, card.CanCloseIssue));
        _kit.Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("{}"));
        await Run(card.CloseIssueCommand);
        Assert.Contains("State: New → Done", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);

        await Run(card.SelectTabCommand, card.Tabs[1]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Equal("Complete ▾", card.MergeLabel);
        Assert.Equal(["Merge (No Fast Forward)…", "Squash Commit…", "Rebase and Fast-Forward…", "Semi-Linear Merge…"], card.MergeChoices.Select(c => c.Label));
        _kit.Web.On(HttpMethod.Patch, $"{Git}/pullrequests/5?", _ => FakeGitHub.Json("""{"status":"completed"}"""));
        await Run(card.MergeChoices[1].Command!);
        Assert.Contains("\"mergeStrategy\":\"squash\"", _kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Patch).Body, StringComparison.Ordinal);

        await Run(card.SelectTabCommand, card.Tabs[2]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.True(card is { CanRerun: true, CanRerunFailed: true, CanReadLog: true, CanCancelBuild: false });

        string stored = (await H.Items.GetByIdAsync(card.Id))!.TextContent!;
        string all = stored + card.ToMarkdown() + card.SearchText + card.Notice + _kit.Log.Text + _kit.Settings.Current + string.Join('\n', _dialogs.Asked);
        Assert.All(AzureDevOpsKit.Secrets, s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
    }

    [Fact]
    public void ASlowAzureDevOps_DoesNotStopTheWindow() => ElementScreen.OnUi(async () =>
    {
        await _kit.SignInAsync();
        AccountElementViewModel account = await AccountAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        _kit.Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("{}"));

        // Hangs the calling thread, as a stalled proxy lookup would.
        _kit.Web.Wait = async ct =>
        {
            Thread.Sleep(150);
            await Task.Delay(150, ct);
        };
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task change = Run(card.CloseIssueCommand);
            await Run(card.SelectTabCommand, card.Tabs[1]);
            await change;
            await Run(card.SelectTabCommand, card.Tabs[2]);
            await Run(card.OpenItemCommand, card.Items[0]);
            await Run(card.ReadLogCommand);
            await Run(account.SignOutCommand, account.Rows.Single(r => r.Service == RepositoryService.AzureDevOps));
        });
        output.WriteLine($"Longest pause of the window: {pause.TotalMilliseconds:F0} ms");
        Assert.True(pause < TimeSpan.FromMilliseconds(100), $"{pause.TotalMilliseconds:F0} ms");
        account.Dispose();
        card.Dispose();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCards_AreDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        AccountElementViewModel account = await AccountAsync();
        AccountRow row = account.Rows.Single(r => r.Service == RepositoryService.AzureDevOps);
        _kit.OfferCode();
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(account.SignInCommand, row);
        await Eventually.TrueAsync(() => row.IsWaiting);
        Assert.Contains("GJJQ5VR8K", await DrawAsync(account, "azure-account-code", theme), StringComparison.Ordinal);
        account.CancelCommand.Execute(row);
        await signIn;
        _kit.WhileWaiting = null;
        await _kit.SignInAsync();
        await Eventually.TrueAsync(() => row.IsSignedIn);
        await DrawAsync(account, "azure-account", theme);

        RepositoryElementViewModel empty = await AddAsync<RepositoryElementViewModel>(CanvasItemType.Repository, new RepositoryElementCore().Save());
        await DrawAsync(empty, "azure-repository-empty", theme);
        RepositoryElementViewModel card = await RepositoryAsync();
        await Eventually.TrueAsync(() => card.HasOverview);
        await DrawAsync(card, "azure-repository-list", theme);
        await DrawAsync(card, "azure-repository-arabic", theme, FlowDirection.RightToLeft);
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Contains("Close work item", await DrawAsync(card, "azure-repository-item", theme), StringComparison.Ordinal);
        card.BackCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[1]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Contains("Complete", await DrawAsync(card, "azure-repository-request", theme), StringComparison.Ordinal);
        card.BackCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[2]);
        await Run(card.OpenItemCommand, card.Items[0]);
        await DrawAsync(card, "azure-repository-build", theme);
        await Run(card.ReadLogCommand);
        Assert.True(card.HasReading, card.Notice);
        await DrawAsync(card, "azure-repository-log", theme);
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
            .Add<IEnumerable<IRepositorySignIn>>([_kit.SignIn]).Add<IRepositoryTokenStore>(_kit.Tokens).Add<ISettingsService>(_kit.Settings).Add<IClipboardPort>(h.Clipboard));
        H.Bus.Window = WindowOrNone();
        Board pad = await H.CreatePadAsync("Pad");
        await H.Main.InitializeAsync();
        await H.Main.OpenPadAsync(pad.Id);
        const string Item = """{"id":7,"rev":4,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash at start when the settings are empty","System.State":"New","System.CreatedBy":{"displayName":"Sam"},"System.CreatedDate":"2026-12-24T08:00:00Z","System.AssignedTo":{"displayName":"Sara"},"System.IterationPath":"Web\\Sprint 12","Microsoft.VSTS.TCM.ReproSteps":"<div>1. Start<br>2. Look</div>"}}""";
        const string Second = """{"id":6,"fields":{"System.WorkItemType":"User Story","System.Title":"خلل في قائمة الملفات","System.State":"Doing","System.CreatedBy":{"displayName":"Sam"},"System.Tags":"ui"}}""";
        const string Request = $$$"""{"pullRequestId":5,"title":"Fix the sums","description":"Adds a test.","status":"active","createdBy":{"displayName":"Sam"},"creationDate":"2026-12-24T08:00:00Z","sourceRefName":"refs/heads/feature","targetRefName":"refs/heads/main","repository":{"id":"r-1"},"lastMergeSourceCommit":{"commitId":"{{{AzureDevOpsKit.Head}}}"}}""";
        const string Build = """{"id":8,"buildNumber":"20261224.1","status":"completed","result":"failed","reason":"individualCI","definition":{"id":3,"name":"CI"},"sourceBranch":"refs/heads/feature","sourceVersion":"abc1234","requestedFor":{"displayName":"Sam"},"queueTime":"2026-12-24T10:00:00Z"}""";
        FakeGitHub web = _kit.Web;
        web.Get($"{Root}/_apis/wit/workitemtypes?", """{"value":[{"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Doing","category":"InProgress"},{"name":"Done","category":"Completed"}]}]}""");
        web.Get($"{Root}/_apis/wit/workitemtypes/Bug?", """{"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Done","category":"Completed"}],"transitions":{"New":[{"to":"Done"}]}}""");
        web.Post($"{Root}/_apis/wit/wiql?", """{"workItems":[{"id":7},{"id":6}]}""");
        web.Get($"{Root}/_apis/wit/workitems?ids=7,6&", $"{{\"value\":[{Item},{Second}]}}");
        web.Get($"{Root}/_apis/wit/workitems/7?", Item);
        web.Get($"{Git}?api", """{"id":"r-1","defaultBranch":"refs/heads/main"}""");
        web.Get($"{Git}/pullrequests?", $"{{\"value\":[{Request}]}}");
        web.Get($"{Git}/pullrequests/5?", Request);
        web.Get($"{Git}/pullRequests/5/statuses?", """{"value":[]}""");
        web.Get($"{Root}/_apis/build/builds?", $"{{\"value\":[{Build}]}}");
        web.Get($"{Root}/_apis/build/builds/8?", Build);
        web.Get($"{Root}/_apis/build/builds/8/timeline?", """{"records":[{"id":"j","type":"Job","name":"Test on Windows","state":"completed","result":"failed"},{"id":"t","parentId":"j","type":"Task","name":"dotnet test","result":"failed","log":{"id":7}}]}""");
        web.On(HttpMethod.Get, $"{Root}/_apis/build/builds/8/logs/7?", _ => new HttpResponseMessage { Content = new StringContent("2026-12-24T10:00:12.5Z Running 120 tests\n2026-12-24T10:00:13.5Z Failed Sums.Adds: expected 4, was 5") });
        web.Get($"{Git}/refs?", """{"value":[{"name":"refs/heads/main"}]}""");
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
            CanvasItemType.Repository, new RepositoryElementCore(new RepositoryElementData { Address = AzureDevOpsKit.Web1.WebAddress }).Save());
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
