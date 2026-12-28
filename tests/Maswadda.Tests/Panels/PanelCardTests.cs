using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;

namespace Maswadda.Tests.Panels;

/// <summary>The Panel card on a pad: menus, copies, folding, undo.</summary>
public sealed class PanelCardTests : IAsyncLifetime
{
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;

    private BoardViewModel Board => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
        Board.ApplyViewport(0, 0, 1, persist: false);
        if (Board.IsGridSnapEnabled)
        {
            await Board.SetGridSnapAsync(false);
        }
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void AResizedPanel_NeverCutsItsCards_AndArrangesThemForItsNewWidth() => HiddenDesktop.Run(async () =>
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(4);
        panel.UpdateBoundsFromResize(panel.X, panel.Y, 100, 60, DateTimeOffset.UtcNow);
        await Board.SaveResizedItemAsync(panel);
        Assert.All(cards, c => Assert.True(c.X + c.Width <= panel.X + panel.Width && c.Y + c.Height <= panel.Y + panel.Height));

        await ArrangeAsync(panel, PanelArrange.Grid);
        panel.UpdateBoundsFromResize(panel.X, panel.Y, 1000, 300, DateTimeOffset.UtcNow);
        await Board.SaveResizedItemAsync(panel);
        Assert.Single(cards.Select(c => c.Y).Distinct());
        panel.UpdateBoundsFromResize(panel.X, panel.Y, 230, 300, DateTimeOffset.UtcNow);
        await Board.SaveResizedItemAsync(panel);
        Assert.Single(cards.Select(c => c.X).Distinct());
        Assert.True(await Board.UndoAsync());
        Assert.Single(cards.Select(c => c.Y).Distinct());
    });

    // ---------------------------------------------------------------- the menu

    [Fact]
    public async Task PutInPanel_MakesOneAroundTheCards_AndOutOfPanel_PutsThemBesideIt()
    {
        CanvasItemViewModel a = await CardAsync("A", 100, 100, 180, 80), b = await CardAsync("B", 400, 260, 180, 80), c = await CardAsync("C", 1200, 100, 180, 80);
        Select(a, b);
        Assert.Contains(Menu(a), x => x is { Id: "panel.put", IsEnabled: true });
        Assert.DoesNotContain(Menu(a), x => x.Id == "panel.out");
        Assert.Contains(CardActionLayout.GroupForContextMenu(Menu(a)), x => x.Id == "panel.put"); // not in a submenu
        await RunAsync(Board.PutInPanelCommand);
        PanelElementViewModel panel = Assert.Single(Board.Items.OfType<PanelElementViewModel>());
        Assert.Equal(new CanvasRect(84, 48, 512, 308), panel.Model.Bounds);
        Assert.Equal([a, b], panel.Cards);
        Assert.Equal((100, 400, "Panel"), (a.X, b.X, panel.Title));
        Assert.Equal([panel], Board.GetSelectedItems());

        Select(panel, c);
        ActionDescriptor put = Menu(c).Single(x => x.Id == "panel.put");
        Assert.Equal((false, PanelRules.NotInPanel), (put.IsEnabled, put.ToolTip));
        await RunAsync(Board.PutInPanelCommand);
        Assert.Null(c.Panel);

        Select(b);
        await RunAsync(Board.OutOfPanelCommand);
        Assert.Equal((null, panel.X + panel.Width + 40), (b.Panel, b.X));
        Assert.True(await Board.UndoAsync());
        Assert.Equal((panel, 400), (b.Panel, b.X));
        Assert.True(await Board.UndoAsync()); // the panel goes, the cards stay
        Assert.Equal([a, b, c], Board.Items);
        Assert.All(Board.Items, i => Assert.Null(i.Panel));
    }

    [Fact]
    public async Task Deleting_LeavesTheCards_OrTakesThemWhenAskedFor_AndUndoBringsAllBack()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(3);
        await Board.ConnectCardsAsync(cards[0], cards[1]);
        await FoldAsync(panel);
        Assert.False(panel.CanClear);
        Assert.DoesNotContain(Menu(panel), a => a.Id == "card.clear");
        CanvasRect[] places = [.. cards.Select(c => c.Model.Bounds)];
        Select(panel);
        await RunAsync(Board.DeleteSelectedCommand);
        Assert.Equal(cards, Board.Items);
        Assert.All(cards, c => Assert.Equal((null, false), (c.Panel, c.IsHiddenInPanel)));
        Assert.Equal(places, cards.Select(c => c.Model.Bounds));
        Assert.True(await Board.UndoAsync());
        panel = Board.Items.OfType<PanelElementViewModel>().Single();
        Assert.Equal((3, true), (panel.Cards.Count, panel.IsCollapsed));
        Assert.Single(Board.Connections);

        int asked = _dialogs.Asked.Count;
        await RunAsync(panel.DeleteWithCardsCommand);
        Assert.Contains("“Backend” and the 3 cards in it", _dialogs.Asked[asked].ToString(), StringComparison.Ordinal);
        Assert.Empty(Board.Items);
        Assert.Empty(await _h.Items.GetByBoardIdAsync(_pad.Id));
        Assert.True(await Board.UndoAsync());
        Assert.Equal((4, 1), (Board.Items.Count, Board.Connections.Count));
        Assert.Equal(3, Board.Items.OfType<PanelElementViewModel>().Single().Cards.Count);
    }

    [Fact]
    public async Task ADeletedMember_LeavesTheCount_AndUndoPutsItBack()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(2);
        await ArrangeAsync(panel, PanelArrange.Columns);
        Select(cards[0]);
        await RunAsync(Board.DeleteSelectedCommand);
        Assert.Equal("1 card", panel.CountText);
        Assert.True(await Board.UndoAsync());
        Assert.Equal("2 cards", panel.CountText);
    }

    [Fact]
    public async Task CopiesTakeTheCardsAndLinesAlong()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(3);
        await Board.ConnectCardsAsync(cards[0], cards[1]);
        CanvasItemViewModel secret = await CardAsync("Token", panel.X + 20, panel.Y + 60, 100, 60, CanvasItemType.Secret);
        Assert.Same(panel, secret.Panel);

        Select(panel);
        await RunAsync(Board.DuplicateSelectedCommand);
        PanelElementViewModel copy = Board.Items.OfType<PanelElementViewModel>().Single(p => p != panel);
        Assert.Equal((3, 4, 2), (copy.Cards.Count, panel.Cards.Count, Board.Connections.Count)); // a secret is moved, never copied
        Assert.Equal([copy], Board.GetSelectedItems());
        Assert.True(await Board.UndoAsync());
        Assert.Equal((5, 1), (Board.Items.Count, Board.Connections.Count));

        // Ctrl+C and Ctrl+V.
        Select(panel);
        Board.CopyPlainCommand.Execute(null);
        Assert.StartsWith("Backend", _h.Clipboard.LastSetText!, StringComparison.Ordinal);
        await Board.PasteAtAsync(2000, 1000);
        copy = Board.Items.OfType<PanelElementViewModel>().Single(p => p != panel);
        Assert.Equal((2000, 3), (copy.X, copy.Cards.Count));
        Assert.True(await Board.UndoAsync());

        // Another pad, copied and moved. A card without its panel is loose there.
        Board target = await _h.CreatePadAsync("Target");
        Select(panel);
        await ((AsyncRelayCommand<object>)Board.CopySelectedToPadCommand).ExecuteAsync(target.Id);
        IReadOnlyList<CanvasItem> there = await _h.Items.GetByBoardIdAsync(target.Id);
        CanvasItem box = there.Single(i => i.ItemType == CanvasItemType.Panel);
        Assert.Equal((3, 4), (PanelRules.CardsIn(there, box.Id).Count, there.Count));
        Assert.Single(await _h.Connections.GetByBoardIdAsync(target.Id));
        Assert.True(await Board.UndoAsync());
        Assert.Empty(await _h.Items.GetByBoardIdAsync(target.Id));

        Select(panel);
        await ((AsyncRelayCommand<object>)Board.MoveSelectedToPadCommand).ExecuteAsync(target.Id);
        Assert.Empty(Board.Items);
        Assert.Equal(5, (await _h.Items.GetByBoardIdAsync(target.Id)).Count); // the secret too
        Assert.True(await Board.UndoAsync());
        Assert.Equal((5, 4), (Board.Items.Count, Board.Items.OfType<PanelElementViewModel>().Single().Cards.Count));

        CanvasItemViewModel one = Board.Items.First(i => i.Title == "Card 1");
        Select(one);
        await ((AsyncRelayCommand<object>)Board.CopySelectedToPadCommand).ExecuteAsync(target.Id);
        Assert.Null(PanelRules.PanelOf(Assert.Single(await _h.Items.GetByBoardIdAsync(target.Id))));
    }

    [Fact]
    public async Task Arranging_IsOneStep_KeepsTheOrder_AndStartsOnTheRightForArabic()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(4);
        CanvasRect[] free = [.. cards.Select(c => c.Model.Bounds)];
        ActionDescriptor arrange = Menu(panel).Single(a => a.Id == "panel.arrange");
        Assert.Equal(["Free", "Columns", "Grid"], arrange.ResolveChildren().Select(c => c.Label));
        Assert.True(arrange.ResolveChildren()[0].IsChecked);
        await ArrangeAsync(panel, PanelArrange.Grid);
        Assert.Equal(cards, panel.Cards);
        Assert.Equal((panel.X + 16, panel.Y + 52), (cards[0].X, cards[0].Y));
        Assert.True(await Board.UndoAsync());
        Assert.Equal((PanelArrange.Free, free[1]), (panel.Arrange, cards[1].Model.Bounds));

        PanelElementViewModel arabic = await PanelAsync("الخادم", 100, 1000, 500, 300);
        CanvasItemViewModel first = await CardAsync("أول", 120, 1080, 180, 80), second = await CardAsync("ثان", 120, 1200, 180, 80);
        Assert.True(arabic.IsRtl);
        await ArrangeAsync(arabic, PanelArrange.Grid);
        Assert.Equal((arabic.X + arabic.Width - 16 - 180, true), (first.X, second.X < first.X));
    }

    // ---------------------------------------------------------------- folded

    [Fact]
    public async Task ACardInAFoldedPanel_IsNotSelectedByAll_AndAJumpOpensThePanel()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(3);
        await FoldAsync(panel);
        Board.SelectAll();
        Assert.Equal([panel], Board.GetSelectedItems());
        Board.SelectItemsInMarquee(new CanvasRect(-1000, -1000, 5000, 5000), additive: false);
        Assert.Equal([panel], Board.GetSelectedItems());
        Assert.Same(panel, Board.CardAt(panel.X + 5, panel.Y + 5));
        Assert.Null(Board.CardAt(cards[2].X + 5, cards[2].Y + 40));
        Assert.True(Board.FreeSpot(panel.X, panel.Y, 100, 100).Y >= panel.Y + panel.Height); // its place stays free

        Board.CenterOnItem(cards[2].Id);
        Assert.False(panel.IsCollapsed);
        Assert.Equal([cards[2]], Board.GetSelectedItems());
        await Task.Delay(200);
        Assert.False((await _h.Items.GetByIdAsync(panel.Id))!.IsCollapsed);
        Assert.Equal("Unfold “Backend”", _h.History.UndoDescription);
        Assert.True(await Board.UndoAsync());
        Assert.Equal((true, panel), (panel.IsCollapsed, Board.PrimarySelectedItem));
    }

    [Fact]
    public async Task TheLasso_MeansTheCards_OrThePanelWhenAllOfItIsInTheBox()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(2);
        Board.SelectItemsInMarquee(new CanvasRect(cards[0].X - 5, cards[0].Y - 5, 20, 20), additive: false);
        Assert.Equal([cards[0]], Board.GetSelectedItems());
        Board.SelectItemsInMarquee(new CanvasRect(panel.X - 10, panel.Y - 10, 60, 30), additive: false);
        Assert.Equal([panel], Board.GetSelectedItems());
        Board.SelectItemsInMarquee(new CanvasRect(panel.X - 10, panel.Y - 10, panel.Width + 20, panel.Height + 20), additive: false);
        Assert.Equal(3, Board.GetSelectedItems().Count);
    }

    [Fact]
    public async Task ItsText_NamesItsCards_AndNoPrivateOne()
    {
        (PanelElementViewModel panel, _) = await FilledAsync(2);
        await CardAsync("The bank PIN", panel.X + 20, panel.Y + 60, 100, 60, CanvasItemType.Secret);
        Assert.Equal("Card 1\nCard 2", panel.ToPlainText());
        Assert.Equal("Backend", panel.SearchText);
        Assert.Contains("Card 2", panel.AiContextText!, StringComparison.Ordinal);
        Assert.DoesNotContain("PIN", panel.AiContextText! + panel.ToMarkdown(), StringComparison.Ordinal);
        Select(panel);
        string copied = Board.BuildCopyText(CardCopyFormat.Markdown);
        Assert.Contains("text of 2", copied, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APadIsReadAgain_WithItsPanels()
    {
        (PanelElementViewModel panel, _) = await FilledAsync(3);
        await FoldAsync(panel);
        await _h.Main.ShowPadAsync(_other.Id);
        Assert.Empty(Board.Items);
        await _h.Main.ShowPadAsync(_pad.Id);
        panel = Board.Items.OfType<PanelElementViewModel>().Single();
        Assert.Equal((3, true), (panel.Cards.Count, panel.Cards.All(c => c.IsHiddenInPanel)));
    }

    // ---------------------------------------------------------------- helpers

    private async Task<PanelElementViewModel> PanelAsync(string title, double x, double y, double width, double height) =>
        (PanelElementViewModel)(await Board.CreateElementAtAsync(CanvasItemType.Panel, x, y, title: title, size: new Size(width, height), enterEditMode: false))!;

    private async Task<CanvasItemViewModel> CardAsync(string title, double x, double y, double width, double height, CanvasItemType type = CanvasItemType.Text, string? text = null) =>
        (await Board.CreateElementAtAsync(type, x, y, title: title, textContent: text ?? (type == CanvasItemType.Text ? $"text of {title.Split(' ')[^1]}" : null), size: new Size(width, height), enterEditMode: false))!;

    private async Task<(PanelElementViewModel, CanvasItemViewModel[])> FilledAsync(int count)
    {
        PanelElementViewModel panel = await PanelAsync("Backend", 60, 50, 520, 420);
        var cards = new CanvasItemViewModel[count];
        for (int i = 0; i < count; i++)
        {
            cards[i] = await CardAsync($"Card {i + 1}", 80 + (i * 25), 115 + (i * 85), 180, 80);
        }

        Assert.Equal(cards, panel.Cards);
        return (panel, cards);
    }

    private void Select(params CanvasItemViewModel[] cards)
    {
        Board.ClearSelection();
        Array.ForEach(cards, c => Board.SelectItem(c, additive: true));
    }

    private Point Screen(double x, double y) => new((x * Board.Zoom) + Board.PanX, (y * Board.Zoom) + Board.PanY);

    private IReadOnlyList<ActionDescriptor> Menu(CanvasItemViewModel card) => card.GetActions(Board.CreateActionContext(), ActionPlacement.ContextMenu);

    private Task FoldAsync(CanvasItemViewModel card) => ((IElementHost)Board).ToggleElementFoldAsync(card);

    private static Task ArrangeAsync(PanelElementViewModel panel, PanelArrange arrange) => ((AsyncRelayCommand<object>)panel.ArrangeCommand).ExecuteAsync(arrange);

    private static Task RunAsync(ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync(null);
}
