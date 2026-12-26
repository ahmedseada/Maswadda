using System.Windows.Controls;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Automation.RepositoryEventTests;

namespace Maswadda.Tests.Automation;

/// <summary>The Event and Hook cards with a repository, as they are drawn and clicked, on a desktop nobody sees.</summary>
public sealed class RepositoryEventCardTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", false)]
    [InlineData("Light", true)]
    public void TheCards_AreDrawn(string theme, bool isArabic) => HiddenDesktop.Run(async () =>
    {
        using var kit = new GitHubKit();
        await kit.SignInAsync();
        kit.Web.Get("/repos/octo/tools/issues?state=all&creator=sara", "[]");
        var web = new HandService { Rows = [Build(1)] };
        await using AutomationFixture f = await StartAsync(web, kit.Control);
        f.Window.Changes = new RepositoryControlSwitch();
        f.Window.Changes.TurnOn(GitHubKit.Tools);
        CanvasItem chooses = await f.AddEventAsync(EventKind.NewIssue);
        CanvasItem builds = await AddAsync(f, EventKind.BuildFailed);
        CanvasItem reviews = await AddAsync(f, EventKind.ReviewRequested);
        CanvasItem hook = await f.AddHookAsync(HookAction.CreateIssue);
        var core = new RepositoryElementCore();
        core.SetRepository(GitHubKit.Tools);
        await f.ChainAsync(builds, hook, await f.AddAsync(CanvasItemType.Repository, "Tools", core.Save()));
        await Eventually.TrueAsync(() => f.StateOf(builds).LookedAt is not null);
        web.Rows = [Build(412, bad: true, title: isArabic ? "إصلاح صفحة الدخول" : "Fix the login page"), .. web.Rows];
        await web.NextLookAsync();
        await Eventually.TrueAsync(() => f.StateOf(hook).Question is not null);
        web.Problem = new(null, RepositoryProblem.NeedsToken, "GitHub knows what is yours only when you sign in on an Account card, or set a token in Settings › Integrations.");
        await f.Engine.SwitchOnAsync(reviews);
        await Eventually.TrueAsync(() => f.StateOf(reviews).Problem is not null);
        CanvasItemViewModel[] cards =
        [
            await OpenAsync(f, chooses, 320, 112, isArabic ? "حدث" : null), await OpenAsync(f, builds, 320, 130, isArabic ? "بناء فاشل" : null),
            await OpenAsync(f, reviews, 320, 130, isArabic ? "مراجعة" : null), await OpenAsync(f, hook, 340, 330, isArabic ? "خطّاف" : null)
        ];
        if (isArabic)
        {
            foreach (CanvasItemViewModel card in cards)
            {
                card.ToggleDirectionCommand.Execute(null);
            }
        }

        await Task.Delay(500);
        Border drawn = await SmallPicture.DrawAsync(isArabic ? "repository-events-arabic" : "repository-events", theme, cards);
        string all = string.Join(' ', SmallPicture.In<TextBlock>(drawn).Select(t => t.Text));
        Assert.Contains("a build fails", all, StringComparison.Ordinal);
        Assert.Contains("Looked just now", all, StringComparison.Ordinal);
        Assert.Contains("Choose the repository.", all, StringComparison.Ordinal);
        Assert.Contains("Account: sara", all, StringComparison.Ordinal);
        Assert.Contains("Create issue", string.Join(' ', SmallPicture.In<Button>(drawn).Select(b => b.Content as string)), StringComparison.Ordinal);
        Dispose(cards);
    });

    [Fact]
    public void ChoosingARepositoryEvent_SwitchesNothingOn_AndAGuestCanNot() => HiddenDesktop.Run(async () =>
    {
        var web = new HandService { Rows = [Issue(1)] };
        await using AutomationFixture f = await StartAsync(web);
        var core = new RepositoryElementCore();
        core.SetRepository(GitHubKit.Tools);
        CanvasItem place = await f.AddAsync(CanvasItemType.Repository, "Tools", core.Save());
        var repository = (RepositoryElementViewModel)await OpenAsync(f, place, 440, 480);
        var window = new AutomationWindow(f.Pads.Board, new WindowBus(Dispatcher.CurrentDispatcher), f.Pads.Notifications);
        Assert.Same(repository.Control, await window.ChangesOfAsync(f.Pad.Id, place.Id));
        Assert.Null(await window.ChangesOfAsync(Guid.NewGuid(), place.Id));
        CanvasItem creates = await f.AddHookAsync(HookAction.CreateIssue);
        await f.ChainAsync(await f.AddEventAsync(EventKind.TimerEnds), creates, place);
        var hook = (HookElementViewModel)await OpenAsync(f, creates, 320, 124);
        await Eventually.TrueAsync(() => hook.Note == "Allow changes in the right-click menu of the Repository card.");
        CanvasItem item = await f.AddAsync(CanvasItemType.Event, "Event", new EventElementCore().Save());
        var card = (EventElementViewModel)await OpenAsync(f, item, 300, 112);
        await ChooseAsync(card.FirstChoices, "event.kind.cardadded");
        await Eventually.TrueAsync(() => card.IsOn);
        await ChooseAsync(card.FirstChoices, "event.kind.newissue"); // the one Repository card of the pad is taken
        await Eventually.TrueAsync(() => card.Sentence.Count == 4);
        Assert.Equal("When a new issue is opened in octo/tools", string.Join(' ', card.Sentence.Select(p => p.Text)));
        await f.QuietAsync();
        Assert.False(card.IsOn);
        Assert.Equal(0, web.Asked);

        card.ToggleSwitchCommand.Execute(null);
        await Eventually.TrueAsync(() => card.LookedText == "Looked just now");
        await f.Pads.Board.SetProjectFolderAsync(f.Pad.Id, AppContext.BaseDirectory);
        card.ReadOrigin = _ => Task.FromResult(new GitResult<string>("https://sara:made-up@github.com/octo/other.git", null));
        await ChooseAsync(card.Sentence[3].Choices!, "event.repository.project");
        await Eventually.TrueAsync(() => card.Sentence[3].Text == "octo/other");
        Assert.True(card.IsOn);
        Assert.DoesNotContain("made-up", await f.TextAsync(item), StringComparison.Ordinal);

        typeof(BoardViewModel).GetMethod("ShowAsGuest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(f.Pads.Board, [new Func<ActionDescriptor, bool>(_ => true)]);
        await ChooseAsync(card.Sentence[3].Choices!, "event.repository.https://github.com/octo/tools");
        await ChooseAsync(card.FirstChoices, "event.kind.buildfailed");
        Assert.False(card.CanSwitch);
        Assert.Null(await window.ChangesOfAsync(f.Pad.Id, place.Id));
        Assert.Contains("octo/other", await f.TextAsync(item), StringComparison.Ordinal);
        Dispose([card, hook, repository]);
    });

    [Fact]
    [RunsAlone]
    public void ASlowService_DoesNotHoldUpTheWindow() => HiddenDesktop.Run(async () =>
    {
        var web = new HandService { Rows = [Issue(1)] };
        web.Work = async () =>
        {
            Thread.Sleep(150); // hangs the calling thread, as a stalled proxy lookup would
            await Task.Delay(150);
        };
        await using AutomationFixture f = await StartAsync(web);
        List<EventElementViewModel> cards = [];
        for (int i = 0; i < 20; i++)
        {
            cards.Add((EventElementViewModel)await OpenAsync(f, await AddAsync(f, i % 2 == 0 ? EventKind.NewIssue : EventKind.BuildFailed), 300, 130));
        }

        await SmallPicture.DrawAsync("repository-events-many", "Light", [.. cards]);
        TimeSpan longest = await UiPause.LongestAsync(async () =>
        {
            foreach (EventElementViewModel card in cards)
            {
                card.ToggleSwitchCommand.Execute(null);
            }

            await Eventually.TrueAsync(() => cards.All(c => c.LookedText.Length > 0));
            web.Rows = [.. Enumerable.Range(2, 25).Reverse().Select(n => Issue(n)), Issue(1)];
            await web.RestsAsync(2);
            web.Advance(RepositoryEvents.Interval);
            await Eventually.TrueAsync(() => cards.Where((_, i) => i % 2 == 0).All(c => c.Lines.Count == 4));
        });
        output.WriteLine($"20 Event cards on two lists of a slow service, 25 new rows: longest pause {longest.TotalMilliseconds:F0} ms");
        Dispose(cards);
        Assert.True(longest < UiPause.Allowed, $"{longest.TotalMilliseconds:F0} ms");
    });

    private static async Task<AutomationFixture> StartAsync(HandService web, RepositoryControl? changes = null)
    {
        AutomationFixture f = await AutomationFixture.CreateAsync((fixture, parts) =>
        {
            web.Clock = new HandClock(fixture.Clock);
            return parts with { Repositories = web.NewEvents(), Changes = changes, Window = fixture.Window };
        }, new WindowBus(Dispatcher.CurrentDispatcher));
        f.Pads.Board.AttachHistory(null, f.History);
        return f;
    }

    private static Task<CanvasItem> AddAsync(AutomationFixture f, EventKind kind) => f.AddEventAsync(kind, d => d with { Repository = GitHubKit.Tools.WebAddress });

    private static async Task<CanvasItemViewModel> OpenAsync(AutomationFixture f, CanvasItem item, double width, double height, string? title = null)
    {
        CanvasItemViewModel? card = null;
        await Eventually.TrueAsync(() => (card = f.Pads.Board.Items.FirstOrDefault(i => i.Id == item.Id)) is not null);
        card!.UpdateSizeFromResize(width, height, f.Clock.UtcNow);
        card.Title = title ?? card.Title;
        await HiddenDesktop.SettleAsync();
        return card;
    }

    private static async Task ChooseAsync(IEnumerable<ActionDescriptor> choices, string id)
    {
        ActionDescriptor choice = All(choices).Single(c => c.Id == id);
        choice.Command!.Execute(choice.CommandParameter);
        await HiddenDesktop.SettleAsync();

        static IEnumerable<ActionDescriptor> All(IEnumerable<ActionDescriptor> some) => some.SelectMany(c => All(c.ResolveChildren()).Prepend(c));
    }

    private static void Dispose(IEnumerable<CanvasItemViewModel> cards)
    {
        foreach (CanvasItemViewModel card in cards)
        {
            card.Dispose();
        }
    }
}
