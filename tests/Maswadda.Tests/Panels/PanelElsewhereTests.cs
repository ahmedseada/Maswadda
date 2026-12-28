using System.Text.Json.Nodes;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.AppWindows;
using Maswadda.App.AppWindows.Export;
using Maswadda.App.Elements;
using Maswadda.App.Sharing;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Application.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Mcp;
using Maswadda.Tests.Sharing;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Panels;

/// <summary>Panels where a pad is read or changed by something else: guests, exports, the voice, agents and the pad's commands.</summary>
public sealed class PanelElsewhereTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- guests

    [Fact]
    public void AGuestWhoOnlyLooks_SeesThePanel_AndLearnsNothingOfAPrivateCardInIt() => ElementScreen.OnUi(async () =>
    {
        CanvasItem panel = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => panel = await FillAsync(f));
        owner.Share.AskFirst = false;
        await using SharedPadViewModel view = View(owner);
        view.Start();
        await ShareFixture.Until(() => view.Board.Items.Count == 5, "the pad did not come");
        var shown = (PanelElementViewModel)view.Board.Items.Single(i => i.ItemType == CanvasItemType.Panel);
        Assert.Equal(("Backend", "2 cards", "One\nTwo"), (shown.Title, shown.CountText, shown.ToPlainText()));
        Assert.DoesNotContain("PIN", owner.Transport.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("hush", owner.Transport.AllText, StringComparison.Ordinal);

        // The owner folds it: the guest's cards go with it, the placeholder too.
        CanvasItem now = (await owner.Items.GetByIdAsync(panel.Id))!;
        now.SetCollapsed(true, owner.Clock.UtcNow);
        await owner.Items.SaveAsync(now);
        await ShareFixture.Until(() => shown.IsCollapsed, "it did not fold");
        Assert.Equal((3, "2 cards"), (view.Board.Items.Count(i => i.IsHiddenInPanel), shown.CountText));
    });

    [Fact]
    public void AGuestWithControl_MovesFoldsAndFillsAPanel_AndTheOwnerGetsAllOfIt() => ElementScreen.OnUi(async () =>
    {
        CanvasItem panel = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => panel = await FillAsync(f));
        await using SharedPadViewModel view = View(owner);
        owner.Share.AskFirst = false;
        owner.Share.NewPeopleGet = ShareRight.Control;
        view.Start();
        await ShareFixture.Until(() => view.MayEdit && view.Board.Items.Count == 5, "the guest did not get control");
        BoardViewModel board = view.Board;
        var shown = (PanelElementViewModel)board.Items.Single(i => i.ItemType == CanvasItemType.Panel);
        CanvasItemViewModel loose = board.Items.Single(i => i.Title == "Loose");

        // In, by the mouse.
        (double x, double y) = (loose.X, loose.Y);
        loose.UpdatePositionFromDrag(300, 260, Now);
        await board.DropCardsAsync([(loose, x, y)], 310, 280);
        await SavedAsync(view);
        Assert.Equal((shown, "3 cards"), (loose.Panel, shown.CountText));
        Assert.Equal(panel.Id, PanelRules.PanelOf((await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Single(i => i.Title == "Loose")));

        // The panel moves: what the guest cannot see moves along at the owner's, with its content.
        shown.UpdatePositionFromDrag(1000, 100, Now);
        await board.SaveMovedItemsAsync([shown]);
        await SavedAsync(view);
        IReadOnlyList<CanvasItem> stored = await owner.Items.GetByBoardIdAsync(owner.Pad.Id);
        CanvasItem secret = stored.Single(i => i.ItemType == CanvasItemType.Secret);
        Assert.Equal((1020, 260, "hush", "The PIN"), (secret.Bounds.X, secret.Bounds.Y, secret.TextContent, secret.Title));
        Assert.Equal(4, PanelRules.CardsIn(stored, panel.Id).Count);
        Assert.Empty(view.NotSaved);

        // It is offered the panel's own choices, and not the one that would delete what it cannot see.
        List<string> offered = [.. shown.GetActions(board.CreateActionContext()).SelectMany(a => a.HasChildren ? a.ResolveChildren() : [a]).Select(a => a.Id)];
        Assert.Contains("panel.arrange.grid", offered);
        Assert.DoesNotContain("panel.deleteWithCards", offered);

        board.SelectItem(shown, additive: false);
        await ((AsyncRelayCommand)board.DeleteSelectedCommand).ExecuteAsync(null);
        await SavedAsync(view);
        Assert.Equal(4, (await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Count);
        Assert.True(await board.UndoAsync());
        await SavedAsync(view);
        Assert.Equal(4, PanelRules.CardsIn(await owner.Items.GetByBoardIdAsync(owner.Pad.Id), panel.Id).Count);
    });

    [Fact]
    public async Task AGuestCannotInventAPanel_OrPutOneInAnother()
    {
        CanvasItem panel = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            panel = await FillAsync(f);
            await f.AddAsync("Second", CanvasItemType.Panel, "{}");
        });
        Visitor sara = await owner.EnterWithControlAsync();
        await ShareFixture.Until(() => sara.Cards.Count == 6, "cards are missing");
        SharedCard loose = sara.Cards.Values.Single(c => c.Title == "Loose"), second = sara.Cards.Values.Single(c => c.Title == "Second");
        await sara.EditAsync([loose with { In = Guid.NewGuid() }, second with { In = panel.Id }]);
        Assert.Null(PanelRules.PanelOf((await owner.Items.GetByIdAsync(loose.Id))!));
        Assert.Null(PanelRules.PanelOf((await owner.Items.GetByIdAsync(second.Id))!.Metadata));
    }

    // ---------------------------------------------------------------- texts, the voice, agents

    [Fact]
    public void AMarkdownPad_HasTheCardsUnderTheirPanel_AndNoPrivateOne()
    {
        Board pad = Board.Create("Plan", null, Now);
        CanvasItem panel = Card(pad, CanvasItemType.Panel, "Backend", "{}", 0, 0, 600, 400);
        CanvasItem beside = Card(pad, CanvasItemType.Text, "Beside", "next to it", 700, 60);
        CanvasItem one = Card(pad, CanvasItemType.Text, "One", "first", 20, 60, panel: panel), two = Card(pad, CanvasItemType.Text, "Two", "second", 20, 300, panel: panel);
        CanvasItem pin = Card(pad, CanvasItemType.Secret, "The PIN", "hush", 300, 60, panel: panel);
        var snapshot = new BoardSnapshot(pad, [beside, pin, two, one, panel], []);
        Assert.Equal([(panel.Id, 0), (one.Id, 1), (two.Id, 1), (beside.Id, 0)], BoardMarkdownExporter.Order(snapshot).Where(o => o.Card.Id != pin.Id).Select(o => (o.Card.Id, o.Depth)));
        string markdown = BoardMarkdownExporter.ToMarkdown(snapshot);
        Assert.DoesNotContain("hush", markdown, StringComparison.Ordinal);
        Assert.True(markdown.IndexOf("Backend", StringComparison.Ordinal) < markdown.IndexOf("first", StringComparison.Ordinal));

        TourPlan tour = TourPlanner.Build([.. snapshot.Items.Select(CardContent.From).Select(c => c.Id == panel.Id ? c with { PlainText = "One\nTwo" } : c)]);
        Assert.Equal([panel.Id, one.Id, two.Id, beside.Id], tour.Stops.Select(s => s.ItemId));
        Assert.Contains("two cards", tour.Stops[0].SpokenText, StringComparison.Ordinal);
        Assert.Contains("بطاقات", CardSpeechText.Build(CardContent.From(Card(pad, CanvasItemType.Panel, "الخادم", "{}", 0, 0)) with { PlainText = "واحد\nاثنان\nثلاثة" })!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAgent_IsToldWhichPanelACardIsIn_AndMovesThePanelWithItsCards()
    {
        var context = new McpTestContext();
        Board pad = await context.AddBoardAsync();
        CanvasItem panel = await SaveAsync(Card(pad, CanvasItemType.Panel, "Backend", "{}", 0, 0, 600, 400));
        CanvasItem one = await SaveAsync(Card(pad, CanvasItemType.Text, "One", "first", 20, 60, panel: panel));
        CanvasItem pin = await SaveAsync(Card(pad, CanvasItemType.Secret, "The PIN", "hush", 300, 60, panel: panel));
        McpToolResult read = await new Maswadda.Application.Mcp.Tools.BoardTreeTool(context.Services, context.Boards).InvokeAsync(McpTestContext.Args(new { board_id = pad.Id }), McpCallContext.External);
        Assert.False(read.IsError, read.Content);
        Assert.Contains(panel.Id.ToString(), read.Content.Split("\"One\"")[1], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hush", read.Content, StringComparison.Ordinal);

        await context.Boards.UpsertCardAsync(pad.Id, new CardUpsertRequest { CardId = panel.Id, X = 1000, Y = 0 });
        Assert.Equal((1020, 1300), ((await context.Items.GetByIdAsync(one.Id))!.Bounds.X, (await context.Items.GetByIdAsync(pin.Id))!.Bounds.X));
        (CanvasItem made, _) = await context.Boards.UpsertCardAsync(pad.Id, new CardUpsertRequest { Type = CanvasItemType.Text, Title = "New", Text = "x", X = 1050, Y = 250 });
        Assert.Equal(panel.Id, PanelRules.PanelOf((await context.Items.GetByIdAsync(made.Id))!));

        async Task<CanvasItem> SaveAsync(CanvasItem card)
        {
            await context.Items.SaveAsync(card);
            return card;
        }
    }

    [Fact]
    public void ArrangingAPad_ByWords_LeavesTheCardsOfAPanelInIt()
    {
        Guid panel = Guid.NewGuid();
        BoardCommandItemState box = State("Backend", CanvasItemType.Panel, 0, 0) with { Id = panel }, inside = State("In", CanvasItemType.Text, 20, 60) with { PanelId = panel }, a = State("A", CanvasItemType.Text, 900, 40), b = State("B", CanvasItemType.Text, 700, 400);
        Assert.DoesNotContain(inside.Id.ToString(), System.Text.Json.JsonSerializer.Serialize(Arrange(box, inside, a, b)), StringComparison.Ordinal);

        // Cards of two panels and no loose one: there is nothing to put in a row, and it says why.
        BoardCommandStepPreview apart = Assert.Single(Arrange(inside, a with { PanelId = Guid.NewGuid() }));
        Assert.Empty(apart.Operations);
        Assert.Contains("different panels", apart.Problem, StringComparison.Ordinal);

        // Cards of one panel are what is meant.
        Assert.NotEmpty(Assert.Single(Arrange(inside, a with { PanelId = panel })).Operations);

        static IReadOnlyList<BoardCommandStepPreview> Arrange(params BoardCommandItemState[] cards)
        {
            BoardCommandValidation steps = BoardCommandValidator.ValidateJson("""{"steps":[{"action":"card.arrange","target":{"scope":"all"},"args":{"layout":"row"}}]}""");
            Assert.True(steps.IsValid, string.Join("; ", steps.Errors));
            return BoardCommandPreviewBuilder.Build(new BoardCommandPlan("arrange", steps.Steps), new BoardCommandBoardState(Guid.NewGuid(), "Pad", cards, [], [], [], 0, 0)).Steps;
        }

        static BoardCommandItemState State(string title, CanvasItemType type, double x, double y) =>
            new(Guid.NewGuid(), type, title, null, x, y, 200, 120, 120, false, false, false, false, null, null, null, null);
    }

    // ---------------------------------------------------------------- an app of its own

    [Fact]
    public async Task AnExportedPanel_BringsItsCards_AndLeavesPrivateOnes()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        CanvasItem panel = Card(pad, CanvasItemType.Panel, "Backend", "{\"arrange\":\"columns\"}", 0, 0, 600, 400);
        CanvasItem one = Card(pad, CanvasItemType.Text, "One", "first", 20, 60, panel: panel);
        await h.Items.SaveBatchAsync([panel, one, Card(pad, CanvasItemType.Secret, "The PIN", "hush", 300, 60, panel: panel), Card(pad, CanvasItemType.Text, "Beside", "x", 700, 0)]);
        AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(h.Services, h.Workspace, (IDateTimeProvider)h.Clock, (Func<ProgramFiles>)(() => new ProgramFiles([], [], NeedsDotNet: false)), (Func<string, string?>)(_ => null));
        ExportedPad made = (await exporter.PlanAsync(AppTarget.Card(panel.Id))).Pad;
        Assert.Equal(["Backend", "One"], made.Cards.Select(c => c.Title).Order());
        Assert.Equal(made.Cards.Single(c => c.ItemType == CanvasItemType.Panel).Id, PanelRules.PanelOf(made.Cards.Single(c => c.Title == "One")));
        Assert.Single(made.LeftOut);

        ExportedPad alone = (await exporter.PlanAsync(AppTarget.Card(one.Id))).Pad; // a card without its panel is loose
        Assert.Null(PanelRules.PanelOf(Assert.Single(alone.Cards)));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A panel with two notes and a private card, and a loose note.</summary>
    private static async Task<CanvasItem> FillAsync(ShareFixture f)
    {
        CanvasItem panel = Card(f.Pad, CanvasItemType.Panel, "Backend", "{}", 0, 0, 600, 500);
        await f.Items.SaveBatchAsync(
        [
            panel, Card(f.Pad, CanvasItemType.Text, "One", "first", 20, 60, panel: panel), Card(f.Pad, CanvasItemType.Text, "Two", "second", 300, 60, panel: panel),
            Card(f.Pad, CanvasItemType.Secret, "The PIN", "hush", 20, 160, panel: panel), Card(f.Pad, CanvasItemType.Text, "Loose", "alone", 800, 0)
        ]);
        return panel;
    }

    private static CanvasItem Card(Board pad, CanvasItemType type, string title, string? text, double x, double y, double width = 200, double height = 80, CanvasItem? panel = null)
    {
        CanvasItem card = CanvasItem.Create(pad.Id, type, title, CanvasRect.Create(x, y, width, height), StorageMode.Inline, Now, text);
        PanelRules.Put(card, panel?.Id, Now);
        return card;
    }

    private static SharedPadViewModel View(ShareFixture owner) => new(
        new PadVisit(new TcpShareTransport(), owner.Share.Link, "Sara", NullLogger.Instance, ShareFixture.Quick), new SharedPadViewTests.DispatcherBus(), new InMemorySettingsService(),
        new FakeDateTimeProvider(), Path.Combine(owner.Root, "Guest"));

    private static async Task SavedAsync(SharedPadViewModel view)
    {
        await Task.Delay(30);
        await ShareFixture.Until(() => view.UnsavedText is null, "it was not saved");
        await Task.Delay(30);
    }
}
