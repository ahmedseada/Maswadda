using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.AskPads;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Repositories;

/// <summary>The Account card and the changes of a Repository card, on a pad in a temp folder, against a GitHub in memory.</summary>
[Collection(PauseTests.Name)]
[OneAtATime]
public sealed class AccountsOnThePadTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Root = "/repos/octo/tools";
    private const string Head = "abc1234567890abc1234567890abc1234567890a";
    private readonly GitHubKit _kit = new();
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly List<string> _opened = [];
    private PadWorkspaceHarness? _open;
    private Board _pad = null!;

    private PadWorkspaceHarness H => _open!;

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Runs inside the test, so that the pad's background steps end on the test's own thread.</summary>
    private async Task OpenAsync()
    {
        _open = await PadWorkspaceHarness.CreateAsync(tools: new ElementTools(dialogs: _dialogs), appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(_kit.Clock).Add<IEnumerable<IRepositoryPort>>([_kit.Port]).Add(_kit.Control)
            .Add<IEnumerable<IRepositorySignIn>>([_kit.SignIn]).Add<IRepositoryTokenStore>(_kit.Tokens).Add<ISettingsService>(_kit.Settings).Add<IClipboardPort>(h.Clipboard));
        H.Bus.Window = WindowOrNone();
        _pad = await H.CreatePadAsync("Pad");
        await H.Main.InitializeAsync();
        await H.Main.OpenPadAsync(_pad.Id);
        Answers();
    }

    public async Task DisposeAsync()
    {
        if (_open is not null)
        {
            await _open.DisposeAsync();
        }

        _kit.Dispose();
    }

    [Fact]
    public void TheAccountCard_ShowsTheCode_SignsIn_SwitchesAndSignsOut_AndStoresNothing() => ElementScreen.OnUi(async () =>
    {
        AccountElementViewModel card = await AccountAsync();
        AccountRow row = card.Rows[0];
        Assert.Equal(["GitHub", "Azure DevOps"], card.Rows.Select(r => r.Name));
        Assert.True(card.ShowsHint && row.CanSignIn);

        _kit.OfferCode();
        _kit.Answer("""{"error":"authorization_pending"}""", GitHubKit.Pair());
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(card.SignInCommand, row);
        await Eventually.TrueAsync(() => row.IsWaiting);
        Assert.Equal("WDJB-MJHT", row.Code);
        Assert.Empty(_opened);
        card.CopyCodeCommand.Execute(row);
        card.OpenCodePageCommand.Execute(row);
        Assert.Equal(("WDJB-MJHT", "https://github.com/login/device"), (H.Clipboard.LastSetText, Assert.Single(_opened)));
        typed.SetResult();
        await signIn;
        await Eventually.TrueAsync(() => row.Text == "sara");
        Assert.Equal(AccountDot.On, row.Dot);

        // Switching keeps the account until another one is there.
        _kit.WhileWaiting = ct => Task.Delay(Timeout.Infinite, ct);
        Task change = Run(card.SignInCommand, row);
        await Eventually.TrueAsync(() => row.IsWaiting);
        card.CancelCommand.Execute(row);
        await change;
        await Eventually.TrueAsync(() => row.IsSignedIn && row.Text == "sara");

        card.ChooseRepositoriesCommand.Execute(row);
        Assert.Equal("https://github.com/apps/maswadda-test/installations/new", _opened[^1]);
        _dialogs.Accept = false;
        await Run(card.SignOutCommand, row);
        Assert.True(row.IsSignedIn);
        _dialogs.Accept = true;
        await Run(card.SignOutCommand, row);
        await Eventually.TrueAsync(() => row.CanSignIn);
        Assert.Equal("https://github.com/settings/apps/authorizations", _opened[^1]);

        CanvasItem stored = (await H.Items.GetByIdAsync(card.Id))!;
        Assert.True(string.IsNullOrEmpty(stored.TextContent));
        Assert.Equal(string.Empty, card.ToPlainText() + card.AiContextText);
    });

    [Fact]
    public void WithoutAClientId_TheCardSaysSo_AndATokenWorks() => ElementScreen.OnUi(async () =>
    {
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitHubAppClientId = null });
        AccountElementViewModel card = await AccountAsync();
        AccountRow row = card.Rows[0];
        Assert.False(row.CanSignIn);
        Assert.True(row.CanUseToken);
        Assert.Contains("not set up yet", row.Note, StringComparison.Ordinal);
        await _kit.Tokens.SaveTokenAsync(RepositoryService.GitHub, "pasted-token");
        await _kit.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, "azure-token");
        await Eventually.TrueAsync(() => card.Rows.All(r => r.Dot == AccountDot.On));
        Assert.All(card.Rows, r => Assert.Equal("Connected with a token", r.Text));
    });

    [Fact]
    public async Task Changes_AreOff_UntilTurnedOnHere_AndOffAgainAfterCopyPasteUndoReloadAndAnotherRepository()
    {
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.True(card.CanControl);
        Assert.False(card.IsControlOn || card.CanCreate || card.CanCloseIssue || card.CanComment);
        await Run(card.CloseIssueCommand);
        Assert.Contains("are off on this card", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_dialogs.Asked);

        card.ToggleControlCommand.Execute(null);
        Assert.True(card.IsControlOn && card.CanCloseIssue && card.CanComment);
        string stored = (await H.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.Equal("""{"address":"https://github.com/octo/tools","tab":0,"filter":0,"buildFilter":2,"mine":false}""", stored);

        H.Board.SelectItem(card, additive: false);
        await Run(H.Board.DuplicateSelectedCommand);
        RepositoryElementViewModel copy = H.Board.Items.OfType<RepositoryElementViewModel>().Single(c => c.Id != card.Id);
        Assert.False(copy.IsControlOn);

        // Deleted and brought back, it has to be allowed again.
        copy.ToggleControlCommand.Execute(null);
        Assert.True(copy.IsControlOn);
        H.Board.SelectItem(copy, additive: false);
        await Run(H.Board.DeleteSelectedCommand);
        Assert.False(copy.IsControlOn);
        Assert.True(await H.Board.UndoAsync());
        Assert.All(H.Board.Items.OfType<RepositoryElementViewModel>().Where(c => c.Id == copy.Id), c => Assert.False(c.IsControlOn));

        card.Address = "https://github.com/octo/other";
        await Run(card.ShowAddressCommand);
        Assert.False(card.IsControlOn);
        card.Address = "https://github.com/octo/tools";
        await Run(card.ShowAddressCommand);
        Assert.False(card.IsControlOn);
        card.ToggleControlCommand.Execute(null);
        Board other = await H.CreatePadAsync("Other");
        await H.Main.InitializeAsync();
        await H.Main.OpenPadAsync(other.Id);
        await H.Main.OpenPadAsync(_pad.Id);
        Assert.All(H.Board.Items.OfType<RepositoryElementViewModel>(), c => Assert.False(c.IsControlOn));
    }

    [Fact]
    public async Task ClosingAnIssue_AsksOnce_SaysWhat_AndShowsTheNewState()
    {
        RepositoryElementViewModel card = await AllowedAsync();
        await Run(card.OpenItemCommand, card.Items[0]);
        _dialogs.Accept = false;
        await Run(card.CloseIssueCommand);
        Assert.Equal(0, _kit.Web.Count(HttpMethod.Patch, "/issues/7"));
        Assert.False(card.HasNotice);

        _dialogs.Accept = true;
        _dialogs.Asked.Clear();
        _kit.Web.On(HttpMethod.Patch, $"{Root}/issues/7", _ =>
        {
            _kit.Web.Get($"{Root}/issues/7", Issue("closed"));
            return FakeGitHub.Json("{}");
        });
        await Task.WhenAll(Run(card.CloseIssueCommand), Run(card.CloseIssueCommand));
        (string title, string message) = Assert.Single(_dialogs.Asked);
        Assert.Contains("octo/tools", title + message, StringComparison.Ordinal);
        Assert.Contains("Account: sara", message, StringComparison.Ordinal);
        Assert.Equal(1, _kit.Web.Count(HttpMethod.Patch, "/issues/7"));
        Assert.True(card.CanReopenIssue && !card.CanCloseIssue);
        Assert.Equal("Closed", card.Items[0].Item.State);
    }

    [Fact]
    public async Task AForm_KeepsTheWordsWhenGitHubSaysNo_AndArabicArrivesUnchanged()
    {
        RepositoryElementViewModel card = await AllowedAsync();
        card.NewCommand.Execute(null);
        card.Form!.Title = "خلل عند التشغيل";
        card.Form.Text = "السطر الأول\nline 2";
        _kit.Web.Get($"{Root}/issues?state=all", "[]");
        _kit.Web.Post($"{Root}/issues", """{"message":"Resource not accessible by integration"}""", HttpStatusCode.Forbidden);
        await Run(card.SubmitFormCommand);
        Assert.Equal("خلل عند التشغيل", card.Form?.Title);
        Assert.Contains("\"Issues: Read and write\"", card.Notice, StringComparison.Ordinal);

        _kit.Web.Post($"{Root}/issues", """{"number":8}""", HttpStatusCode.Created);
        await Run(card.SubmitFormCommand);
        Assert.False(card.HasForm);
        string body = _kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Post && r.Address.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal)).Body;
        using var sent = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(("خلل عند التشغيل", "السطر الأول\nline 2"), (sent.RootElement.GetProperty("title").GetString(), sent.RootElement.GetProperty("body").GetString()));
    }

    [Fact]
    public async Task AMerge_IsOfTheCommitThatIsShown()
    {
        RepositoryElementViewModel card = await AllowedAsync();
        await Run(card.SelectTabCommand, card.Tabs[1]);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.True(card.CanReview);
        await Eventually.TrueAsync(() => card.HasOverview);
        Assert.Equal(["Merge…", "Squash and Merge…"], card.MergeChoices.Select(c => c.Label));

        _kit.Web.Get($"{Root}/pulls/4", Pull("fff1234567890"));
        await Run(card.MergeChoices[1].Command!);
        Assert.Contains("newer commits", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_dialogs.Asked);
        _kit.Web.Get($"{Root}/pulls/4", Pull());
        _kit.Web.On(HttpMethod.Put, $"{Root}/pulls/4/merge", _ => FakeGitHub.Json("{}"));
        await Run(card.MergeChoices[1].Command!);
        Assert.Contains(Head, _kit.Web.Snapshot().Single(r => r.Method == HttpMethod.Put).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnIssueDraggedToThePad_BecomesACardOrATask_AndABuildDoesNot()
    {
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        DraggedAnswer dragged = card.Items[0].Dragged!;
        await AnswerCards.AddAsync(H.Board, null, dragged.Title, dragged.Text, new Point(900, 0));
        await AnswerCards.AddAsync(H.Board, null, dragged.Title, dragged.Text, new Point(900, 300), asTask: true);
        CanvasItem[] made = [.. (await H.Items.GetByBoardIdAsync(_pad.Id)).Where(i => i.Id != card.Id)];
        Assert.Equal([false, true], made.OrderBy(m => m.Bounds.Y).Select(m => m.IsTask));
        Assert.All(made, m => Assert.EndsWith("Issue #7\nhttps://github.com/octo/tools/issues/7", m.TextContent, StringComparison.Ordinal));
        await Run(card.SelectTabCommand, card.Tabs[2]);
        Assert.Null(card.Items[0].Dragged);
    }

    [Fact]
    public async Task TheLinkedFolder_IsOpenedOnlyWhenItCameFromThisRepository()
    {
        RepositoryElementViewModel card = await RepositoryAsync();
        List<string> folders = [];
        card.OpenFolder = folders.Add;
        await Run(card.OpenLinkedFolderCommand);
        Assert.Contains("No folder of octo/tools", card.Notice, StringComparison.Ordinal);

        CanvasItemViewModel folder = (await H.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 600, 0, title: "Work", textContent: Path.GetTempPath(), enterEditMode: false))!;
        await H.Board.ConnectCardsAsync(folder, card);
        card.ReadOrigin = _ => Task.FromResult(new Maswadda.Application.Git.GitResult<string>("https://github.com/octo/other", null));
        await Run(card.OpenLinkedFolderCommand);
        Assert.Empty(folders);
        card.ReadOrigin = _ => Task.FromResult(new Maswadda.Application.Git.GitResult<string>("git@github.com:Octo/Tools.git", null));
        await Run(card.OpenLinkedFolderCommand);
        Assert.Single(folders);
    }

    [Fact]
    public void AGuest_GetsNeitherCard_AndTheTokenIsNowhere() => ElementScreen.OnUi(async () =>
    {
        await _kit.SignInAsync();
        AccountElementViewModel account = await AccountAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        card.ToggleControlCommand.Execute(null);
        CanvasItem[] stored = [.. await H.Items.GetByBoardIdAsync(_pad.Id)];
        foreach (CanvasItem item in stored)
        {
            SharedCard sent = SharedCards.From(item, new HashSet<Guid> { item.Id }, null);
            Assert.Equal((SharedCard.Hidden, null), (sent.Kind, sent.Text));
            Assert.Null(SharedCards.TypeOf(sent with { Kind = item.ItemType.ToString() }));
        }

        string all = string.Join('\n', stored.Select(i => i.Title + i.TextContent + i.Metadata)) + card.ToMarkdown() + card.SearchText + card.Notice + account.ToMarkdown() + account.SearchText
            + _kit.Log.Text + string.Join('\n', account.Rows.Select(r => r.Text + r.Note + r.State)) + _kit.Settings.Current;
        Assert.All(GitHubKit.Secrets, s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
    });

    [Fact]
    public void ASlowGitHubAndASlowDisk_DoNotStopTheWindow() => ElementScreen.OnUi(async () =>
    {
        await _kit.SignInAsync();
        AccountElementViewModel account = await AccountAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        _kit.Web.On(HttpMethod.Patch, $"{Root}/issues/7", _ => FakeGitHub.Json("{}"));

        // Hangs the calling thread, as a stalled proxy lookup would.
        _kit.Web.Wait = async ct =>
        {
            Thread.Sleep(400);
            await Task.Delay(400, ct);
        };
        Task all = Task.CompletedTask;
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            all = Run(card.CloseIssueCommand);
            await Run(card.SelectTabCommand, card.Tabs[3]);
            await all;
            await Run(card.SelectTabCommand, card.Tabs[4]);
            await Run(account.SignOutCommand, account.Rows[0]);
        });
        output.WriteLine($"Longest pause of the window: {pause.TotalMilliseconds:F0} ms");
        Assert.True(pause < TimeSpan.FromMilliseconds(100), $"{pause.TotalMilliseconds:F0} ms");

        // A server that stays silent: Cancel, and closing the card, end it at once.
        _kit.Web.Wait = ct => Task.Delay(Timeout.Infinite, ct);
        Task load = Run(card.LoadCommand);
        await Eventually.TrueAsync(() => card.IsLoading);
        card.CancelCommand.Execute(null);
        await load;
        Task again = Run(card.LoadCommand);
        card.Dispose();
        await again;
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCards_AreDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        AccountElementViewModel account = await AccountAsync();
        await DrawAsync(account, "account-empty", theme);
        _kit.OfferCode();
        _kit.Answer("""{"error":"authorization_pending"}""", GitHubKit.Pair());
        var typed = new TaskCompletionSource();
        _kit.WhileWaiting = ct => typed.Task.WaitAsync(ct);
        Task signIn = Run(account.SignInCommand, account.Rows[0]);
        await Eventually.TrueAsync(() => account.Rows[0].IsWaiting);
        Assert.Contains("WDJB-MJHT", await DrawAsync(account, "account-code", theme), StringComparison.Ordinal);
        typed.SetResult();
        await signIn;
        await _kit.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, "azure-token");
        await Eventually.TrueAsync(() => account.Rows.All(r => r.Dot == AccountDot.On));
        await DrawAsync(account, "account-signed-in", theme);
        await DrawAsync(account, "account-arabic", theme, FlowDirection.RightToLeft);
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitHubAppClientId = null });
        await _kit.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, null);
        await _kit.SignIn.SignOutAsync();
        await Eventually.TrueAsync(() => account.Rows[0].HasNote);
        await DrawAsync(account, "account-not-set-up", theme);

        RepositoryElementViewModel empty = await AddAsync<RepositoryElementViewModel>(CanvasItemType.Repository, new RepositoryElementCore().Save());
        await DrawAsync(empty, "repository-empty", theme);
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { GitHubAppClientId = GitHubKit.ClientId });
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        await Eventually.TrueAsync(() => card.HasOverview);
        string read = await DrawAsync(card, "repository-list", theme);
        Assert.DoesNotContain("Changes on", read, StringComparison.Ordinal);
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Contains("Changes on", await DrawAsync(card, "repository-issue", theme), StringComparison.Ordinal);
        await DrawAsync(card, "repository-arabic", theme, FlowDirection.RightToLeft);
        card.BackCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[1]);
        card.NewCommand.Execute(null);
        Assert.Contains("New pull request", await DrawAsync(card, "repository-form", theme), StringComparison.Ordinal);
        card.CloseFormCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        await DrawAsync(card, "repository-pull", theme);
        card.BackCommand.Execute(null);
        await Run(card.SelectTabCommand, card.Tabs[2]);
        await Run(card.OpenItemCommand, card.Items[0]);
        await DrawAsync(card, "repository-build", theme);
        await Run(card.ReadLogCommand);
        Assert.True(card.HasReading, card.Notice);
        await DrawAsync(card, "repository-log", theme);
        foreach (CanvasItemViewModel drawn in (CanvasItemViewModel[])[card, empty, account])
        {
            drawn.Dispose(); // on the thread that drew it
        }
    });

    private void Answers()
    {
        FakeGitHub web = _kit.Web;
        web.Get(Root, """{"default_branch":"main","open_issues_count":7,"allow_merge_commit":true,"allow_squash_merge":true,"allow_rebase_merge":false}""");
        web.Get($"{Root}/issues", $"[{Issue("open")},{"""{"number":6,"title":"خلل في قائمة الملفات","state":"open","user":{"login":"sam"},"updated_at":"2026-12-24T08:00:00Z"}"""}]");
        web.Get($"{Root}/issues/7", Issue("open"));
        web.Get($"{Root}/issues/7/comments", """[{"id":1,"user":{"login":"sam"},"body":"It happens here too.","created_at":"2026-12-24T09:00:00Z"}]""");
        web.Get($"{Root}/issues/4/comments", "[]");
        web.Get($"{Root}/pulls", $"[{Pull()}]");
        web.Get($"{Root}/pulls/4", Pull());
        web.Get($"{Root}/pulls/4/reviews", "[]");
        web.Get($"{Root}/commits", """{"state":"success","statuses":[],"check_runs":[]}""");
        web.Get($"{Root}/branches", """[{"name":"main","protected":true},{"name":"feature"}]""");
        web.Get($"{Root}/releases", "[]");
        web.Get($"{Root}/actions/runs", $$"""{"workflow_runs":[{{Build}}]}""");
        web.Get($"{Root}/actions/runs/55", Build);
        web.Get($"{Root}/actions/runs/55/jobs", """{"jobs":[{"id":2,"name":"build","status":"completed","conclusion":"failure","steps":[{"name":"Test","conclusion":"failure"}]}]}""");
        web.On(HttpMethod.Get, $"{Root}/actions/jobs/2/logs", _ =>
        {
            HttpResponseMessage answer = FakeGitHub.Json(string.Empty, HttpStatusCode.Found);
            answer.Headers.Location = new Uri("https://logs.blob.core.windows.net/1");
            return answer;
        });
        web.Get("https://logs.blob.core.windows.net/1", "2026-12-24T10:00:12.5Z Running 120 tests\n2026-12-24T10:00:13.5Z Failed Sums.Adds: expected 4, was 5\n2026-12-24T10:00:14.5Z ##[error]Process completed with exit code 1.");
    }

    private const string Build = """{"id":55,"run_number":12,"run_attempt":1,"name":"CI","display_title":"Fix the sums","status":"completed","conclusion":"failure","head_branch":"feature","event":"push","triggering_actor":{"login":"sam"},"created_at":"2026-12-24T10:00:00Z","updated_at":"2026-12-24T10:02:00Z","actor":{"login":"sam"}}""";

    private static string Issue(string state) =>
        $$"""{"number":7,"title":"Crash at start when the settings are empty","body":"Steps:\n1. Start\n2. Look","state":"{{state}}","comments":1,"user":{"login":"sam"},"updated_at":"2026-12-24T08:00:00Z"}""";

    private static string Pull(string sha = Head) =>
        $$$"""{"number":4,"title":"Fix the sums","body":"Adds a test.","state":"open","draft":false,"merged":false,"mergeable":true,"user":{"login":"sam"},"updated_at":"2026-12-24T08:00:00Z","head":{"ref":"feature","sha":"{{{sha}}}"},"base":{"ref":"main"}}""";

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
            CanvasItemType.Repository, new RepositoryElementCore(new RepositoryElementData { Address = "https://github.com/octo/tools" }).Save());
        await Run(card.LoadCommand);
        Assert.True(card.Items.Count > 0, card.Notice);
        return card;
    }

    private async Task<RepositoryElementViewModel> AllowedAsync()
    {
        await _kit.SignInAsync();
        RepositoryElementViewModel card = await RepositoryAsync();
        card.ToggleControlCommand.Execute(null);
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

    internal static Task Run(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    /// <summary>The window's thread, when the test runs on one.</summary>
    internal static Dispatcher? WindowOrNone() => SynchronizationContext.Current is DispatcherSynchronizationContext ? Dispatcher.CurrentDispatcher : null;

    /// <summary>Draws the card with the pointer nowhere on it, and gives its visible words.</summary>
    internal static async Task<string> DrawAsync(CanvasItemViewModel card, string name, string theme, FlowDirection direction = FlowDirection.LeftToRight)
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var chrome = new ElementChrome { DataContext = card, FlowDirection = direction };
        Border pad = ElementScreen.Host(chrome);
        pad.Padding = new Thickness(12);
        pad.Resources = resources;
        pad.Background = (Brush)resources["WindowBackgroundBrush"];
        System.Windows.Documents.TextElement.SetForeground(pad, (Brush)resources["TextPrimaryBrush"]);
        await ElementScreen.ShowAsync(pad, new Size(card.Width + 24, card.Height + 24));
        CardPictures.Save(pad, $"{name}-{theme}", 1.5);
        string words = string.Join('\n', Texts(pad).Where(t => t.IsVisible || t.ActualHeight > 0).Select(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) is { Length: > 0 } runs ? runs : t.Text));
        pad.Child = null;
        return words;
    }

    private static IEnumerable<TextBlock> Texts(DependencyObject from)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(from, i);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is TextBlock text)
            {
                yield return text;
            }

            foreach (TextBlock inner in Texts(child))
            {
                yield return inner;
            }
        }
    }
}
