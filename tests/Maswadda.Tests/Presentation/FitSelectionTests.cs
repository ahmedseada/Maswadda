using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>Fit Selection puts the selected cards in view; Fit Pad still takes every card.</summary>
public sealed class FitSelectionTests
{
    private const double ViewWidth = 1200;
    private const double ViewHeight = 800;
    private const double Margin = 79; // 80, less rounding

    [Fact]
    public async Task OneCard_IsCentredInView_KeepsItsSelection_AndASmallCardStopsAt125Percent()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel near = await AddAsync(h.Board, 0, 0);
        CanvasItemViewModel far = await AddAsync(h.Board, 90_000, -40_000);
        near.UpdateSizeFromResize(120, 60, DateTimeOffset.UtcNow);
        far.UpdateSizeFromResize(2000, 1500, DateTimeOffset.UtcNow);

        h.Board.SelectItem(far, additive: false);
        h.Board.FitSelectionCommand.Execute(null);
        AssertCentredInView(h.Board, far);
        Assert.True(far.IsSelected);

        h.Board.SelectItem(near, additive: false);
        h.Board.FitSelection();
        Assert.Equal(1.25, h.Board.Zoom, 6);
        AssertInView(h.Board, near);
    }

    [Fact]
    public async Task SeveralCards_AreAllInView_AndTheOthersDoNotCount()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel a = await AddAsync(h.Board, 0, 0);
        CanvasItemViewModel b = await AddAsync(h.Board, 3000, 900);
        await AddAsync(h.Board, -50_000, 50_000);
        h.Board.SelectItem(a, additive: false);
        h.Board.SelectItem(b, additive: true);

        h.Board.FitSelection();

        AssertInView(h.Board, a);
        AssertInView(h.Board, b);
        Assert.True(h.Board.Zoom > 0.25);
    }

    [Fact]
    public async Task AFoldedCard_CountsAtItsFoldedHeight()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel card = await AddAsync(h.Board, 100, 100);
        card.UpdateSizeFromResize(300, 5000, DateTimeOffset.UtcNow);
        h.Board.SelectItem(card, additive: false);
        h.Board.FitSelection();
        double unfolded = h.Board.Zoom;

        await ((IElementHost)h.Board).ToggleElementFoldAsync(card);
        h.Board.FitSelection();

        Assert.True(card.IsCollapsed);
        Assert.True(unfolded < 0.2);
        Assert.Equal(1.25, h.Board.Zoom, 6);
        AssertInView(h.Board, card);
    }

    [Fact]
    public async Task AnOpenFrame_BringsTheCardsInsideIt()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel frame = (await h.Board.CreateElementAtAsync(CanvasItemType.Frame, 0, 0, "Frame", string.Empty, enterEditMode: false))!;
        frame.UpdateBoundsFromResize(0, 0, 800, 600, DateTimeOffset.UtcNow);
        CanvasItemViewModel member = await AddAsync(h.Board, 600, 200);
        member.UpdateBoundsFromResize(500, 200, 590, 300, DateTimeOffset.UtcNow); // inside, but it sticks out on the right
        Assert.Contains(member, Assert.IsType<FrameElementViewModel>(frame).GetMembers());
        h.Board.SelectItem(frame, additive: false);

        h.Board.FitSelection();

        AssertInView(h.Board, frame);
        AssertInView(h.Board, member);
    }

    [Fact]
    public async Task ACardTooLargeEvenForTheSmallestZoom_IsStillCentred()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel card = await AddAsync(h.Board, 0, 0);
        card.UpdateSizeFromResize(20_000, 20_000, DateTimeOffset.UtcNow);
        h.Board.SelectItem(card, additive: false);
        h.Board.FitSelection();

        Assert.Equal(ViewportState.MinZoom, h.Board.Zoom, 6);
        Assert.Equal(ViewWidth / 2, h.Board.PanX + ((card.X + (card.Width / 2)) * h.Board.Zoom), 3);
    }

    [Fact]
    public async Task NothingSelected_TurnsItOff_AndFitPadStillTakesEveryCard()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel a = await AddAsync(h.Board, 0, 0);
        CanvasItemViewModel b = await AddAsync(h.Board, 2500, 0);
        int changes = 0;
        EventHandler count = (_, _) => changes++;
        h.Board.FitSelectionCommand.CanExecuteChanged += count;

        h.Board.SelectItem(a, additive: false);
        Assert.True(changes > 0);
        Assert.True(h.Board.FitSelectionCommand.CanExecute(null));
        h.Board.FitToContent(); // whatever is selected
        AssertInView(h.Board, a);
        AssertInView(h.Board, b);

        changes = 0;
        h.Board.ClearSelection();
        Assert.True(changes > 0);
        Assert.False(h.Board.FitSelectionCommand.CanExecute(null));
        (double, double, double) before = (h.Board.PanX, h.Board.PanY, h.Board.Zoom);
        h.Board.FitSelection();
        Assert.Equal(before, (h.Board.PanX, h.Board.PanY, h.Board.Zoom));
        GC.KeepAlive(count);
    }

    [Fact]
    public async Task ItIsInTheCardMenuOnce_InThePalette_AndOnAlt0()
    {
        await using PadWorkspaceHarness h = await OpenAsync();
        CanvasItemViewModel card = await AddAsync(h.Board, 0, 0);
        h.Board.SelectItem(card, additive: false);
        IReadOnlyList<ActionDescriptor> actions = card.GetActions(h.Board.CreateActionContext());

        Assert.Equal("Fit Selection", Assert.Single(CardActionLayout.GroupForContextMenu(actions.Where(a => (a.Placement & ActionPlacement.ContextMenu) != 0).ToList()),
            a => a.Id == ShortcutCatalog.FitSelection).Label);
        Assert.DoesNotContain(actions, a => a.Id == ShortcutCatalog.FitSelection && (a.Placement & ActionPlacement.Popover) != 0);
        Assert.Single(h.Main.BuildCommandActions(), a => a.Label.Contains("Fit Selection", StringComparison.Ordinal));
        Assert.Single(h.Main.BuildCommandActions(), a => a.Label.Contains("Fit Pad", StringComparison.Ordinal));

        Assert.Equal(ShortcutCatalog.FitSelection, ShortcutCatalog.Resolve(Key.D0, ModifierKeys.Alt, false, false, hasSelection: true)?.Id);
        Assert.Null(ShortcutCatalog.Resolve(Key.D0, ModifierKeys.Alt, false, false, hasSelection: false));
        Assert.Null(ShortcutCatalog.Resolve(Key.D0, ModifierKeys.Alt, isTyping: true, inCardEditor: true, hasSelection: true));
        Assert.Equal(ShortcutCatalog.Fit, ShortcutCatalog.Resolve(Key.D0, ModifierKeys.Control, false, false, hasSelection: true)?.Id);
        Assert.Same(h.Board.FitSelectionCommand, h.Main.CommandForShortcut(ShortcutCatalog.FitSelection));
    }

    private static async Task<PadWorkspaceHarness> OpenAsync()
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Fit");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        h.Board.UpdateViewportSize(ViewWidth, ViewHeight);
        return h;
    }

    private static async Task<CanvasItemViewModel> AddAsync(BoardViewModel board, double x, double y) =>
        (await board.CreateElementAtAsync(CanvasItemType.Text, x, y, "Note", "text", enterEditMode: false))!;

    /// <summary>Inside the view with the margin on every side; at the top the card popover (about 46 high, 10 above the card) fits in it.</summary>
    private static void AssertInView(BoardViewModel board, CanvasItemViewModel card)
    {
        Assert.InRange(board.PanX + (card.X * board.Zoom), Margin, ViewWidth);
        Assert.InRange(board.PanY + (card.Y * board.Zoom), Margin, ViewHeight);
        Assert.InRange(board.PanX + ((card.X + card.Width) * board.Zoom), 0, ViewWidth - Margin);
        Assert.InRange(board.PanY + ((card.Y + card.EffectiveHeight) * board.Zoom), 0, ViewHeight - Margin);
    }

    private static void AssertCentredInView(BoardViewModel board, CanvasItemViewModel card)
    {
        AssertInView(board, card);
        Assert.Equal(ViewWidth / 2, board.PanX + ((card.X + (card.Width / 2)) * board.Zoom), 3);
        Assert.Equal(ViewHeight / 2, board.PanY + ((card.Y + (card.EffectiveHeight / 2)) * board.Zoom), 3);
    }
}
