using Maswadda.App.Actions;
using Maswadda.App.RelatedCards;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

public sealed class RelatedCardsViewModelTests
{
    [Fact]
    public async Task ThePreview_ComparesOnlyWhileTheListIsOpen_AndDropsTheWorkOfTheCardBefore()
    {
        var port = new FakeRelatedCards();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(relatedCards: port);
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        CanvasItemViewModel first = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "First", "One"))!;
        CanvasItemViewModel second = (await h.Board.CreateTextNoteWithContentAsync(400, 0, "Second", "Two"))!;
        RelatedCardsViewModel related = h.Main.Preview.Related!;

        h.Board.SelectByIds([first.Id]);
        h.Main.Preview.Open(first);
        Assert.Empty(port.Asked);

        related.IsExpanded = true;
        Assert.Contains("Comparing", related.Message);
        h.Main.Preview.Open(second);

        Assert.Equal([first.Id, second.Id], port.Asked.Select(a => a.ItemId));
        Assert.True(port.Asked[0].Ct.IsCancellationRequested);
        Assert.False(port.Asked[1].Ct.IsCancellationRequested);

        h.Main.Preview.Close();
        Assert.True(port.Asked[1].Ct.IsCancellationRequested);
        Assert.Null(related.Message);
    }

    [Fact]
    public async Task ARelatedCard_ShowsItsPad_AndOpensInANewTab()
    {
        var port = new FakeRelatedCards();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(relatedCards: port);
        Board far = await h.CreatePadAsync("Travel");
        CanvasItem target = CanvasItem.Create(far.Id, CanvasItemType.Text, "رحلة", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: "حجز القطار");
        await h.Items.SaveAsync(target);
        Board near = await h.CreatePadAsync("Here");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(near.Id);
        int tabs = h.Main.OpenPads.Count;
        CanvasItemViewModel card = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Trip", "Book the train"))!;
        h.Main.Preview.Open(card);
        h.Main.Preview.Related!.IsExpanded = true;
        port.Answer(new RelatedCardsResult([new RelatedCard(far.Id, target.Id, CanvasItemType.Text, "رحلة", "حجز القطار", 0.8)], RelatedCardsState.Compared, null));

        RelatedCardRow row = Assert.Single(h.Main.Preview.Related.Cards);
        Assert.Equal("Travel", row.PadName);
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, row.Direction);
        Assert.Null(h.Main.Preview.Related.Message);

        await ((AsyncRelayCommand)row.OpenCommand).ExecuteAsync();

        Assert.False(h.Main.Preview.IsOpen);
        Assert.Equal(far.Id, h.Board.ActiveBoard!.Id);
        Assert.Equal(target.Id, h.Board.PrimarySelectedItem!.Id);
        Assert.Equal(tabs + 1, h.Main.OpenPads.Count);
    }

    [Theory]
    [InlineData(RelatedCardsState.Compared, null, "close enough")]
    [InlineData(RelatedCardsState.NothingToCompare, null, "no text")]
    [InlineData(RelatedCardsState.Unavailable, "Related cards is turned off.", "turned off")]
    public async Task WithoutRelatedCards_TheListSaysWhy(RelatedCardsState state, string? message, string expected)
    {
        var port = new FakeRelatedCards();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(relatedCards: port);
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        CanvasItemViewModel card = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Card", "Text"))!;
        h.Main.Preview.Related!.IsExpanded = true;
        h.Main.Preview.Open(card);

        port.Answer(new RelatedCardsResult([], state, message));

        Assert.Contains(expected, h.Main.Preview.Related.Message);
    }

    [Fact]
    public async Task TheCardsIdrakAction_OpensThePreviewWithTheList_AndASecretCardHasNone()
    {
        var port = new FakeRelatedCards();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(relatedCards: port);
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        CanvasItemViewModel card = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Card", "Text"))!;
        var actions = new ActionList();
        h.Main.Preview.Related!.ContributeCardActions(card, actions, null!);

        ActionDescriptor action = Assert.Single(actions.Build());
        Assert.True(action.RequiresAi);
        Assert.False(action.Placement.HasFlag(ActionPlacement.ContextMenu));
        action.Command!.Execute(null);

        Assert.True(h.Main.Preview.IsOpen);
        Assert.Equal(card.Id, Assert.Single(port.Asked).ItemId);

        CanvasItemViewModel secret = (await h.Board.CreateElementAtAsync(CanvasItemType.Secret, 500, 0))!;
        var none = new ActionList();
        h.Main.Preview.Related.ContributeCardActions(secret, none, null!);
        Assert.Empty(none.Build());
        h.Main.Preview.Open(secret);
        Assert.Contains("Secret", h.Main.Preview.Related.Message);
        Assert.Single(port.Asked);
    }
}

/// <summary>A port that records what it is asked and answers when told.</summary>
internal sealed class FakeRelatedCards : IRelatedCardsPort
{
    private TaskCompletionSource<RelatedCardsResult>? _waiting;

    public List<(Guid ItemId, CancellationToken Ct)> Asked { get; } = [];

    public RelatedPairsResult Pairs { get; set; } = new([], RelatedCardsState.Compared, null);

    public void Answer(RelatedCardsResult result) => _waiting!.SetResult(result);

    public Task<RelatedCardsResult> FindForCardAsync(Guid itemId, int top = 5, Guid? boardId = null, CancellationToken ct = default)
    {
        Asked.Add((itemId, ct));
        var waiting = new TaskCompletionSource<RelatedCardsResult>();
        ct.Register(() => waiting.TrySetCanceled(ct));
        _waiting = waiting;
        return waiting.Task;
    }

    public Task<RelatedCardsResult> FindForTextAsync(string text, int top = 5, Guid? boardId = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<RelatedPairsResult> FindPairsAsync(Guid boardId, int top = 20, CancellationToken ct = default) => Task.FromResult(Pairs);
}
