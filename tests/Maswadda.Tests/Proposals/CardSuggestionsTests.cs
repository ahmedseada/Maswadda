using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.App.Actions;
using Maswadda.App.Conversion;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Proposals;

/// <summary>"Suggest the right cards…" (W8): what a note does not say is left out, and nothing is added before the user accepts.</summary>
[Trait("Category", "Ai")]
public sealed class CardSuggestionsTests
{
    private const string Note = "Call Sara on Sunday at 5, 0100 123 4567. Paint costs 20 and brushes 8. Train A is cheaper but slower than bus B.";

    [Fact]
    public async Task EachCardType_IsRead_AndWhatIsNotInTheNoteIsLeftOut()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat(["""
            ```json
            {"cards":[
              {"card":"reminder","text":"Call Sara","when":"Sunday at 5"},
              {"card":"contact","name":"Sara","phone":"01001234567","email":"sara@example.com"},
              {"card":"contact","name":"Lina","phone":"0555 123 456"},
              {"card":"checklist","title":"Buy","items":["Paint","Brushes","Lamp"]},
              {"card":"table","title":"Prices","rows":[["Item","Price"],["Paint",20],["Brushes","9"],["Lamp","30"]]},
              {"card":"decision","title":"Train or bus","options":["Train","Bus","Plane"],"criteria":["Price","Speed"]},
              {"card":"diagram","title":"Sara"},
            ```
            """]);

        AiResult<IReadOnlyList<CardSuggestion>> result = await new Scripted(ai.Context, chat).SuggestAsync(Note);

        Assert.True(result.IsSuccess, result.Message);
        IReadOnlyList<CardSuggestion> cards = result.Value!;
        Assert.Equal([SuggestedCardKind.Reminder, SuggestedCardKind.Contact, SuggestedCardKind.Checklist, SuggestedCardKind.Table, SuggestedCardKind.Decision], cards.Select(c => c.Kind));
        Assert.Equal("Sunday at 5", cards[0].When);
        Assert.Equal(("Sara", "01001234567", null), (cards[1].Title, cards[1].Phone, cards[1].Email));
        Assert.Equal(["Paint", "Brushes"], cards[2].Items);
        Assert.Equal([["Item", "Price"], ["Paint", "20"], ["Brushes", ""]], cards[3].Rows);
        Assert.Equal(["Train", "Bus"], cards[4].Items);
        Assert.Equal(["Price", "Speed"], cards[4].Criteria);
    }

    [Theory]
    [InlineData("""{"cards":[]}""")]
    [InlineData("""{"cards":[{"card":"reminder","text":"Phone Lina","when":"Monday at 4"},{"card":"contact","name":"Sara"},{"card":"reminder","text":"Brushes","when":""}]}""")]
    [InlineData("A reminder would be good.")]
    public async Task WithoutAUsableCard_ItSaysSo(string answer)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([answer]);

        AiResult<IReadOnlyList<CardSuggestion>> result = await new Scripted(ai.Context, chat).SuggestAsync(Note);

        Assert.Contains("found nothing in this note", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAModel_OrCancelled_ThereAreNoCards()
    {
        await using ProposalAi none = await ProposalAi.CreateAsync(withModel: false);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await none.Get<ICardSuggestionsPort>().SuggestAsync(Note)).Status);

        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var cancel = new CancellationTokenSource();
        using var chat = new ScriptedChat([], onAsk: () =>
        {
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        });
        AiResult<IReadOnlyList<CardSuggestion>> result = await new Scripted(ai.Context, chat).SuggestAsync(Note, null, cancel.Token);
        Assert.Contains("cancelled", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TickedCards_AreAddedBesideTheNote_WhichStays_InOneUndoStep()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        harness.Clock.UtcNow = new DateTimeOffset(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Local));
        CanvasItem note = await TaskStepsTests.CardAsync(harness, CanvasItemType.Text, "Notes", Note);
        var window = new ProposalViewModel(new CardSuggestionsProposal(new Fixed(), harness.Items, harness.Board, harness.Clock).For(harness.Board.Items.Single()));

        await window.AskAsync();
        Assert.Equal([true, false, true, true, true, true], window.Items.Select(i => i.IsTicked)); // the reminder without a clear date waits for the user
        window.Items[1].IsTicked = true;
        await window.AcceptCommand.ExecuteAsync();
        Assert.Contains("needs a date", window.ProblemText, StringComparison.Ordinal);
        Assert.Single(await harness.Items.GetByBoardIdAsync(note.BoardId)); // nothing before the user accepts a complete list

        window.Items[1].IsTicked = false;
        window.Items[2].Fields[0].Text = "Sara Adel";
        await window.AcceptCommand.ExecuteAsync();

        IReadOnlyList<CanvasItem> all = await harness.Items.GetByBoardIdAsync(note.BoardId);
        Assert.Equal(6, all.Count);
        Dictionary<CanvasItemType, CanvasItem> cards = all.DistinctBy(c => c.ItemType).ToDictionary(c => c.ItemType);
        List<string> tables = [.. all.Where(c => c.ItemType == CanvasItemType.Table).Select(c => TableElementCore.Load(c.TextContent).ToPlainText().ReplaceLineEndings("\n").TrimEnd('\n'))];
        Assert.Equal(Note, cards[CanvasItemType.Text].TextContent);
        Assert.Equal(new DateTime(2026, 12, 27, 17, 0, 0), ReminderElementCore.Load(cards[CanvasItemType.Reminder].TextContent, harness.Clock).DueLocal);
        var contact = ContactElementCore.Load(cards[CanvasItemType.Contact].TextContent);
        Assert.Equal(("Sara Adel", "0100"), (contact.Name, contact.Phone));
        Assert.Equal("[ ] Paint\n[ ] Brushes", cards[CanvasItemType.TaskList].TextContent);
        Assert.Equal(2, tables.Count);
        Assert.Contains("Item\tPrice\nPaint\t20\nBrushes\t", tables);
        Assert.Contains("Option\tPrice\nTrain\t\nBus\t", tables); // the decision
        Assert.Equal(5, (await harness.ReloadConnectionsAsync(note.BoardId)).Count(l => l.SourceItemId == note.Id));

        await harness.Board.UndoAsync();
        Assert.Equal(note.Id, Assert.Single(await harness.Items.GetByBoardIdAsync(note.BoardId)).Id);
    }

    [Fact]
    public async Task TheAction_IsTheLastEntryOfConvertTo_OnTextCardsOnly()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        await TaskStepsTests.CardAsync(harness, CanvasItemType.Text, "Notes", Note);
        CanvasItemViewModel? opened = null;
        harness.Board.CardActionProviders.Add(new CardSuggestionsActions(c => opened = c));
        CanvasItemViewModel card = harness.Board.Items.Single();

        ActionDescriptor convert = card.GetActions(card.Host!.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Id == ConversionActions.ConvertId);
        ActionDescriptor action = convert.ResolveChildren()[^1];

        Assert.Equal(CardSuggestionsProposal.ActionId, action.Id);
        action.Command!.Execute(null);
        Assert.Same(card, opened);
    }

    private sealed class Fixed : ICardSuggestionsPort
    {
        public Task<AiResult<IReadOnlyList<CardSuggestion>>> SuggestAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<CardSuggestion>>.Ok(
            [
                new(SuggestedCardKind.Reminder, "Call Sara") { When = "Sunday at 5" },
                new(SuggestedCardKind.Reminder, "Buy paint") { When = "soon" },
                new(SuggestedCardKind.Contact, "Sara") { Phone = "0100" },
                new(SuggestedCardKind.Checklist, "Buy") { Items = ["Paint", "Brushes"] },
                new(SuggestedCardKind.Table, "Prices") { Rows = [["Item", "Price"], ["Paint", "20"], ["Brushes", ""]] },
                new(SuggestedCardKind.Decision, "Train or bus") { Items = ["Train", "Bus"], Criteria = ["Price"] }
            ]));
    }

    internal sealed class Scripted(IdrakAiContext ai, ScriptedChat chat) : IdrakCardSuggestionsService(ai)
    {
        protected override Task<ProposalChat> OpenAsync(AiRun run) => Task.FromResult<ProposalChat>(chat);
    }
}
