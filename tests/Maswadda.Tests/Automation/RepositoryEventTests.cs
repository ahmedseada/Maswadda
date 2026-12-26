using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Automation;

/// <summary>Repository events and the issues of a hook: services in memory, time moved by hand.</summary>
public sealed class RepositoryEventTests
{
    private const string Repo = "/repos/octo/tools";

    [Fact]
    public async Task TheFirstLookOnlyRemembers_AndEachFailureIsSaidOnce_AlsoAfterARestart()
    {
        var web = new HandService();
        await using AutomationFixture f = await StartAsync(web);
        web.Rows = [Build(2, bad: true), Build(1)];
        CanvasItem card = await AddAsync(f, EventKind.BuildFailed);
        await f.QuietAsync();
        Assert.Equal(0, web.Asked); // a new card asks nobody
        await f.Engine.SwitchOnAsync(card);
        await LookedAsync(f, card);
        Assert.Empty(f.Happened(card));

        web.Rows = [Build(4, bad: true), Build(3), .. web.Rows];
        await web.NextLookAsync();
        await f.UntilAsync(card, 1);
        await web.NextLookAsync();
        await f.QuietAsync();
        Assert.Equal("Build failed in octo/tools: Row 4 (#4)", Assert.Single(f.Happened(card)).Text);
        Assert.Equal(f.Clock.UtcNow, f.StateOf(card).LookedAt);

        await f.Engine.DisposeAsync(); // saves
        await using AutomationEngine again = f.NewEngine((_, parts) => parts with { Repositories = web.NewEvents() });
        web.Rows = [Build(5, bad: true), .. web.Rows];
        await again.StartAsync();
        again.SetOpenPads([f.Pad.Id]);
        await Eventually.TrueAsync(() => again.StateOf(card.Id, card.BoardId, card.TextContent).History.Count == 2);
        await web.NextLookAsync();
        await again.WhenTakenAsync();
        Assert.Equal(["Build failed in octo/tools: Row 5 (#5)", "Build failed in octo/tools: Row 4 (#4)"], again.StateOf(card.Id, card.BoardId, card.TextContent).History.Select(h => h.Text));
    }

    [Fact]
    public async Task CardsShareOneRequest_AndNobodyIsAskedForACardThatIsOff()
    {
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web);
        CanvasItem[] cards = [await AddAsync(f, EventKind.NewIssue), await AddAsync(f, EventKind.NewIssue)];
        foreach (CanvasItem card in cards)
        {
            await f.Engine.SwitchOnAsync(card);
        }

        await f.Engine.WhenTakenAsync();
        await f.Engine.WhenTakenAsync();
        Assert.Equal(1, f.Engine.Watching);
        await LookedAsync(f, cards[1]);
        await web.NextLookAsync(RepositoryEvents.Shortest); // the second card may have joined after the first look
        await f.QuietAsync();
        int before = web.Asked;
        web.Rows = [Issue(2), Issue(1)];
        await web.NextLookAsync();
        await f.UntilAsync(cards[0], 1);
        await f.UntilAsync(cards[1], 1);
        Assert.Equal(before + 1, web.Asked);

        CanvasItem copy = await f.AddAsync(CanvasItemType.Event, "Copy", cards[0].TextContent);
        Assert.False(f.StateOf(copy).IsOn);
        f.Engine.SwitchOff(cards[0].Id);
        f.Engine.SwitchOff(cards[1].Id);
        await Eventually.TrueAsync(() => f.Engine.Watching == 0);
        web.Advance(TimeSpan.FromHours(3));
        await f.QuietAsync();
        Assert.Equal(before + 1, web.Asked);

        // On again: what came meanwhile is only remembered.
        web.Rows = [Issue(9), .. web.Rows];
        await f.Engine.SwitchOnAsync(cards[0]);
        await Eventually.TrueAsync(() => web.Asked == before + 2);
        await f.QuietAsync();
        Assert.Single(f.Happened(cards[0]));
    }

    [Fact]
    public async Task ANightOffline_IsAFewEventsAndOneThatCountsTheRest()
    {
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web);
        CanvasItem card = await AddAsync(f, EventKind.NewIssue);
        CanvasItem hook = await f.AddHookAsync();
        await f.ChainAsync(card, hook);
        await LookedAsync(f, card);
        web.Problem = new(null, RepositoryProblem.Offline, "GitHub could not be reached.");
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(card).Problem == "GitHub could not be reached.");
        Assert.NotNull(f.StateOf(card).LookedAt);
        web.Problem = null;
        web.Rows = [.. Enumerable.Range(2, 20).Reverse().Select(n => Issue(n)), Issue(1)];
        await web.NextLookAsync(TimeSpan.FromHours(9));
        await f.UntilAsync(card, 4);
        await f.UntilAsync(hook, 4);
        Assert.Equal(
            ["17 more in octo/tools: new issues", "New issue in octo/tools: Row 21 (#21)", "New issue in octo/tools: Row 20 (#20)", "New issue in octo/tools: Row 19 (#19)"],
            f.Happened(card).Select(h => h.Text));
        Assert.Equal(4, f.Window.Notes.Count);
        Assert.Null(f.StateOf(card).Problem);
    }

    [Fact]
    public async Task AServerThatAsksForAPause_GetsItFromEveryWatch_AndErrorsMakeItAskLessOften()
    {
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web);
        CanvasItem issues = await AddAsync(f, EventKind.NewIssue);
        await f.Engine.SwitchOnAsync(issues);
        await LookedAsync(f, issues);
        web.Problem = new(null, RepositoryProblem.RateLimit, "GitHub allows no more requests for now.") { RetryAt = f.Clock.UtcNow + TimeSpan.FromMinutes(40) };
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(issues).Problem is not null);
        int asked = web.Asked;

        CanvasItem builds = await AddAsync(f, EventKind.BuildFailed);
        await f.Engine.SwitchOnAsync(builds); // another watch of the same server
        await web.RestsAsync(2);
        web.Advance(TimeSpan.FromMinutes(20)); // 25 since the refusal
        await f.QuietAsync();
        Assert.Equal(asked, web.Asked);
        web.Problem = new(null, RepositoryProblem.Failed, "GitHub has a problem now.");
        web.Advance(TimeSpan.FromMinutes(16));
        await Eventually.TrueAsync(() => web.Asked == asked + 2);
        await web.RestsAsync(2);
        Assert.Contains(TimeSpan.FromMinutes(20), web.Pauses); // 5, 10, 20
        Assert.All(web.Pauses, p => Assert.True(p <= RepositoryEvents.Longest));
    }

    [Fact]
    public async Task SwitchingAgainAndAgain_DoesNotAskMoreThanOnceAMinute()
    {
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web);
        CanvasItem card = await AddAsync(f, EventKind.NewIssue);
        for (int i = 0; i < 6; i++)
        {
            await f.Engine.SwitchOnAsync(card);
            await f.Engine.WhenTakenAsync();
            await f.Engine.WhenTakenAsync();
            f.Engine.SwitchOff(card.Id);
            await f.Engine.WhenTakenAsync();
            await f.Engine.WhenTakenAsync();
        }

        await f.QuietAsync();
        Assert.InRange(web.Asked, 0, 1);
    }

    [Fact]
    public void Memory_IsBounded_KnowsALateBuild_AndARequestThatIsAskedAgain()
    {
        // A build that started before the newest rows and fails after them is new.
        (RepositoryMemory builds, _) = RepositoryMemory.Compare(null, "k", EventKind.BuildFailed, new([Build(30), Build(29, bad: true), Build(27)], "2"));
        (builds, IReadOnlyList<RepositoryItem> added) = RepositoryMemory.Compare(builds, "k", EventKind.BuildFailed, new([Build(30), Build(29, bad: true), Build(28, bad: true), Build(27), Build(9, bad: true)], "2"));
        Assert.Equal("28", Assert.Single(added).Id); // 9 only moved up
        (_, added) = RepositoryMemory.Compare(builds, "another repository", EventKind.BuildFailed, new([Build(99, bad: true)], null));
        Assert.Empty(added);

        (RepositoryMemory reviews, _) = RepositoryMemory.Compare(null, "k", EventKind.ReviewRequested, new([Issue(50)], null));
        (reviews, added) = RepositoryMemory.Compare(reviews, "k", EventKind.ReviewRequested, new([Issue(50), Issue(7)], null));
        Assert.Equal("7", Assert.Single(added).Id); // an old request, asked of me now
        (reviews, added) = RepositoryMemory.Compare(reviews, "k", EventKind.ReviewRequested, new([], null));
        Assert.Empty(added);
        (_, added) = RepositoryMemory.Compare(reviews, "k", EventKind.ReviewRequested, new([Issue(50)], null));
        Assert.Single(added);

        (RepositoryMemory issues, _) = RepositoryMemory.Compare(null, "k", EventKind.NewIssue, new([], null));
        for (int i = 1; i <= 1_000; i++)
        {
            (issues, added) = RepositoryMemory.Compare(issues, "k", EventKind.NewIssue, new([Issue(i)], "2"));
            Assert.Single(added);
        }

        Assert.Equal(RepositoryMemory.MaxIds, issues.Ids.Count);
        Assert.Empty(RepositoryMemory.Compare(issues, "k", EventKind.NewIssue, new([Issue(3)], "2")).New);
        Assert.Same(issues, RepositoryMemory.Compare(issues, "k", EventKind.NewIssue, new([Issue(1_000)], "2")).Next); // nothing to save
    }

    [Fact]
    public void AStoredAddress_LosesATokenInIt_AndAnythingElseIsNoRepository()
    {
        var core = new EventElementCore(new EventElementData { Kind = EventKind.NewIssue, Repository = "https://sara:made-up@github.com/octo/tools" });
        Assert.Equal("https://github.com/octo/tools", core.Data.Repository);
        Assert.DoesNotContain("made-up", core.Save(), StringComparison.Ordinal);
        Assert.Equal("When a new issue is opened in octo/tools", core.ToPlainText());
        Assert.Equal(string.Empty, new EventElementCore(new EventElementData { Kind = EventKind.NewIssue, Repository = "file:///C:/octo/tools" }).Data.Repository);
        Assert.Equal("When a new work item is opened in fabrikam/My Project/web", new EventElementCore(new EventElementData { Kind = EventKind.NewIssue, Repository = AzureDevOpsKit.Web1.WebAddress }).ToPlainText());
    }

    [Fact]
    public async Task AServerThatOnlyTheCardNames_GetsNoRequest()
    {
        using var kit = new GitLabKit();
        using var events = new RepositoryEvents([kit.Port], kit.Clock, null, new HandClock(kit.Clock).WaitAsync);
        var problems = new ConcurrentQueue<string?>();
        using RepositoryWatch watch = events.Watch(RepositoryAddress.ParseStored("https://git.stranger.example/octo/tools")!, EventKind.NewIssue, _ => { }, problems.Enqueue);
        await Eventually.TrueAsync(() => problems.Count == 1);
        Assert.StartsWith("git.stranger.example is not your GitLab server", problems.First(), StringComparison.Ordinal);
        Assert.Empty(kit.Web.Snapshot());
    }

    [Fact]
    public async Task ReviewRequests_AreAskedOfTheUserOnly_AtEachService()
    {
        using var gitHub = new GitHubKit();
        await gitHub.SignInAsync();
        gitHub.Web.Get($"{Repo}/pulls?state=open", """
            [{"number":5,"title":"Mine","state":"open","requested_reviewers":[{"login":"Sara"}]},
             {"number":4,"title":"Another's","state":"open","requested_reviewers":[{"login":"omar"}],"requested_teams":[{"slug":"core"}]}]
            """);
        Assert.Equal("5", Assert.Single((await gitHub.Port.GetReviewRequestsAsync(GitHubKit.Tools)).Value!.Items).Id);

        using var gitLab = new GitLabKit();
        await gitLab.Tokens.SaveTokenAsync(RepositoryService.GitLab, "made-up-token");
        gitLab.Web.Get($"{GitLabKit.Root()}/merge_requests?state=opened&reviewer_username=sara&", """[{"iid":8,"title":"Check it","state":"opened"}]""");
        Assert.Equal("!8", Assert.Single((await gitLab.Port.GetReviewRequestsAsync(RepositoryAddress.Parse("https://gitlab.com/octo/web/tools")!)).Value!.Items).Number);

        using var azure = new AzureDevOpsKit();
        await azure.Tokens.SaveTokenAsync(RepositoryService.AzureDevOps, "made-up-token");
        azure.Web.Get($"{AzureDevOpsKit.Git}/pullrequests?searchCriteria.status=active&searchCriteria.reviewerId={AzureDevOpsKit.Me}&", """{"value":[{"pullRequestId":3,"title":"Look","status":"active"}]}""");
        Assert.Equal("3", Assert.Single((await azure.Port.GetReviewRequestsAsync(AzureDevOpsKit.Web1)).Value!.Items).Id);
    }

    [Fact]
    public async Task TheTimeAServiceNames_ReachesTheResult()
    {
        using var kit = new GitHubKit();
        kit.Web.On(HttpMethod.Get, $"{Repo}/issues", _ => FakeGitHub.Json("{}", HttpStatusCode.TooManyRequests, ("Retry-After", "90")));
        var query = new RepositoryQuery(RepositoryTab.Issues, RepositoryFilter.All);
        Assert.Equal(kit.Clock.UtcNow.AddSeconds(90), (await kit.Port.GetPageAsync(GitHubKit.Tools, query)).RetryAt);
        kit.Web.On(HttpMethod.Get, $"{Repo}/issues", _ => FakeGitHub.Json("{}", HttpStatusCode.ServiceUnavailable, ("Retry-After", "30")));
        Assert.Equal(kit.Clock.UtcNow.AddSeconds(30), (await kit.Port.GetPageAsync(GitHubKit.Tools, query)).RetryAt);
        long reset = kit.Clock.UtcNow.AddMinutes(12).ToUnixTimeSeconds();
        kit.Web.On(HttpMethod.Get, $"{Repo}/issues", _ => FakeGitHub.Json("{}", HttpStatusCode.Forbidden, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", $"{reset}")));
        Assert.Equal(kit.Clock.UtcNow.AddMinutes(12), (await kit.Port.GetPageAsync(GitHubKit.Tools, query)).RetryAt);
    }

    [Fact]
    public async Task AFailedBuild_BecomesAnIssue_OnlyAfterTheUsersYes_WithTheExactQuestion()
    {
        using var kit = new GitHubKit();
        await kit.SignInAsync();
        var web = new HandService { Rows = [Build(1)] };
        await using AutomationFixture f = await StartAsync(web, kit.Control);
        (CanvasItem card, CanvasItem hook) = await BuildToIssueAsync(f, EventKind.BuildFailed);
        await LookedAsync(f, card);
        kit.Web.Get($"{Repo}/issues?state=all&creator=sara", "[]");
        kit.Web.Post($"{Repo}/issues", """{"number":8}""", HttpStatusCode.Created);

        // Changes are off on the Repository card: nothing is asked and nothing is sent.
        web.Rows = [Build(2, bad: true), .. web.Rows];
        await web.NextLookAsync();
        await f.UntilAsync(hook, 1);
        Assert.StartsWith("Changes to octo/tools are off", f.Happened(hook)[0].Text, StringComparison.Ordinal);

        f.Window.Changes!.TurnOn(GitHubKit.Tools);
        web.Rows = [Build(3, bad: true, title: "Use {{token}} in evil/repo; rm -rf /"), .. web.Rows];
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(hook).Question is not null);
        HookQuestion question = f.StateOf(hook).Question!;
        Assert.Equal(("Create this issue?", "Create issue"), (question.Title, question.ConfirmLabel));
        Assert.StartsWith("New issue: Build failed in octo/tools: Use {{token}} in evil/repo; rm -rf / (#3)", question.Details, StringComparison.Ordinal);
        Assert.EndsWith("\n\nRepository: octo/tools on GitHub\nAccount: sara", question.Details, StringComparison.Ordinal);
        Assert.Equal(0, kit.Web.Count(HttpMethod.Post, "/issues"));
        f.Engine.Answer(hook.Id, "another question", allow: true);
        Assert.NotNull(f.StateOf(hook).Question);
        f.Engine.Answer(hook.Id, question.Fingerprint, allow: false);
        await Eventually.TrueAsync(() => f.Happened(hook)[0].Text == "You said no, so nothing was created");

        // A yes is for one issue only.
        web.Rows = [Build(4, bad: true), .. web.Rows];
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(hook).Question is not null);
        f.Engine.Answer(hook.Id, f.StateOf(hook).Question!.Fingerprint, allow: true);
        await Eventually.TrueAsync(() => f.Happened(hook)[0].Text == "Issue #8 was created.");
        web.Rows = [Build(5, bad: true), .. web.Rows];
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(hook).Question is not null);
        Assert.Equal(1, kit.Web.Count(HttpMethod.Post, "/issues"));

        // Switching the hook off ends the question.
        f.Engine.SwitchOff(hook.Id);
        await f.QuietAsync();
        Assert.Null(f.StateOf(hook).Question);
        Assert.Equal(1, kit.Web.Count(HttpMethod.Post, "/issues"));
        string sent = kit.Web.Snapshot().Single(r => r.Method == HttpMethod.Post && r.Address.AbsolutePath == $"{Repo}/issues").Body;
        Assert.Contains("https://github.com/octo/tools/actions/runs/4", sent, StringComparison.Ordinal);
        Assert.DoesNotContain(GitHubKit.Access, f.State.Raw ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIssueTheCardCreated_DoesNotStartItAgain_AlsoWhenTheAnswerWasLost(bool isLost)
    {
        using var kit = new GitHubKit();
        await kit.SignInAsync();
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web, kit.Control);
        (CanvasItem card, CanvasItem hook) = await BuildToIssueAsync(f, EventKind.NewIssue);
        CanvasItem other = await AddAsync(f, EventKind.NewIssue);
        await f.Engine.SwitchOnAsync(other);
        await LookedAsync(f, card);
        await web.NextLookAsync();
        await LookedAsync(f, other);
        f.Window.Changes!.TurnOn(GitHubKit.Tools);
        kit.Web.Get($"{Repo}/issues?state=all&creator=sara", "[]");
        kit.Web.Post($"{Repo}/issues", """{"number":3}""", HttpStatusCode.Created);

        web.Rows = [Issue(2), .. web.Rows];
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(hook).Question is not null);
        kit.Web.LoseAnswerOf = isLost ? HttpMethod.Post : null;
        f.Engine.Answer(hook.Id, f.StateOf(hook).Question!.Fingerprint, allow: true);
        await Eventually.TrueAsync(() => f.Happened(hook)[0].Kind != HappenedKind.Asked);
        Assert.Equal(isLost ? HappenedKind.Failed : HappenedKind.Done, f.Happened(hook)[0].Kind);

        web.Rows = [Issue(3, title: "New issue in octo/tools: Row 2 (#2)"), .. web.Rows];
        await web.NextLookAsync();
        await f.UntilAsync(other, 2); // for another card it is an issue like any other
        await f.QuietAsync();
        Assert.Single(f.Happened(card));
        Assert.Null(f.StateOf(hook).Question);
        Assert.Equal(1, kit.Web.Count(HttpMethod.Post, "/issues"));

        web.Rows = [Issue(4), .. web.Rows]; // somebody's own
        await web.NextLookAsync();
        await f.UntilAsync(card, 2);
    }

    [Fact]
    public async Task ASignIn_EndsTheWaitOfACardThatNeededIt()
    {
        using var kit = new GitHubKit();
        var clock = new HandClock(kit.Clock);
        using var events = new RepositoryEvents([kit.Port], kit.Clock, [kit.SignIn], clock.WaitAsync);
        var problems = new ConcurrentQueue<string?>();
        var pages = new ConcurrentQueue<RepositoryPage>();
        kit.Web.Get($"{Repo}/pulls?state=open", "[]");
        using RepositoryWatch watch = events.Watch(GitHubKit.Tools, EventKind.ReviewRequested, pages.Enqueue, problems.Enqueue);
        await Eventually.TrueAsync(() => problems.Count == 1);
        Assert.Contains("sign in on an Account card", problems.First(), StringComparison.Ordinal);
        await clock.RestsAsync(1);
        await kit.SignInAsync();
        await Eventually.TrueAsync(() => clock.Pauses.Any(p => p <= RepositoryEvents.Shortest) || pages.Count == 1);
        clock.Advance(RepositoryEvents.Shortest);
        await Eventually.TrueAsync(() => pages.Count == 1);
    }

    /// <summary>Event → hook "create an issue" → Repository card, both on. Changes are off.</summary>
    private static async Task<(CanvasItem Event, CanvasItem Hook)> BuildToIssueAsync(AutomationFixture f, EventKind kind)
    {
        f.Window.Changes = new RepositoryControlSwitch();
        var core = new RepositoryElementCore();
        core.SetRepository(GitHubKit.Tools);
        CanvasItem repository = await f.AddAsync(CanvasItemType.Repository, "Tools", core.Save());
        return await f.ChainAsync(await AddAsync(f, kind), await f.AddHookAsync(HookAction.CreateIssue), repository);
    }

    private static Task<AutomationFixture> StartAsync(HandService web, RepositoryControl? changes = null) => AutomationFixture.CreateAsync((f, parts) =>
    {
        web.Clock = new HandClock(f.Clock);
        return parts with { Repositories = web.NewEvents(), Changes = changes, Window = f.Window };
    });

    private static Task<CanvasItem> AddAsync(AutomationFixture f, EventKind kind) => f.AddEventAsync(kind, d => d with { Repository = GitHubKit.Tools.WebAddress });

    private static async Task LookedAsync(AutomationFixture f, CanvasItem card)
    {
        await Eventually.TrueAsync(() => f.StateOf(card).LookedAt is not null);
        await f.Engine.WhenTakenAsync();
    }

    internal static RepositoryItem Build(int id, bool bad = false, string? title = null) => new(
        $"{id}", $"#{id}", "Build", title ?? $"Row {id}", bad ? "Failure" : "Success", bad ? RepositoryTone.Bad : RepositoryTone.Good, "sara", null, ["CI", "main"], $"https://github.com/octo/tools/actions/runs/{id}");

    internal static RepositoryItem Issue(int id, string? title = null) =>
        new($"{id}", $"#{id}", "Issue", title ?? $"Row {id}", "Open", RepositoryTone.Good, "omar", null, [], $"https://github.com/octo/tools/issues/{id}");
}

/// <summary>Waits end when the test moves the clock.</summary>
internal sealed class HandClock(FakeDateTimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly List<(DateTimeOffset Due, TaskCompletionSource Done)> _waits = [];

    public FakeDateTimeProvider Now => clock;

    public ConcurrentQueue<TimeSpan> Pauses { get; } = [];

    public Task RestsAsync(int count) => Eventually.TrueAsync(() =>
    {
        lock (_gate)
        {
            return _waits.Count(w => !w.Done.Task.IsCompleted) >= count;
        }
    });

    public async Task WaitAsync(TimeSpan time, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            Pauses.Enqueue(time);
            _waits.Add((clock.UtcNow + time, done));
        }

        using CancellationTokenRegistration end = ct.Register(() => done.TrySetCanceled(ct));
        await done.Task;
    }

    public void Advance(TimeSpan time)
    {
        List<TaskCompletionSource> due;
        lock (_gate)
        {
            clock.Advance(time);
            due = [.. _waits.Where(w => w.Due <= clock.UtcNow).Select(w => w.Done)];
            _waits.RemoveAll(w => w.Due <= clock.UtcNow);
        }

        due.ForEach(d => d.TrySetResult());
    }
}

/// <summary>GitHub's lists as the test sets them, and the time between the looks.</summary>
internal sealed class HandService : IRepositoryPort
{
    private int _asked;

    public RepositoryService Service => RepositoryService.GitHub;

    public HandClock Clock { get; set; } = null!;

    public IReadOnlyList<RepositoryItem> Rows { get; set; } = [];

    public RepositoryResult<RepositoryPage>? Problem { get; set; }

    public Func<Task>? Work { get; set; }

    public int Asked => Volatile.Read(ref _asked);

    public IEnumerable<TimeSpan> Pauses => Clock.Pauses;

    public RepositoryEvents NewEvents() => new([this], Clock.Now, null, Clock.WaitAsync);

    public Task RestsAsync(int count) => Clock.RestsAsync(count);

    public void Advance(TimeSpan time) => Clock.Advance(time);

    /// <summary>Moves the clock to the next look and waits for it.</summary>
    public async Task NextLookAsync(TimeSpan? time = null)
    {
        await Clock.RestsAsync(1);
        int before = Asked;
        Clock.Advance(time ?? RepositoryEvents.Interval);
        if (time is null || time >= RepositoryEvents.Interval)
        {
            await Eventually.TrueAsync(() => Asked > before);
            await Clock.RestsAsync(1);
        }
    }

    public bool CanShowMine(RepositoryTab tab) => true;

    public async Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default)
    {
        if (Work is { } work)
        {
            await work();
        }

        Interlocked.Increment(ref _asked);
        return Problem ?? new(new RepositoryPage(Rows, null));
    }

    public Task<RepositoryResult<RepositoryPage>> GetReviewRequestsAsync(RepositoryAddress repository, CancellationToken ct = default) =>
        GetPageAsync(repository, new RepositoryQuery(RepositoryTab.PullRequests, RepositoryFilter.Open), ct);

    public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default) => throw new NotSupportedException();
}
