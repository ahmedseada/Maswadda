using System.Windows.Input;
using Maswadda.App.AskPads;
using Maswadda.App.Elements;
using Maswadda.App.PadChat;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>R3 in the app: which cards the chat sees, the conversation of each pad, stopping, and putting an answer on the pad.</summary>
[Trait("Category", "Presentation")]
public sealed class PadChatPanelTests
{
    [Fact]
    public async Task ItSeesTheSelectedCards_AndKeepsTalking()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;
        chat.ToggleDrawerCommand.Execute(null);
        h.Board.SelectItem(h.Board.Items.First(i => i.Title == "Hosting"), additive: false);
        Assert.Equal("Hosting", Assert.Single(chat.Current!.Cards).Title);
        h.Board.ClearSelection();
        Assert.Single(chat.Current.Cards); // a click on the empty pad does not change what the chat is about

        await SendAsync(chat, "Where?", port, AiResult<PadChatReply>.Ok(new PadChatReply("Frankfurt.", "It says so.", "a notice")));
        await SendAsync(chat, "When?", port, AiResult<PadChatReply>.Ok(new PadChatReply("On 12 May.", null, null)));

        Assert.Contains("Frankfurt on 12 May", Assert.Single(port.Requests[0].Cards), StringComparison.Ordinal);
        Assert.Empty(port.Requests[0].History);
        Assert.Equal([new("user", "Where?"), new("assistant", "Frankfurt.")], port.Requests[1].History);
        await AskPadsPanelTests.UntilAsync(() => chat.Current.Turns[0].Answer.Reasoning.Text == "It says so.");
        Assert.False(chat.Current.Turns[0].Answer.Reasoning.IsOpen);
        Assert.False(chat.Current.Turns[1].Answer.Reasoning.HasText);
        Assert.Equal(["a notice", null], chat.Current.Turns.Select(t => t.Status));
        await AskPadsPanelTests.UntilAsync(() => chat.Current.Turns[1].Answer.Text == "On 12 May.");
        Assert.Equal(2, h.Board.Items.Count); // nothing is written before the user asks for it

        chat.ForgetCardsCommand.Execute(null);
        await SendAsync(chat, "Thanks", port, AiResult<PadChatReply>.Ok(new PadChatReply("You are welcome.", null, null)));
        Assert.Empty(port.Requests[2].Cards);
    }

    [Fact]
    public async Task TheAtList_ChoosesCards_ThatStayBesideTheSelection_AndAreReadWhenSent_AndTheModelIsPassed()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        foreach (CanvasItemType type in new[] { CanvasItemType.Secret, CanvasItemType.Chat })
        {
            await h.Items.SaveAsync(CanvasItem.Create(h.Board.ActiveBoard!.Id, type, $"{type} card", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: "x"));
        }

        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(h.Board.ActiveBoard!.Id))!);
        PadChatViewModel chat = h.Main.PadChat!;
        chat.ToggleDrawerCommand.Execute(null);
        chat.Current!.Draft = "Where is @";
        chat.Current.Message.CaretMoved(10);
        Assert.Equal(["Hosting", "Logo"], chat.Current.Message.Choices.Select(c => c.Title));
        Assert.True(ChatInputBox.Press(chat.Current.Message, Key.Enter, shift: false));
        Assert.Equal("Where is “Hosting” ", chat.Current.Draft);

        h.Board.SelectItem(h.Board.Items.First(i => i.Title == "Logo"), additive: false);
        Assert.Equal([("Hosting", true), ("Logo", false)], chat.Current.Cards.Select(c => (c.Title, c.IsChosen)));
        h.Board.Items.First(i => i.Title == "Hosting").TextContent = "Paris";
        chat.ModelChoice.Keep(@"D:\models\Other");
        await SendAsync(chat, "Where?", port, AiResult<PadChatReply>.Ok(new PadChatReply("Paris.", null, null)));
        Assert.Contains(port.Requests[0].Cards, c => c.Contains("Paris", StringComparison.Ordinal));
        Assert.Equal(@"D:\models\Other", port.Requests[0].ModelPath);

        chat.ForgetCardCommand.Execute(chat.Current.Cards[0]);
        Assert.Equal("Logo", Assert.Single(chat.Current.Cards).Title);
    }

    [Fact]
    public async Task AnAnswer_BecomesACard_ByTheButtonAndByDragging_OneUndoStepEach()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;
        chat.ToggleDrawerCommand.Execute(null);
        h.Board.SelectItem(h.Board.Items.First(i => i.Title == "Hosting"), additive: false);
        await SendAsync(chat, "Where?", port, AiResult<PadChatReply>.Ok(new PadChatReply("Frankfurt.", null, null)));

        await ((AsyncRelayCommand<PadChatTurn>)chat.AddCardCommand).ExecuteAsync(chat.Current!.Turns[0]);
        Assert.Equal("Frankfurt.", Assert.Single(h.Board.Items, i => i.Title == "Where?").TextContent);
        Assert.Equal("Hosting", Assert.Single(chat.Current.Cards).Title); // the new card does not replace the subject
        await h.Board.UndoAsync();
        Assert.Equal(2, h.Board.Items.Count);

        await AnswerCards.AddAsync(h.Board, null, "Where?", "Frankfurt.", new System.Windows.Point(900, 700)); // what a drop runs
        CanvasItemViewModel dropped = Assert.Single(h.Board.Items, i => i.Title == "Where?");
        Assert.InRange(900, dropped.X, dropped.X + dropped.Width);
        await h.Board.UndoAsync();
        Assert.Equal(2, h.Board.Items.Count);
    }

    [Fact]
    public async Task Stop_KeepsWhatWasWritten_AndTryAgainReplacesIt()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;
        chat.Current!.Draft = "Where?";
        Task sending = ((AsyncRelayCommand)chat.SendCommand).ExecuteAsync();
        await AskPadsPanelTests.UntilAsync(() => port.Requests.Count == 1);
        Assert.True(chat.Current.IsAnswering);
        port.Preview!.Report("In Fra");
        await AskPadsPanelTests.UntilAsync(() => chat.Current.Turns[0].Answer.Text == "In Fra");

        chat.StopCommand.Execute(null);
        await sending;
        Assert.Equal(("In Fra", "Stopped."), (chat.Current.Turns[0].Text, chat.Current.Turns[0].Status));
        Assert.False(chat.Current.IsAnswering);

        port.Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        port.Finish.SetResult(AiResult<PadChatReply>.Ok(new PadChatReply("In Frankfurt.", null, null)));
        await ((AsyncRelayCommand)chat.RetryCommand).ExecuteAsync();
        Assert.Empty(port.Requests[1].History);
        Assert.Equal("In Frankfurt.", Assert.Single(chat.Current.Turns).Text);

        chat.NewChatCommand.Execute(null);
        Assert.Empty(chat.Current.Turns);
    }

    [Fact]
    public async Task NewChat_WhileAnAnswerIsStillBeingWritten_CanBeStoppedAndClosed()
    {
        var port = new FakeChat { StopsLate = true };
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;
        chat.Current!.Draft = "Where?";
        Task sending = ((AsyncRelayCommand)chat.SendCommand).ExecuteAsync();
        await AskPadsPanelTests.UntilAsync(() => port.Requests.Count == 1);

        chat.NewChatCommand.Execute(null);
        Assert.True(chat.Current.IsAnswering); // the model has not stopped yet
        chat.Dispose(); // the app closes: throws nothing
        port.Finish.SetResult(AiResult<PadChatReply>.Fail("Cancelled"));
        await sending;
        Assert.False(chat.Current.IsAnswering);
        Assert.Empty(chat.Current.Turns);
    }

    [Fact]
    public async Task EachPad_KeepsItsOwnConversation_AndAnAnswerArrivesInItsOwn()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;
        Guid first = h.Board.ActiveBoard!.Id;
        PadChatConversation here = chat.Current!;
        here.Draft = "Where?";
        Task sending = ((AsyncRelayCommand)chat.SendCommand).ExecuteAsync();
        await AskPadsPanelTests.UntilAsync(() => port.Requests.Count == 1);

        await h.Main.OpenPadAsync((await h.Boards.GetAllAsync()).First(b => b.Title == "Other").Id);
        Assert.NotSame(here, chat.Current);
        Assert.Empty(chat.Current!.Turns);
        port.Finish.SetResult(AiResult<PadChatReply>.Ok(new PadChatReply("Frankfurt.", null, null)));
        await sending;
        Assert.Empty(chat.Current.Turns);

        await h.Main.OpenPadAsync(first);
        Assert.Same(here, chat.Current);
        Assert.Equal("Frankfurt.", Assert.Single(here.Turns).Text);
    }

    [Fact]
    public async Task WithoutAModel_ItSaysHowToFixIt_AndTheTurnIsNotRemembered()
    {
        var port = new FakeChat();
        await using PadWorkspaceHarness h = await StartAsync(port);
        PadChatViewModel chat = h.Main.PadChat!;

        await SendAsync(chat, "Where?", port, AiResult<PadChatReply>.NotConfigured("Download a chat model in Settings."));
        await SendAsync(chat, "Hello?", port, AiResult<PadChatReply>.Ok(new PadChatReply("Hi.", null, null)));

        Assert.Equal("Download a chat model in Settings.", chat.Current!.Turns[0].Status);
        Assert.False(chat.Current.Turns[0].HasText);
        Assert.Empty(port.Requests[1].History);
    }

    [Fact]
    public async Task CardsThatDoNotAllFit_AreReportedBeforeSending()
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeChat(), new Counter());
        PadChatViewModel chat = h.Main.PadChat!;
        chat.ToggleDrawerCommand.Execute(null);

        h.Board.SelectItem(h.Board.Items.First(i => i.Title == "Hosting"), additive: false);
        Assert.Contains("do not all fit", chat.Current!.CardsNote, StringComparison.Ordinal);
        h.Board.SelectItem(h.Board.Items.First(i => i.Title == "Logo"), additive: false);
        Assert.Null(chat.Current.CardsNote);
    }

    [Fact]
    public async Task OnlyOneOfTheTwoAnswerPanels_IsOpen_AndEscapeClosesIt()
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeChat());
        h.Main.PadChat!.ToggleDrawerCommand.Execute(null);

        h.Main.AskPads!.ToggleDrawerCommand.Execute(null);
        Assert.False(h.Main.PadChat.IsOpen);
        h.Main.PadChat.ToggleDrawerCommand.Execute(null);
        Assert.False(h.Main.AskPads.IsOpen);

        Assert.True(h.Main.PadChat.CloseOnEscape());
        Assert.False(h.Main.PadChat.CloseOnEscape());
    }

    private static async Task SendAsync(PadChatViewModel chat, string text, FakeChat port, AiResult<PadChatReply> answer)
    {
        port.Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        port.Finish.SetResult(answer);
        chat.Current!.Draft = text;
        await ((AsyncRelayCommand)chat.SendCommand).ExecuteAsync();
        Assert.Empty(chat.Current.Draft);
    }

    private static async Task<PadWorkspaceHarness> StartAsync(FakeChat port, ITokenCounterPort? tokens = null)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(askPads: new NoAnswer(), padChat: port, tokens: tokens);
        Board pad = await h.CreatePadAsync("Here");
        foreach ((string title, string text) in new[] { ("Hosting", "The shop moves to Frankfurt on 12 May"), ("Logo", "Navy") })
        {
            await h.Items.SaveAsync(CanvasItem.Create(
                pad.Id, CanvasItemType.Text, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: text));
        }

        await h.CreatePadAsync("Other");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    private sealed class FakeChat : IPadChatPort
    {
        public List<PadChatRequest> Requests { get; } = [];

        public IProgress<string>? Preview { get; private set; }

        /// <summary>Ends only when <see cref="Finish"/> does, like a model in the middle of a step.</summary>
        public bool StopsLate { get; init; }

        public TaskCompletionSource<AiResult<PadChatReply>> Finish { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AiResult<PadChatReply>> ReplyAsync(PadChatRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Preview = preview;
            Task<AiResult<PadChatReply>> reply = StopsLate ? Finish.Task : Finish.Task.WaitAsync(ct);
            Requests.Add(request);
            return reply;
        }
    }

    private sealed class NoAnswer : IAskPadsPort
    {
        public Task<AiResult<PadsAnswer>> AskAsync(string question, IProgress<string>? preview = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<PadsAnswer>.Ok(new PadsAnswer(null, [], [], null)));
    }

    // One token per character, and a model that reads 40.
    private sealed class Counter : ITokenCounterPort
    {
        public TokenBudgetEstimate? EstimateTokens(IReadOnlyList<string> texts) => new(texts.Sum(t => t.Length), 40, "tiny");
    }
}
