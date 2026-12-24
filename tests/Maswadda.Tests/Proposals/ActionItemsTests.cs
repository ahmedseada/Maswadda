using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.App.Actions;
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

/// <summary>"Find action items…" (W9): names and dates come from the note only, and nothing is added before the user accepts.</summary>
[Trait("Category", "Ai")]
public sealed class ActionItemsTests
{
    private const string Note = "The budget was approved yesterday. Omar sends the invoice by Thursday at 5. Sara calls the client. We need a new printer.";

    [Fact]
    public async Task NamesAndDatesThatAreNotInTheNote_AreDropped_AndMadeUpActionsToo()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat(["""
            Here you go: {"items":[
              {"what":"Send the invoice","who":"Omar","when":"Thursday at 5"},
              {"what":"Call the client","who":"Mona","when":"tomorrow"},
              {"what":"Buy a new printer","who":"","when":null},
              {"what":"Book the meeting room","who":"Lina","when":"Monday"},
              {"what":"Approve the budget","who":"","when":"yesterday"},
              {"who":"Sara"
            """]);

        AiResult<IReadOnlyList<ActionItem>> result = await new Scripted(ai.Context, chat).FindAsync(Note);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal([new("Send the invoice", "Omar", "Thursday at 5"), new("Call the client", null, null), new("Buy a new printer", null, null)], result.Value);
    }

    [Theory]
    [InlineData("""{"items":[]}""")]
    [InlineData("There are three tasks.")]
    public async Task WithoutItems_ItSaysSo(string answer)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([answer]);

        AiResult<IReadOnlyList<ActionItem>> result = await new Scripted(ai.Context, chat).FindAsync(Note);

        Assert.Contains("found no action items", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongNote_IsReadInParts_AndCancelStopsBetweenThem()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        string note = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"Omar sends invoice{i}."));
        string Answer(int i) => $$"""{"items":[{"what":"Send invoice{{i}}","who":"Omar"}]}""";
        using var chat = new ScriptedChat([Answer(1), Answer(12), Answer(25), Answer(30)], room: 40);
        var seen = new Steps();

        AiResult<IReadOnlyList<ActionItem>> result = await new Scripted(ai.Context, chat).FindAsync(note, seen);

        Assert.True(chat.Questions.Count >= 3);
        Assert.Equal(note, string.Join(' ', chat.Questions.Select(q => q["Note:\n".Length..])));
        Assert.Equal($"Reading part 1 of {chat.Questions.Count}…", seen[0]);
        Assert.All(result.Value!, i => Assert.Equal("Omar", i.Who));

        using var cancel = new CancellationTokenSource();
        using var stopped = new ScriptedChat([Answer(1), Answer(12)], room: 40, onAsk: cancel.Cancel);
        AiResult<IReadOnlyList<ActionItem>> none = await new Scripted(ai.Context, stopped).FindAsync(note, null, cancel.Token);
        Assert.False(none.IsSuccess);
        Assert.Single(stopped.Questions);
    }

    [Fact]
    public async Task WithoutAModel_TheAnswerSaysHowToFixIt()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);

        Assert.Equal(AiCapabilityStatus.NotConfigured, (await ai.Get<IActionItemsPort>().FindAsync(Note)).Status);
    }

    [Fact]
    public async Task TickedItems_BecomeOneTaskList_AndReminders_InOneUndoStep()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        harness.Clock.UtcNow = new DateTimeOffset(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Local));
        CanvasItem card = await TaskStepsTests.CardAsync(harness, CanvasItemType.Text, "Notes", Note);
        var window = new ProposalViewModel(new ActionItemsProposal(new Fixed(), harness.Items, harness.Board, harness.Clock).For(harness.Board.Items.Single()));

        await window.AskAsync();
        Assert.Equal("Thu 31 Dec 2026 17:00", window.Items[0].Date!.Display);
        Assert.Null(window.Items[1].Date!.Day);
        Assert.Equal("“soon”", window.Items[1].Date!.Words);
        window.Items[2].IsTicked = false;
        Assert.Single(await harness.Items.GetByBoardIdAsync(card.BoardId)); // nothing before the user accepts
        await window.AcceptCommand.ExecuteAsync();

        IReadOnlyList<CanvasItem> cards = await harness.Items.GetByBoardIdAsync(card.BoardId);
        Assert.Equal(3, cards.Count);
        Assert.Equal("[ ] Send the invoice (Omar, Thu 31 Dec 2026 17:00)\n[ ] Call the client", cards.Single(c => c.ItemType == CanvasItemType.TaskList).TextContent);
        ReminderElementCore reminder = ReminderElementCore.Load(cards.Single(c => c.ItemType == CanvasItemType.Reminder).TextContent, harness.Clock);
        Assert.Equal(("Send the invoice (Omar)", new DateTime(2026, 12, 31, 17, 0, 0)), (reminder.Text, reminder.DueLocal));
        Assert.Equal(Note, cards.Single(c => c.Id == card.Id).TextContent);
        Assert.Equal(2, (await harness.ReloadConnectionsAsync(card.BoardId)).Count);

        await harness.Board.UndoAsync();
        Assert.Equal(card.Id, Assert.Single(await harness.Items.GetByBoardIdAsync(card.BoardId)).Id);
    }

    [Fact]
    public async Task WithoutTheReminderOption_OnlyTheTaskListIsAdded_AndTheActionIsOnTextCards()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CanvasItem card = await TaskStepsTests.CardAsync(harness, CanvasItemType.Text, "Notes", Note);
        var opened = new List<ProposalViewModel>();
        var feature = new ActionItemsProposal(new Fixed(), harness.Items, harness.Board, harness.Clock);
        harness.Board.CardActionProviders.Add(new ActionItemsActions(c => opened.Add(new ProposalViewModel(feature.For(c)))));
        CanvasItemViewModel shown = harness.Board.Items.Single();

        ActionDescriptor action = shown.GetActions(shown.Host!.CreateActionContext()).SelectMany(a => a.Children.Prepend(a)).First(a => a.Id == ActionItemsProposal.ActionId);
        Assert.True(action.RequiresAi);
        action.Command!.Execute(null);
        ProposalViewModel window = Assert.Single(opened);
        await window.AskAsync();
        window.Options[0].IsOn = false;
        await window.AcceptCommand.ExecuteAsync();

        Assert.Equal([CanvasItemType.Text, CanvasItemType.TaskList], (await harness.Items.GetByBoardIdAsync(card.BoardId)).Select(c => c.ItemType).Order());
    }

    private sealed class Steps : List<string>, IProgress<string>
    {
        public void Report(string value) => Add(value);
    }

    private sealed class Fixed : IActionItemsPort
    {
        public Task<AiResult<IReadOnlyList<ActionItem>>> FindAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<ActionItem>>.Ok([new("Send the invoice", "Omar", "Thursday at 5"), new("Call the client", null, "soon"), new("Buy a printer", null, null)]));
    }

    internal sealed class Scripted(IdrakAiContext ai, ScriptedChat chat) : IdrakActionItemsService(ai)
    {
        protected override Task<ProposalChat> OpenAsync(AiRun run) => Task.FromResult<ProposalChat>(chat);
    }
}
