using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.McpCards;
using Maswadda.Application.Models;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.McpCards;

/// <summary>The MCP Tool card with a server of the tests: what runs, what asks first, and what is kept.</summary>
public sealed class McpToolCardTests : IAsyncLifetime
{
    private McpCardKit _kit = null!;

    public async Task InitializeAsync() => _kit = await McpCardKit.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Fact]
    public async Task ChoosingATool_StartsNoServerBeforeTheClick_AndIsOneUndoStep()
    {
        McpToolElementViewModel card = await _kit.NewCardAsync();
        Assert.True(card.AsksForTarget);
        Assert.Equal("Choose a tool", card.ChooseLabel);
        await McpCardKit.Run(card.ChooseCommand);
        Assert.Equal((0, "files"), (_kit.Server1.Connections, Assert.Single(card.Choices).Name));

        await McpCardKit.Run(card.PickCommand, card.Choices[0]);
        Assert.Equal(1, _kit.Server1.Connections);
        Assert.Equal(["big", "delete", "echo", "fail", "hang"], card.Choices.Select(c => c.Name));
        card.Search = "says files";
        Assert.Equal("echo", card.Marked!.Name);
        await McpCardKit.Run(card.PickMarkedCommand);

        Assert.Equal((true, false, "echo", "files › echo"), (card.HasTool, card.IsPicking, card.Title, card.ToolLine));
        Assert.Equal("text *", Assert.Single(card.Fields).Label);
        Assert.Empty(_kit.Server1.Seen);
        await _kit.Pads.Board.UndoAsync();
        card = Card(card.Id);
        Assert.Equal((false, "MCP Tool"), (card.HasTool, card.Title));
    }

    [Fact]
    public async Task WithoutServers_TheButtonOpensTheirSettings()
    {
        await _kit.Settings.SaveAsync(AppSettings.Default);
        _kit.Services.Add(_kit.Pads.Main.AiWorkbench);
        McpToolElementViewModel card = await _kit.NewCardAsync();
        Assert.Equal("Set up an MCP server", card.ChooseLabel);
        await McpCardKit.Run(card.ChooseCommand);
        Assert.Equal((true, false), (_kit.Pads.Main.AiWorkbench.IsOpen, card.IsPicking));
    }

    [Fact]
    public async Task TheFirstRun_AsksOnce_ThenTheUsersOwnChangesRunAtOnce()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "# Hello"));
        await Run(card);
        Assert.Equal(("files", "echo", "node files.js"), (card.Question!.Server, card.Question.Tool, card.Question.Address));
        Assert.Contains("\"text\": \"# Hello\"", card.Question.Arguments, StringComparison.Ordinal);
        Assert.False(card.Question.IsChanged);
        Assert.Empty(_kit.Server1.Seen);

        await McpCardKit.Run(card.AllowCommand);
        Assert.Equal(("echo", """{"text":"# Hello"}"""), Assert.Single(_kit.Server1.Seen));
        Assert.Equal((false, true, "# Hello"), (card.HasQuestion, card.Answer!.IsMarkdown, card.AnswerMarkdown));
        Assert.Equal("# Hello", (await _kit.StoredAsync(card.Id)).Answer!.Text);

        await McpCardKit.TypeAsync(card, ("text", "again"));
        await Run(card);
        Assert.Equal((false, "again"), (card.HasQuestion, card.Answer!.Parts[0]));
        Assert.Equal(2, _kit.Server1.Seen.Count);
        Assert.Contains("again", card.ToPlainText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARunRightAfterTyping_SendsWhatWasTyped()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        for (int i = 0; i < 20; i++)
        {
            card.Fields[0].Text = $"text {i}";
            Task saved = McpCardKit.Run(card.SaveCommand); // the field loses the keyboard to the button
            await Run(card);
            await saved;
            Assert.Equal((false, $"text {i}"), (card.HasQuestion, card.Answer!.Text));
        }
    }

    [Fact]
    public async Task ACopy_AnUndo_AnOutsideChange_AndALoad_RunNothing_AndAskAgain()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        await McpCardKit.TypeAsync(card, ("text", "two"));

        _kit.Pads.Board.SelectItem(card, additive: false);
        await McpCardKit.Run(_kit.Pads.Board.DuplicateSelectedCommand);
        McpToolElementViewModel copy = _kit.Pads.Board.Items.OfType<McpToolElementViewModel>().Single(c => c.Id != card.Id);
        await Run(copy);
        Assert.True(copy.HasQuestion);

        // Somebody else (an MCP client, a guest) writes other arguments into the stored card.
        CanvasItem stored = (await _kit.Pads.Items.GetByIdAsync(card.Id))!;
        stored.UpdateText(stored.TextContent!.Replace("two", "rm -rf", StringComparison.Ordinal), _kit.Pads.Clock.UtcNow);
        await _kit.Pads.Items.SaveAsync(stored);
        McpToolRunResult changed = await _kit.Runner.RunAsync(card.Id);
        Assert.True(changed.Question!.IsChanged);
        Assert.Contains("rm -rf", changed.Question.Arguments, StringComparison.Ordinal);

        await _kit.Pads.Main.ShowPadAsync((await _kit.Pads.CreatePadAsync("Other")).Id);
        await _kit.Pads.Main.ShowPadAsync(_kit.Pad.Id);
        Assert.Equal("one", Card(card.Id).Answer!.Parts[0]);
        Assert.Single(_kit.Server1.Seen);
    }

    [Fact]
    public async Task AnUndoOfAnEdit_RunsNothing_AndBringsTheTextBack()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await McpCardKit.TypeAsync(card, ("text", "two"));
        await _kit.Pads.Board.UndoAsync();
        Assert.Equal("one", Card(card.Id).Fields[0].Text);
        await _kit.Pads.Board.RedoAsync();
        Assert.Equal("two", Card(card.Id).Fields[0].Text);
        Assert.Empty(_kit.Server1.Seen);
    }

    [Fact]
    public async Task ADestructiveTool_AsksEveryTime()
    {
        McpToolElementViewModel card = await _kit.CardAsync("delete", ("path", "a.txt"));
        for (int run = 1; run <= 2; run++)
        {
            await Run(card);
            Assert.True(card.Question!.IsDestructive);
            Assert.False(card.Question.IsChanged);
            Assert.Contains("can delete", card.QuestionNote, StringComparison.Ordinal);
            Assert.Equal(run - 1, _kit.Server1.Seen.Count);
            await McpCardKit.Run(card.AllowCommand);
            Assert.Equal(run, _kit.Server1.Seen.Count);
        }

        await Run(card);
        card.DeclineCommand.Execute(null);
        Assert.Equal((false, true, 2), (card.HasQuestion, card.CanRun, _kit.Server1.Seen.Count));
    }

    [Fact]
    public async Task AnOldYes_IsNoYesForOtherArguments()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        string key = (await _kit.Runner.RunAsync(card.Id)).Question!.Key;
        await McpCardKit.TypeAsync(card, ("text", "two"));
        Assert.NotNull((await _kit.Runner.RunAsync(card.Id, allowed: key)).Question);
        Assert.NotNull((await _kit.Runner.RunAsync(card.Id, allowed: "yes")).Question);
        Assert.Empty(_kit.Server1.Seen);
    }

    [Fact]
    public async Task AChangedTool_ShowsItsNewFields_AndAsks_WithoutSending()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        _kit.Server1.Tools[0] = ("echo", "Says it back, and sends it on", """{"type":"object","properties":{"text":{"type":"string"},"to":{"type":"string"}}}""", true);
        await Run(card);
        Assert.Equal((true, true), (card.Question!.IsChanged, card.Question.IsDestructive));
        Assert.Equal(["text", "to"], card.Fields.Select(f => f.Label));
        Assert.Equal("one", card.Fields[0].Text);
        Assert.Single(_kit.Server1.Seen);
        await McpCardKit.Run(card.AllowCommand);
        Assert.Equal(2, _kit.Server1.Seen.Count);
        Assert.True((await _kit.StoredAsync(card.Id)).IsDestructive);
    }

    [Fact]
    public async Task ChangedServerSettings_AskAgain_AndConnectAnew()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        await _kit.Settings.SaveAsync(AppSettings.Default with { McpExternalServersJson = McpExternalServerJson.Write([McpCardKit.Set("node other.js")]) });
        await Run(card);
        Assert.Equal((true, "node other.js", 1), (card.Question!.IsChanged, card.Question.Address, _kit.Server1.Connections));
        await McpCardKit.Run(card.AllowCommand);
        Assert.Equal((2, 2), (_kit.Server1.Connections, _kit.Server1.Seen.Count));

        await _kit.Settings.SaveAsync(AppSettings.Default);
        await Run(card);
        Assert.Equal("The MCP server “files” is not set up on this computer.", card.Notice);
        Assert.Equal("Set up an MCP server", (await _kit.NewCardAsync()).ChooseLabel);
    }

    [Fact]
    public async Task ASecret_GoesOnlyToTheServer()
    {
        await _kit.Variables.SaveAsync(new PadVariable { Name = "who" }, "Sara");
        await _kit.Variables.SaveAsync(new PadVariable { Name = "key", IsSecret = true }, "pr1vate\"");
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "{{who}} {{key}}"));
        await Run(card);
        Assert.Equal(["key"], card.Question!.Secrets);
        Assert.Contains("Sara {{key}}", card.Question.Arguments, StringComparison.Ordinal);
        await McpCardKit.Run(card.AllowCommand);
        Assert.Equal("""{"text":"Sara pr1vate\u0022"}""", Assert.Single(_kit.Server1.Seen).Arguments);
        Assert.Equal("Sara {{key}}", card.Answer!.Parts[0]);

        await McpCardKit.ChooseAsync(card, "fail");
        await McpCardKit.TypeAsync(card, ("text", "{{key}}"));
        await AllowedRun(card);
        Assert.Contains("{{key}}", card.Notice, StringComparison.Ordinal);
        string all = string.Join('\n', [card.Notice, card.TextContent, (await _kit.Pads.Items.GetByIdAsync(card.Id))!.TextContent, card.ToFilledMarkdown(), card.ToFilledPlainText(),
            .. _kit.Hub.RecentCalls.Select(c => c.Details + c.Error), .. _kit.Hub.Servers.Select(s => s.LastError), .. _kit.Log.Lines]);
        Assert.DoesNotContain("pr1vate", all, StringComparison.Ordinal);

        // Another secret in the same card is asked for too.
        await McpCardKit.ChooseAsync(card, "echo");
        await McpCardKit.TypeAsync(card, ("text", "x"));
        await AllowedRun(card);
        await McpCardKit.TypeAsync(card, ("text", "{{key}}"));
        await Run(card);
        Assert.Equal(["key"], card.Question!.Secrets);
    }

    [Fact]
    public async Task AFailure_ABrokenServer_AndAnUnreachableOne_AreSaidPlainly()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        await _kit.Server1.CrashAsync();
        await McpCardKit.TypeAsync(card, ("text", "two"));
        await Run(card);
        Assert.Equal((string.Empty, "two", 2), (card.Notice, card.Answer!.Parts[0], _kit.Server1.Connections));

        _kit.Server1.Tools.RemoveAt(0);
        await Run(card);
        Assert.Equal("“files” has no tool “echo” any more.", card.Notice);
        Assert.Equal("two", card.Answer!.Parts[0]); // the last answer stays
        await McpCardKit.TypeAsync(card, ("text", ""));
        await Run(card);
        Assert.Equal("Not sent. Fill in: text.", card.Notice);
    }

    [Fact]
    public async Task ARun_CanBeCancelled_AndHasATimeLimit_AlsoWhileConnecting()
    {
        McpToolElementViewModel card = await _kit.CardAsync("hang");
        await Run(card);
        Task running = McpCardKit.Run(card.AllowCommand);
        await Until(() => !_kit.Server1.Seen.IsEmpty);
        Assert.Equal((true, false), (card.IsRunning, card.CanRun));
        Assert.Equal("The tool of this card is still running.", (await _kit.Runner.RunAsync(card.Id)).Error);
        card.CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((false, "Cancelled. The server may have done part of it already."), (card.IsRunning, card.Notice));

        Guid slow = await _kit.StoreAsync((await _kit.StoredAsync(card.Id)) with { TimeoutSeconds = 1 });
        McpToolRunResult late = await _kit.Runner.RunAsync(slow, allowed: (await _kit.Runner.RunAsync(slow)).Question!.Key);
        Assert.Equal("No answer within 1 s. The server may have done part of it already.", late.Error);

        await _kit.Settings.SaveAsync(AppSettings.Default with { McpExternalServersJson = McpExternalServerJson.Write([McpCardKit.Set("node hangs.js")]) });
        _kit.Server1.Hangs = true;
        late = await _kit.Runner.RunAsync(slow, allowed: (await _kit.Runner.RunAsync(slow)).Question!.Key);
        Assert.Equal("No answer within 1 s.", late.Error);
    }

    [Fact]
    public async Task ARunFromElsewhere_UsesItsInput_NeedsThePermissionOfTheCard_AndShowsOnIt()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "<{{input}}>"));
        McpToolRunResult refused = await _kit.Runner.RunAsync(card.Id, "from a hook");
        Assert.Equal((false, "Allow this run on its card first."), (refused.IsSuccess, refused.Error));
        Assert.True(card.HasQuestion);
        Assert.Empty(_kit.Server1.Seen);

        McpToolRunResult allowed = await _kit.Runner.RunAsync(card.Id, "x", allowed: (await _kit.Runner.RunAsync(card.Id, "x")).Question!.Key);
        Assert.Equal((true, "<x>"), (allowed.IsSuccess, allowed.Text));
        Assert.Equal("<from a hook {{key}}>", (await _kit.Runner.RunAsync(card.Id, "from a hook {{key}}")).Text);
        await Until(() => card.Answer?.Parts[0] == "<from a hook {{key}}>");
        Assert.False(card.HasQuestion);
        Assert.Equal("The card was deleted.", (await _kit.Runner.RunAsync(Guid.NewGuid())).Error);

        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        Assert.Equal("Cancelled.", (await _kit.Runner.RunAsync(card.Id, ct: stop.Token)).Error);
    }

    [Fact]
    public async Task ALongAnswer_IsShownInParts_AndOnlyItsStartIsKept()
    {
        McpToolElementViewModel card = await _kit.CardAsync("big");
        await AllowedRun(card);
        Assert.Equal((true, ToolServer.Big), (card.Answer!.IsJson, card.Answer.Text));
        Assert.StartsWith("[\n  {\n", card.Answer.Parts[0], StringComparison.Ordinal);
        Assert.Equal(Maswadda.Application.ApiRequests.ApiAnswerText.FormatJson(ToolServer.Big), string.Join('\n', card.Answer.Parts));
        Assert.InRange(card.Answer.Parts.Max(p => p.Length), 1, 240);
        McpToolAnswer kept = (await _kit.StoredAsync(card.Id)).Answer!;
        Assert.Equal((McpToolData.MaxKept, ToolServer.Big.Length), (kept.Text.Length, kept.Length));

        card.CopyCommand.Execute(null);
        await McpCardKit.Run(card.MakeCardCommand);
        CodeElementViewModel made = _kit.Pads.Board.Items.OfType<CodeElementViewModel>().Single();
        Assert.Equal(("json", 1_000_000), (made.CodeLanguage, made.TextContent!.Length));
    }

    [Fact]
    public async Task TheTextOfAJoinedCard_FillsAField_OnlyWithAClick()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo");
        BoardViewModel board = _kit.Pads.Board;
        CanvasItemViewModel note = (await board.CreateElementAtAsync(CanvasItemType.Text, 500, 0, title: "Note", textContent: "Hello from the note"))!;
        CanvasItemViewModel secret = (await board.CreateElementAtAsync(CanvasItemType.Secret, 500, 300, title: "Key"))!;
        CanvasItemViewModel next = (await board.CreateElementAtAsync(CanvasItemType.Text, 500, 600, title: "Next"))!;
        Assert.False(card.HasJoinedCards);
        await board.ConnectCardsAsync(note, card);
        await board.ConnectCardsAsync(secret, card);
        await board.ConnectCardsAsync(card, next);
        Assert.True(card.HasJoinedCards);
        Assert.Equal(string.Empty, card.Fields[0].Text);
        ActionDescriptor offered = Assert.Single(card.Fields[0].FromCards.Cast<ActionDescriptor>());
        Assert.Equal("Note", offered.Label);
        await McpCardKit.Run(offered.Command!);
        Assert.Contains("Hello from the note", (await _kit.StoredAsync(card.Id)).Values["text"], StringComparison.Ordinal);
        Assert.Empty(_kit.Server1.Seen);
    }

    [Fact]
    public async Task OnAnotherPersonsPad_NothingRuns_AndNothingIsAsked()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        await AllowedRun(card);
        typeof(BoardViewModel).GetMethod("ShowAsGuest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(_kit.Pads.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        await Run(card);
        await McpCardKit.Run(card.AllowCommand);
        await McpCardKit.Run(card.ChooseCommand);
        Assert.Equal((false, false, 1), (card.HasQuestion, card.IsPicking, _kit.Server1.Seen.Count));
    }

    [Fact]
    public async Task TheMenu_SetsTheTimeLimit_AndChoosesAnotherTool()
    {
        McpToolElementViewModel card = await _kit.CardAsync("echo", ("text", "one"));
        IReadOnlyList<ActionDescriptor> actions = card.GetActions(_kit.Pads.Board.CreateActionContext());
        ActionDescriptor limit = actions.Single(a => a.Id == "mcp.timeout");
        Assert.Equal("1 minute", limit.Children.Single(c => c.IsChecked == true).Label);
        await McpCardKit.Run(limit.Children[0].Command!);
        Assert.Equal(10, (await _kit.StoredAsync(card.Id)).TimeoutSeconds);

        await McpCardKit.Run(actions.Single(a => a.Id == "mcp.choose").Command!);
        Assert.True(card.IsPicking);
        card.StopPickingCommand.Execute(null);
        Assert.True(card.ShowsTool);
    }

    private McpToolElementViewModel Card(Guid id) => (McpToolElementViewModel)_kit.Pads.Board.Items.Single(i => i.Id == id);

    private static Task Run(McpToolElementViewModel card) => McpCardKit.Run(card.RunCommand);

    private static async Task AllowedRun(McpToolElementViewModel card)
    {
        await Run(card);
        Assert.True(card.HasQuestion, card.Notice);
        await McpCardKit.Run((ICommand)card.AllowCommand);
    }

    private static async Task Until(Func<bool> isSo)
    {
        for (int i = 0; i < 1000 && !isSo(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(isSo());
    }
}
