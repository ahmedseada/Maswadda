using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Proposals;

/// <summary>"Break into steps…" (O11): what is taken from the model's answer, and that nothing is written before the user accepts.</summary>
[Trait("Category", "Ai")]
public sealed class TaskStepsTests
{
    [Theory]
    [InlineData("""{"steps":["Book the hall","Send the invitations"]}""")]
    [InlineData("""```json {"steps":["1. Book the hall","2) Send the invitations","Book the hall"]""")] // numbered, repeated, cut off
    [InlineData("""[{"step":"Book the hall"},{"step":"Send the invitations"},{"step":""}]""")]
    [InlineData("""{"steps":["Choose the colour","Book the hall","Plan the party","Send the invitations"]}""")] // the example's step, and the task again
    public async Task GoodSteps_AreTaken_AlsoFromBrokenJson(string answer)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([answer]);

        AiResult<IReadOnlyList<string>> result = await new Scripted(ai.Context, chat).ProposeStepsAsync("Plan the party", "Home");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(["Book the hall", "Send the invitations"], result.Value);
        Assert.Equal("About: Home\nTask: Plan the party", Assert.Single(chat.Questions));
    }

    [Theory]
    [InlineData("")]
    [InlineData("I would start by thinking about it.")]
    [InlineData("""{"steps":[]}""")]
    [InlineData("""{"steps":["Plan the party"]}""")]
    public async Task AnAnswerWithoutSteps_IsAMessage_NotAMadeUpStep(string answer)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([answer]);

        AiResult<IReadOnlyList<string>> result = await new Scripted(ai.Context, chat).ProposeStepsAsync("Plan the party", null);

        Assert.False(result.IsSuccess);
        Assert.Contains("no usable steps", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAModel_TheAnswerSaysHowToFixIt()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);

        AiResult<IReadOnlyList<string>> result = await ai.Get<ITaskStepsPort>().ProposeStepsAsync("Plan the party", null);

        Assert.Equal(AiCapabilityStatus.NotConfigured, result.Status);
        Assert.Contains("Settings", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_GivesNoSteps()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var cancel = new CancellationTokenSource();
        using var chat = new ScriptedChat([], onAsk: () =>
        {
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        });

        AiResult<IReadOnlyList<string>> result = await new Scripted(ai.Context, chat).ProposeStepsAsync("Plan the party", null, cancel.Token);

        Assert.False(result.IsSuccess);
        Assert.Contains("cancelled", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AcceptedSteps_GoUnderTheRow_AfterItsOwnSubTasks_AndUndoTakesThemBack()
    {
        const string Text = "[ ] Call Sara\n[ ] Plan the party\n  [x] Pick a day\n[ ] Buy milk";
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CanvasItem card = await CardAsync(harness, CanvasItemType.TaskList, "Home", Text);
        ProposalViewModel window = Window(harness, new TaskEntry(card.BoardId, card.Id, TaskEntryKind.ChecklistRow, 1, "Plan the party", "Home", CanvasItemType.TaskList, false));

        await window.AskAsync();
        window.Items[0].IsTicked = false;
        window.Items[1].Fields[0].Text = "Invite Omar and Laila";
        Assert.Equal(Text, (await harness.Items.GetByIdAsync(card.Id))!.TextContent); // nothing before the user accepts

        await window.AcceptCommand.ExecuteAsync();

        Assert.Null(window.ProblemText);
        Assert.Equal("[ ] Call Sara\n[ ] Plan the party\n  [x] Pick a day\n  [ ] Invite Omar and Laila\n  [ ] Order a cake\n[ ] Buy milk",
            (await harness.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.Equal([0, 0, 1, 1, 1, 0], harness.Board.Items.OfType<TaskListElementViewModel>().Single().Rows.Select(r => r.Depth));

        await harness.Board.UndoAsync();
        Assert.Equal(Text, (await harness.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    [Fact]
    public async Task ATaskCard_GetsALinkedTaskList()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CanvasItem card = await CardAsync(harness, CanvasItemType.Text, "Plan the party", "For Laila");
        ProposalViewModel window = Window(harness, new TaskEntry(card.BoardId, card.Id, TaskEntryKind.Card, -1, card.Title, card.Title, CanvasItemType.Text, false));

        await window.AskAsync();
        await window.AcceptCommand.ExecuteAsync();

        CanvasItem list = (await harness.Items.GetByBoardIdAsync(card.BoardId)).Single(i => i.Id != card.Id);
        Assert.Equal((CanvasItemType.TaskList, "[ ] Book the hall\n[ ] Send the invitations\n[ ] Order a cake"), (list.ItemType, list.TextContent));
        CanvasConnection line = Assert.Single(await harness.ReloadConnectionsAsync(card.BoardId));
        Assert.Equal((card.Id, list.Id), (line.SourceItemId, line.TargetItemId));

        await harness.Board.UndoAsync();
        Assert.Single(await harness.Items.GetByBoardIdAsync(card.BoardId));
    }

    [Fact]
    public async Task ARowThatChangedMeanwhile_IsLeftAlone_AndTheWindowSaysSo()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CanvasItem card = await CardAsync(harness, CanvasItemType.TaskList, "Home", "[ ] Something else");
        ProposalViewModel window = Window(harness, new TaskEntry(card.BoardId, card.Id, TaskEntryKind.ChecklistRow, 0, "Plan the party", "Home", CanvasItemType.TaskList, false));

        await window.AskAsync();
        await window.AcceptCommand.ExecuteAsync();

        Assert.Contains("deleted or changed", window.ProblemText, StringComparison.Ordinal);
        Assert.Equal("[ ] Something else", (await harness.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    [Fact]
    public async Task TheRowMenu_AndTheDashboard_OfferIt()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        await CardAsync(harness, CanvasItemType.TaskList, "Home", "[ ] Call Sara\n[ ] Plan the party");
        var asked = new List<TaskEntry>();
        harness.Board.ListRowActionProviders.Add(new TaskStepsActions(asked.Add));
        TaskListElementViewModel list = harness.Board.Items.OfType<TaskListElementViewModel>().Single();

        ListRowActions.For(list, list.Rows[1]).Single(a => a.Id == TaskStepsProposal.ActionId).Command!.Execute(null);

        TaskEntry entry = Assert.Single(asked);
        Assert.Equal((1, "Plan the party", list.Id), (entry.RowIndex, entry.Text, entry.ItemId));

        using var tasks = new TasksDashboardViewModel(
            new TaskDashboardService(harness.Boards, harness.Items, harness.Clock), harness.Board, harness.Bus, new RecordingNotificationCenter(), NullLogger<TasksDashboardViewModel>.Instance);
        tasks.BreakIntoStepsRequested += (_, task) => asked.Add(task);
        tasks.BreakIntoStepsCommand.Execute(new TaskDashboardItemViewModel(tasks, entry));
        Assert.Equal([entry, entry], asked);
    }

    internal static async Task<CanvasItem> CardAsync(PadWorkspaceHarness harness, CanvasItemType type, string title, string text)
    {
        Board pad = await harness.CreatePadAsync("Pad");
        CanvasItem card = CanvasItem.Create(pad.Id, type, title, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, harness.Clock.UtcNow, text);
        await harness.Items.SaveAsync(card);
        await harness.Settings.SaveAsync(harness.Settings.Current with { EnableAiFeatures = true });
        await harness.Main.InitializeAsync();
        await harness.Main.OpenPadAsync(pad.Id);
        return card;
    }

    private static ProposalViewModel Window(PadWorkspaceHarness harness, TaskEntry task) =>
        new(new TaskStepsProposal(new FixedSteps(), harness.Items, harness.Board, harness.Clock).For(task));

    private sealed class FixedSteps : ITaskStepsPort
    {
        public Task<AiResult<IReadOnlyList<string>>> ProposeStepsAsync(string task, string? context, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<string>>.Ok(["Book the hall", "Send the invitations", "Order a cake"]));
    }

    internal sealed class Scripted(IdrakAiContext ai, ScriptedChat chat) : IdrakTaskStepsService(ai)
    {
        protected override Task<ProposalChat> OpenAsync(AiRun run) => Task.FromResult<ProposalChat>(chat);
    }
}
