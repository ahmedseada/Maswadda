using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Presentation;
using Maswadda.Tests.Sharing;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.PadAgent;

/// <summary>R5, the agent of a Chat card on a real pad (SQLite in a temp folder), with a scripted agent.</summary>
public sealed partial class ChatAgentTests
{
    private readonly FakeAgent _agent = new();
    private readonly Loaded _models = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;
    private Guid _id;

    private ChatElementViewModel Card => (ChatElementViewModel)_h.Board.Items.Single(i => i.Id == _id);

    private readonly AgentRuns _runs = new();

    // On a UI thread of its own, as in the app; the agent works on another one.
    private void OnPad(Func<Task> test) => ElementScreen.OnUi(async () =>
    {
        await OpenAsync();
        await test();
        await _h.DisposeAsync();
    });

    private async Task OpenAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(h.Clock).Add<IModelLeaseManagerPort>(_models).Add(new ChatCardAnswers(new NoChat(), h.Items, h.Clock, new SharedPadViewTests.DispatcherBus(), new RecordingNotificationCenter(), _agent, _runs)));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        _id = (await AddAsync("Chat", CanvasItemType.Chat, new ChatElementCore().Save())).Id;
        await AddAsync("Plan", CanvasItemType.Text, "One\nTwo\nThree");
        await AddAsync("Shop", CanvasItemType.TaskList, "[ ] Milk\n  [ ] Low fat");
        await AddAsync("Hidden", CanvasItemType.Secret, "cipher");
        await _h.Main.InitializeAsync();
        await _h.Main.OpenPadAsync(_pad.Id);
    }

    [Fact]
    public void TheSwitch_IsOffAtFirst_AndKeptInTheCard_AndTheAgentNeverSeesASecretOrAChat() => OnPad(async () =>
    {
        Assert.False(Card.UseAgent);
        Card.ToggleAgentCommand.Execute(null);
        Assert.True(Card.ShowsAgentNote);
        Assert.True(ChatElementCore.Load(Card.TextContent).Data.UseAgent);

        await AskAsync("Hi", async desk =>
        {
            AgentPad pad = await desk.ReadAsync(default);
            Assert.Equal(["Plan", "Shop"], pad.Cards.Select(c => c.Title).Order());
            Assert.Equal(5, pad.Next);
        });
        Assert.Equal("Nothing was changed on the pad.", Card.Turns[0].StepsLabel);
    });

    [Fact]
    public void TheEndOfARequest_IsReported_WithTheCardsItWasAbout_AndNoTasks() => OnPad(async () =>
    {
        List<AgentRunEnd> ends = [];
        _runs.Ended += ends.Add;
        Card.ToggleAgentCommand.Execute(null);
        Card.Draft = "Clean @sh";
        Card.Message.CaretMoved(Card.Draft.Length);
        Card.Message.PickCurrent();
        await AskAsync(Card.Draft + "up", _ => Task.CompletedTask);
        AgentRunEnd good = Assert.Single(ends);
        Assert.Equal((AgentResult.Good, "The pad agent", _pad.Id), (good.Result, good.Run.Agent, good.Run.PadId));
        Assert.Equal([Card.Id, Item("Shop").Id], good.Run.For.Select(w => w.CardId));
        Assert.All(good.Run.For, w => Assert.Empty(w.Tasks));

        Card.ToggleAgentCommand.Execute(null);
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("Go on for ever", desk => Task.Delay(Timeout.Infinite, ((FakeAgent.Desk)desk).Token));
        await UntilAsync(() => Task.FromResult(_runs.Open.Count == 1));
        Card.StopCommand.Execute(null);
        await asked;
        await UntilAsync(() => Task.FromResult(ends.Count == 2));
        Assert.Equal(AgentResult.Stopped, ends[1].Result);
        Assert.Empty(_runs.Open);
    });

    [Fact]
    public void ACardChosenWithAt_ReachesTheAgent() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Card.Draft = "Clean @pl";
        Card.Message.CaretMoved(Card.Draft.Length);
        Card.Message.PickCurrent();
        await AskAsync(Card.Draft + "up", _ => Task.CompletedTask);
        Assert.Equal([Item("Plan").Id], _agent.Request!.Mentioned);
        Assert.Equal("Clean “Plan” up", _agent.Request.Question);
    });

    [Fact]
    public void AChange_IsShownAsItWillBeStored_AndMadeAfterAYes_AndOneUndoTakesTheRequestBack() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("Change both", async desk =>
        {
            AgentPad pad = await desk.ReadAsync(default);
            AgentCard plan = Find(pad, "Plan"), shop = Find(pad, "Shop");
            Assert.True(await ChangeAsync(desk, AgentAction.Edit, p => p.With(plan with { Text = "One\nThree" })));
            Assert.False(await ChangeAsync(desk, AgentAction.Color, p => p.With(plan with { Text = "One\nThree", Color = "red" }), plan.Id));
            Assert.True(await ChangeAsync(desk, AgentAction.SetTask, p => p.With(shop with { Text = "[ ] Milk\n  [x] Low fat" })));
            Assert.True(await ChangeAsync(desk, AgentAction.Add, p => p with { Cards = p.Cards.Add(new AgentCard(Guid.NewGuid(), p.Next, AgentText.Bullets, "New", "- a\n- b", 0, 0, 0, 0)) }));
        });

        AgentQuestion first = await QuestionAsync();
        Assert.Equal([("−", "Two")], first.Lines.Where(l => l.Mark.Length > 0).Select(l => (l.Mark, l.Text)));
        Assert.Equal("Takes out 1 line.", first.Warning);
        Assert.Equal("One\nTwo\nThree", Item("Plan").TextContent);
        Card.Draft = "نعم";
        Card.SendCommand.Execute(null);

        await QuestionAsync("Colour");
        Card.Draft = "no";
        Card.SendCommand.Execute(null);
        await QuestionAsync("Change a task");
        Card.AcceptAllCommand.Execute(null); // also the card that is added next
        await asked;

        Assert.Equal(("One\nThree", (string?)null), (Item("Plan").TextContent, Item("Plan").Model.BackgroundColor));
        Assert.Equal("[ ] Milk\n  [x] Low fat", Item("Shop").TextContent);
        Assert.Equal("a\nb", (await _h.Items.GetByIdAsync(Item("New").Id))!.TextContent);
        Assert.Equal([true, false, true, true], Card.Turns[0].Steps.Select(s => s.IsMade));
        Assert.StartsWith("3 changes", Card.Turns[0].StepsLabel, StringComparison.Ordinal);

        await _h.Board.UndoAsync();
        Assert.Equal(("One\nTwo\nThree", "[ ] Milk\n  [ ] Low fat"), (Item("Plan").TextContent, Item("Shop").TextContent));
        Assert.DoesNotContain(_h.Board.Items, i => i.Title == "New");
        await _h.Board.RedoAsync();
        Assert.Equal("One\nThree", (await _h.Items.GetByIdAsync(Item("Plan").Id))!.TextContent);
        Assert.Contains(_h.Board.Items, i => i.Title == "New");
    });

    [Fact]
    public void TextForAnAutoCodeCard_BringsItsLanguage_AndOneUndoTakesBothBack() => OnPad(async () =>
    {
        CanvasItem code = await AddAsync("Code", CanvasItemType.Code, "import os\nprint(os.name)");
        AutoCodeLanguage.Set(code, "python", _h.Clock.UtcNow);
        await _h.Items.SaveAsync(code);
        await _h.Main.OpenPadAsync(_other.Id);
        await _h.Main.OpenPadAsync(_pad.Id);
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("As SQL", async desk =>
        {
            AgentCard card = Find(await desk.ReadAsync(default), "Code");
            Assert.True(await ChangeAsync(desk, AgentAction.Edit, p => p.With(card with { Text = "SELECT id FROM users WHERE id = 1" })));
        });
        await QuestionAsync();
        Card.AcceptCommand.Execute(null);
        await asked;
        await ((CodeElementViewModel)Item("Code")).LanguageSearch;
        Assert.Equal("Auto: SQL", ((CodeElementViewModel)Item("Code")).LanguageText);

        await _h.Board.UndoAsync();
        await ((CodeElementViewModel)Item("Code")).LanguageSearch;
        Assert.Equal(("import os\nprint(os.name)", "Auto: Python"), (Item("Code").TextContent, ((CodeElementViewModel)Item("Code")).LanguageText));
    });

    [Fact]
    public void ADelete_IsAskedEvenAfterAcceptAll_AndACardThatChangedMeanwhile_IsLeftAlone() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("Clean up", async desk =>
        {
            AgentPad pad = await desk.ReadAsync(default);
            AgentCard plan = Find(pad, "Plan"), shop = Find(pad, "Shop");
            Assert.True(await ChangeAsync(desk, AgentAction.Color, p => p.With(plan with { Color = "red" }), plan.Id));
            Assert.False(await ChangeAsync(desk, AgentAction.Delete, p => p with { Cards = p.Cards.Remove(shop) }));
        });

        await QuestionAsync();
        Card.AcceptAllCommand.Execute(null);
        AgentQuestion delete = await QuestionAsync("Delete");
        Assert.True(delete.IsDelete);
        Item("Shop").TextContent = "[ ] Milk\n[ ] Bread";
        Card.AcceptCommand.Execute(null);
        await asked;

        Assert.NotNull(Item("Plan").Model.BackgroundColor);
        Assert.Equal("[ ] Milk\n[ ] Bread", Item("Shop").TextContent);
        Assert.Contains("changed meanwhile", Card.Turns[0].Steps[1].Line, StringComparison.Ordinal);
    });

    [Fact]
    public void WhenAnotherPadIsOpened_TheAgentStops_AndTheCardSaysSo() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("Delete it", async desk =>
        {
            AgentCard plan = Find(await desk.ReadAsync(default), "Plan");
            await ChangeAsync(desk, AgentAction.Delete, p => p with { Cards = p.Cards.Remove(plan) });
        }, wait: false);
        await QuestionAsync();

        await _h.Main.OpenPadAsync(_other.Id);
        await asked;
        await UntilAsync(async () => ChatElementCore.Load((await _h.Items.GetByIdAsync(_id))!.TextContent).Data.Turns[0].Stopped);
        await _h.Main.OpenPadAsync(_pad.Id);

        Assert.Contains("closed", Card.Turns[0].Status, StringComparison.Ordinal);
        Assert.Contains(_h.Board.Items, i => i.Title == "Plan");
    });

    [Theory]
    [InlineData(@"D:\models\Maswadda Functions 1.7B")]
    [InlineData(@"D:\models\Qwen3-8B-Q4_K_M.gguf")]
    [InlineData(null)]
    public void WhicheverModelIsChosen_ADeleteIsAskedAfterAcceptAll(string? model) => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Card.ModelChoice.Choose(model);
        Task asked = AskAsync("Clean up", async desk =>
        {
            AgentPad pad = await desk.ReadAsync(default);
            AgentCard plan = Find(pad, "Plan"), shop = Find(pad, "Shop");
            Assert.True(await ChangeAsync(desk, AgentAction.Color, p => p.With(plan with { Color = "red" }), plan.Id));
            Assert.False(await ChangeAsync(desk, AgentAction.Delete, p => p with { Cards = p.Cards.Remove(shop) }));
        });
        await QuestionAsync();
        Card.AcceptAllCommand.Execute(null);
        Assert.True((await QuestionAsync("Delete")).IsDelete);
        Card.SkipCommand.Execute(null);
        await asked;
        Assert.Equal(model, _agent.Request!.ModelPath);
        Assert.Contains(_h.Board.Items, i => i.Title == "Shop");
    });

    [Fact]
    public void TheAgentAndTheChat_KeepAModelEach_AndTheAgentFollowsTheChatUntilThen() => OnPad(async () =>
    {
        Card.ModelChoice.Choose(@"D:\models\Big");
        Card.ToggleAgentCommand.Execute(null);
        Assert.Null(Card.ModelChoice.SelectedPath);
        await AskAsync("Hi", _ => Task.CompletedTask);
        Assert.Equal(@"D:\models\Big", _agent.Request!.ModelPath);

        Card.ModelChoice.Choose(@"D:\models\Small");
        ChatElementData kept = ChatElementCore.Load(Card.TextContent).Data;
        Assert.Equal((@"D:\models\Big", @"D:\models\Small"), (kept.ModelPath, kept.AgentModelPath));
        await UntilAsync(() => Task.FromResult(_models.Kept.LastOrDefault() == @"D:\models\Small"));
        Card.ToggleAgentCommand.Execute(null);
        Assert.Equal(@"D:\models\Big", Card.ModelChoice.SelectedPath);
        await UntilAsync(() => Task.FromResult(_models.Kept.LastOrDefault() == @"D:\models\Big")); // the switch frees the other one

        await _h.Main.OpenPadAsync(_other.Id);
        await _h.Main.OpenPadAsync(_pad.Id);
        Assert.Equal(@"D:\models\Big", Card.ModelChoice.SelectedPath);
        Card.ToggleAgentCommand.Execute(null);
        Assert.Equal(@"D:\models\Small", Card.ModelChoice.SelectedPath);

        // The agent's model from Settings goes before the chat's.
        Card.ModelChoice.Choose(null);
        await _h.Settings.SaveAsync(Maswadda.Application.Models.ModelSlotBindings.With(_h.Settings.Current, Maswadda.Application.Models.ModelSlotBindings.PadAgent, @"D:\models\Own"));
        await AskAsync("Hi", _ => Task.CompletedTask);
        Assert.Null(_agent.Request!.ModelPath);
    });

    private static AgentCard Find(AgentPad pad, string title) => pad.Cards.Single(c => c.Title == title);

    // Asks and makes the change, as the tools do; false when it was refused or not made.
    private static async Task<bool> ChangeAsync(IPadAgentDesk desk, AgentAction action, Func<AgentPad, AgentPad> make, params Guid[] named)
    {
        CancellationToken ct = ((FakeAgent.Desk)desk).Token;
        AgentPad before = await desk.ReadAsync(ct), after = make(before);
        var change = new AgentChange(action, before, after, [.. named.Select(id => after.Find(id)!)]);
        return await desk.AskAsync(change, ct) && await desk.ApplyAsync(change, ct) is null;
    }

    private async Task AskAsync(string question, Func<IPadAgentDesk, Task> work, bool wait = true)
    {
        _agent.Work = work;
        ChatElementViewModel card = Card;
        card.Draft = question;
        card.SendCommand.Execute(null);
        await _agent.Done.Task.WaitAsync(TimeSpan.FromSeconds(90));
        if (wait)
        {
            await UntilAsync(() => Task.FromResult(!card.IsAnswering));
        }
    }

    private async Task<AgentQuestion> QuestionAsync(string starts = "", ChatElementViewModel? of = null)
    {
        ChatElementViewModel card = of ?? Card;
        await UntilAsync(() => Task.FromResult(card.Agent?.Question?.Title.StartsWith(starts, StringComparison.Ordinal) == true || _agent.Done.Task.IsFaulted));
        if (_agent.Done.Task.IsFaulted)
        {
            await _agent.Done.Task;
        }

        return card.Agent!.Question!;
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        for (int i = 0; i < 1000 && !await done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(await done());
    }

    private CanvasItemViewModel Item(string title) => _h.Board.Items.Single(i => i.Title == title);

    private async Task<CanvasItem> AddAsync(string title, CanvasItemType type, string? text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        return item;
    }

    private sealed class FakeAgent : IPadAgentPort
    {
        public Func<IPadAgentDesk, Task> Work { get; set; } = _ => Task.CompletedTask;

        public TaskCompletionSource Done { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PadAgentRequest? Request { get; private set; }

        public IReadOnlyList<AgentFound> Elsewhere { get; set; } = [];

        public async Task<AiResult<PadAgentReply>> RunAsync(PadAgentRequest request, IPadAgentDesk desk, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Request = request;
            if (Done.Task.IsCompleted)
            {
                Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            try
            {
                await Work(new Desk(desk, ct));
                Done.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                Done.TrySetResult();
                throw;
            }
            catch (Exception ex)
            {
                Done.TrySetException(ex);
            }

            return AiResult<PadAgentReply>.Ok(new PadAgentReply("Done.", null, null, []) { Elsewhere = Elsewhere });
        }

        /// <summary>The card's desk, with the token of the request.</summary>
        public sealed class Desk(IPadAgentDesk desk, CancellationToken token) : IPadAgentDesk
        {
            public CancellationToken Token => token;

            public Task<AgentPad> ReadAsync(CancellationToken ct) => desk.ReadAsync(ct);

            public Task<bool> AskAsync(AgentChange change, CancellationToken ct) => desk.AskAsync(change, ct);

            public Task<string?> ApplyAsync(AgentChange change, CancellationToken ct) => desk.ApplyAsync(change, ct);

            public void Report(string? stage) => desk.Report(stage);
        }
    }

    private sealed class Loaded : IModelLeaseManagerPort
    {
        public System.Collections.Concurrent.ConcurrentQueue<string?> Kept { get; } = new();

        public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels() => [];

        public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task UnloadAllModelsAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task UnloadOtherTextModelsAsync(string? modelPath, CancellationToken ct = default)
        {
            Kept.Enqueue(modelPath);
            return Task.CompletedTask;
        }
    }

    private sealed class NoChat : IChatCardPort
    {
        public Task<AiResult<ChatCardReply>> ReplyAsync(ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
