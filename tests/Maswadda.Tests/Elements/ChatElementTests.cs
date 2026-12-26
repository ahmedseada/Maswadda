using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Presentation;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>R9, the Chat card on a real pad (SQLite in a temp folder) with a scripted chat.</summary>
public sealed class ChatElementTests : IAsyncLifetime
{
    private readonly FakeChat _port = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;
    private Guid _id;

    private ChatElementViewModel Card => (ChatElementViewModel)_h.Board.Items.Single(i => i.Id == _id);

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(h.Clock).Add(new ChatCardAnswers(_port, h.Items, h.Clock, h.Bus, new RecordingNotificationCenter())));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        CanvasItem chat = await AddAsync("Chat", CanvasItemType.Chat, new ChatElementCore().Save());
        _id = chat.Id;
        await AddAsync("Hosting", CanvasItemType.Text, "Frankfurt on 12 May");
        await AddAsync("Budget", CanvasItemType.Text, "900 euro");
        await AddAsync("Hidden", CanvasItemType.Secret, "cipher");
        await AddAsync("Older chat", CanvasItemType.Chat, new ChatElementCore().Save());
        await AddAsync("Photo", CanvasItemType.Image, null);
        CanvasItem joined = await AddAsync("Joined", CanvasItemType.Text, "a line leads here");
        await _h.Connections.SaveAsync(CanvasConnection.Create(_pad.Id, joined.Id, _id, _h.Clock.UtcNow));
        await _h.Main.InitializeAsync();
        await _h.Main.OpenPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task TheAtList_AndLines_ChooseTheCards_WhoseTextIsReadWhenTheQuestionIsSent()
    {
        Card.Draft = "mail a@b.com about @";
        Card.Message.CaretMoved("mail a@".Length);
        Assert.False(Card.Message.IsChoosing); // an address is no mention
        Card.Message.CaretMoved(Card.Draft.Length);
        Assert.Equal(["Budget", "Hosting", "Joined", "Photo"], Card.Message.Choices.Select(c => c.Title)); // no secret, no chat
        Card.Draft = "about @ho?";
        Card.Message.CaretMoved("about @ho".Length);
        Assert.Equal(["Hosting", "Photo"], Card.Message.Choices.Select(c => c.Title));
        var box = new KeyPresses(Card.Message);
        box.Press(Key.Down);
        box.Press(Key.Up);
        box.Press(Key.Enter);
        Assert.Equal("about “Hosting” ?", Card.Draft);
        Assert.False(Card.Message.IsChoosing);
        Assert.Equal([("Hosting", true), ("Joined", false)], Card.Cards.Select(c => (c.Card.Title, c.IsChosen)));

        CanvasItemViewModel hosting = Item("Hosting");
        hosting.TextContent = "Paris on 1 June";
        box.Press(Key.Enter);
        await AnswerAsync(new ChatCardReply("In Paris [1].", "It says so.", null, [new(1, hosting.Id, true), new(2, Item("Joined").Id, false)]));

        ChatCardRequest sent = Assert.Single(_port.Requests);
        Assert.Equal(["Hosting\nParis on 1 June", "Joined\na line leads here"], sent.Mentioned.Select(m => m.Text));
        Assert.Null(sent.Searchable); // nothing else is read
        Assert.Equal(string.Empty, Card.Draft);
        Assert.Equal(("In Paris [1].", "It says so."), (Card.Turns[0].ShownText, Card.Turns[0].Reasoning.Text));
        await UntilAsync(() => Card.Turns[0].Sources.Count > 0); // found just after the answer ends
        Assert.Equal([(1, "Hosting")], Card.Turns[0].Sources.Select(s => (s.Number, s.Card.Title)));

        Card.GoToCardCommand.Execute(hosting);
        Assert.True(hosting.IsSelected);
        _h.Board.DeleteSelectedCommand.Execute(null);
        await UntilAsync(() => Card.Cards.Count == 1);
        Assert.Contains("not on this pad", Card.Turns[0].SourcesLabel, StringComparison.Ordinal);
        await _h.Board.UndoAsync();
        Assert.Equal("Hosting", Card.Cards[0].Card.Title);
    }

    [Fact]
    public async Task WithoutChosenCards_ThePadIsSearched_AndAFollowUpSeesItsSourcesAgain()
    {
        _h.Board.SelectItem(Item("Joined"), additive: false);
        _h.Board.DeleteSelectedCommand.Execute(null);
        await UntilAsync(() => !Card.HasCards);

        Ask("Where?");
        await AnswerAsync(new ChatCardReply("In Frankfurt [1].", null, null, [new(1, Item("Hosting").Id, true), new(2, Item("Budget").Id, false)]));
        Ask("And when?");
        await AnswerAsync(new ChatCardReply("In May.", null, null, []));
        Card.TogglePadCommand.Execute(null);
        Ask("Thanks");
        await AnswerAsync(new ChatCardReply("You are welcome.", null, null, []));

        Assert.Equal(new[] { "Budget", "Hosting", "Photo" }.Select(t => Item(t).Id).Order(), _port.Requests[0].Searchable!.Order());
        Assert.Equal("Hosting\nFrankfurt on 12 May", Assert.Single(_port.Requests[1].Again).Text);
        Assert.Equal([new("user", "Where?"), new("assistant", "In Frankfurt [1].")], _port.Requests[1].History);
        Assert.Null(_port.Requests[2].Searchable);
        Assert.Empty(_port.Requests[2].Again);
    }

    [Fact]
    public void ACardWithNothingToRead_IsNotSent_AndSaysWhy()
    {
        Card.Draft = "@Joined";
        Card.Message.CaretMoved(7);
        Card.Message.PickCurrent();
        Card.Draft = "@Photo";
        Card.Message.CaretMoved(6);
        Card.Message.PickCurrent();

        Assert.Equal("There is nothing to read in “Photo”.", Card.CardsNote);
        Assert.Equal([true, false], Card.Cards.Select(c => c.HasText));
    }

    [Fact]
    public async Task AnAnswer_IsNotLost_WhenAnotherPadIsOpen_OrTheCardIsDeleted()
    {
        Ask("Where?");
        await UntilAsync(() => _port.Requests.Count == 1);
        await _h.Main.OpenPadAsync(_other.Id);
        Assert.Empty(_h.Board.Items);
        await AnswerAsync(new ChatCardReply("In Frankfurt.", null, null, []), waitOnCard: false);
        await UntilAsync(async () => Stored(await _h.Items.GetByIdAsync(_id)).Answer == "In Frankfurt.");
        await _h.Main.OpenPadAsync(_pad.Id);
        Assert.Equal("In Frankfurt.", Card.Turns[0].ShownText);

        Ask("When?");
        await UntilAsync(() => _port.Requests.Count == 2 && Card.IsAnswering);
        await UntilAsync(async () => ChatElementCore.Load((await _h.Items.GetByIdAsync(_id))!.TextContent).Data.Turns.Count == 2);
        _h.Board.SelectItem(Card, additive: false);
        _h.Board.DeleteSelectedCommand.Execute(null);
        await UntilAsync(() => _h.Board.Items.All(i => i.Id != _id));
        await AnswerAsync(new ChatCardReply("On 12 May.", null, null, []), waitOnCard: false);
        await Task.Delay(100);
        Assert.Null(await _h.Items.GetByIdAsync(_id));
        await _h.Board.UndoAsync();

        await UntilAsync(() => Card.Turns[1].ShownText == "On 12 May." && !Card.IsAnswering);
        await UntilAsync(async () => Stored(await _h.Items.GetByIdAsync(_id)).Answer == "On 12 May.");
    }

    [Fact]
    public async Task Undo_TakesBackTheMove_NotTheConversation()
    {
        Card.UpdatePositionFromDrag(500, 400, _h.Clock.UtcNow);
        await _h.Board.SaveMovedItemsAsync([Card]);
        Ask("Where?");
        await AnswerAsync(new ChatCardReply("In Frankfurt.", null, null, []));

        await _h.Board.UndoAsync();

        Assert.NotEqual(500, Card.X);
        Assert.Equal("In Frankfurt.", Assert.Single(Card.Turns).ShownText);
        await UntilAsync(async () => Stored(await _h.Items.GetByIdAsync(_id)).Answer == "In Frankfurt.");
        Assert.False(_h.Board.CanUndo); // the messages are no steps
    }

    [Fact]
    public async Task Stop_KeepsWhatWasWritten_AsStopped_AndTryAgainReplacesIt()
    {
        Ask("Where?");
        await UntilAsync(() => _port.Requests.Count == 1);
        Assert.Null(Stored(await StoredAsync()).Answer); // after a crash it is an unfinished question, no answer
        _port.Preview!.Report("In Fra");
        await UntilAsync(() => Card.Turns[0].ShownText == "In Fra");
        Card.StopCommand.Execute(null);
        await UntilAsync(() => Card.Turns[0].Status is not null);
        Assert.Equal(("In Fra", "Stopped."), (Card.Turns[0].ShownText, Card.Turns[0].Status));

        _port.Answer = null;
        Card.RetryCommand.Execute(null);
        await AnswerAsync(new ChatCardReply("In Frankfurt.", null, null, []));
        Assert.Equal("In Frankfurt.", Assert.Single(Card.Turns).ShownText);
        Assert.Empty(_port.Requests[1].History);

        Ask("When?");
        await UntilAsync(() => _port.Requests.Count == 3);
        Card.NewChatCommand.Execute(null);
        await AnswerAsync(new ChatCardReply("Late.", null, null, []));
        Assert.Empty(Card.Turns); // an answer for a forgotten chat does not come back
    }

    [Fact]
    public async Task ACopy_KeepsItsCards_AndAnotherPadDoesNotShowThem()
    {
        Guid hosting = Item("Hosting").Id;
        Guid budget = Item("Budget").Id;
        var chat = new ChatElementCore();
        chat.Mention(hosting);
        chat.Mention(budget);
        chat.Finish(chat.Ask("Where?") with { Answer = "There [1].", Sources = [new(1, hosting, true)] });

        chat.PointAtCopies(new Dictionary<Guid, Guid> { [hosting] = _id });

        Assert.Equal([_id, budget], chat.Data.Mentions);
        Assert.Equal(_id, chat.Data.Turns[0].Sources[0].ItemId);

        CanvasItem elsewhere = CanvasItem.Create(_other.Id, CanvasItemType.Chat, "Copied chat", CanvasRect.Create(0, 0, 400, 400), StorageMode.Inline, _h.Clock.UtcNow, textContent: chat.Save());
        await _h.Items.SaveAsync(elsewhere);
        await _h.Main.OpenPadAsync(_other.Id);
        var copy = (ChatElementViewModel)_h.Board.Items.Single();
        Assert.Empty(copy.Cards);
        Assert.Empty(copy.Turns[0].Sources);
    }

    [Fact]
    public void ALongConversation_LosesItsOldestTurns_AndSaysSo()
    {
        var chat = new ChatElementCore();
        foreach (int i in Enumerable.Range(0, ChatElementCore.MaxTurns + 3))
        {
            chat.Finish(chat.Ask($"question {i}") with { Answer = "yes" });
        }

        Assert.Equal((ChatElementCore.MaxTurns, true, "question 3"), (chat.Data.Turns.Count, chat.Data.Dropped, chat.Data.Turns[0].Question));
        chat.Finish(chat.Ask("long") with { Answer = new string('a', ChatElementCore.MaxCharacters + 1) });
        Assert.Equal("long", Assert.Single(ChatElementCore.Load(chat.Save()).Data.Turns).Question);
    }

    [Fact]
    public async Task TheConversation_IsForTheUserOnly()
    {
        Ask("What is my plan?");
        await AnswerAsync(new ChatCardReply("A private plan.", null, null, []));
        CanvasItem stored = await StoredAsync();

        Assert.Null(Card.AiContextText);
        Assert.Contains("private plan", Card.ToPlainText(), StringComparison.Ordinal); // copying it and finding it on the open pad work
        Assert.Null(CardView.From(stored).Text);
        Assert.DoesNotContain("plan", DefaultCardPlainTextProvider.Instance.GetPlainText(stored), StringComparison.Ordinal);
        Assert.False(Card.FillsBody);
    }

    private static ChatTurnData Stored(CanvasItem? item) => ChatElementCore.Load(item?.TextContent).Data.Turns.LastOrDefault() ?? new ChatTurnData();

    private async Task<CanvasItem> StoredAsync() => (await _h.Items.GetByIdAsync(_id))!;

    private CanvasItemViewModel Item(string title) => _h.Board.Items.Single(i => i.Title == title);

    private void Ask(string question)
    {
        Card.Draft = question;
        Card.SendCommand.Execute(null);
    }

    private async Task AnswerAsync(ChatCardReply reply, bool waitOnCard = true)
    {
        await UntilAsync(() => _port.Answer is not null);
        TaskCompletionSource<AiResult<ChatCardReply>> answer = _port.Answer!;
        _port.Answer = null;
        answer.TrySetResult(AiResult<ChatCardReply>.Ok(reply));
        if (waitOnCard)
        {
            await UntilAsync(() => !Card.IsAnswering);
        }
    }

    private async Task<CanvasItem> AddAsync(string title, CanvasItemType type, string? text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        return item;
    }

    private static Task UntilAsync(Func<bool> done) => AskPadsPanelTests.UntilAsync(done);

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        for (int i = 0; i < 200 && !await done(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(await done());
    }

    // The keys as the message box gives them to the card.
    private sealed class KeyPresses(ChatMessageBox message)
    {
        public void Press(Key key) => Assert.True(ChatInputBox.Press(message, key, shift: false));
    }

    private sealed class FakeChat : IChatCardPort
    {
        public List<ChatCardRequest> Requests { get; } = [];

        public IProgress<string>? Preview { get; private set; }

        public TaskCompletionSource<AiResult<ChatCardReply>>? Answer { get; set; }

        public Task<AiResult<ChatCardReply>> ReplyAsync(ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Preview = preview;
            var answer = new TaskCompletionSource<AiResult<ChatCardReply>>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => answer.TrySetResult(AiResult<ChatCardReply>.Fail("cancelled")));
            Answer = answer;
            Requests.Add(request);
            return answer.Task;
        }
    }
}
