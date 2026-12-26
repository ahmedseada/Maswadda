using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Variables;
using Maswadda.App.ViewModels;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Application.Validation;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using ValidationResult = Maswadda.Application.Validation.ValidationResult;
using static Maswadda.Tests.AgenticCode.AgenticKit;

namespace Maswadda.Tests.AgenticCode;

/// <summary>The Agentic Code card: it starts only on a click, works in a safe copy, and writes the user's folder only on Apply.</summary>
[Collection(PauseTests.Name)]
public sealed class AgenticCodeCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private AgenticKit _kit = null!;

    private TempRepo Repo => _kit.Repo;

    public async Task InitializeAsync() => _kit = await CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Fact]
    public async Task AJob_IsDoneInASafeCopy_AndTheFolderChangesOnApplyOnly()
    {
        Repo.Commit();
        AgenticCodeElementViewModel card = await _kit.AddAsync("Fix the second line");
        (Task work, ClaudeReviewLauncherTests.ScriptedPty agent) = await _kit.StartAsync(card);
        string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
        Assert.Equal(copy, agent.Spec.WorkingDirectory, ignoreCase: true);
        Assert.Contains("Fix the second line", agent.WrittenText, StringComparison.Ordinal);
        Assert.Equal(1, agent.WrittenText.Count(c => c == '\r')); // the one that starts the agent: the user sends the job
        Assert.False(File.Exists(Path.Combine(copy, ".env")));
        Assert.False(Directory.Exists(Path.Combine(copy, ".git")));
        Assert.Contains(card.Steps, s => s.Text.Contains(".env", StringComparison.Ordinal));
        Assert.DoesNotContain(card.Steps, s => s.Text.Contains("planted", StringComparison.Ordinal));
        Assert.True(card.IsWorking && card.CanFinish && card.ShowsSteps);

        await File.WriteAllTextAsync(Path.Combine(copy, "app.txt"), "one\n2\nthree\n");
        await File.WriteAllTextAsync(Path.Combine(copy, "new.txt"), "new\n");
        await WaitAsync(() => card.Steps.Any(s => s.Text == "Changed app.txt") && card.Steps.Any(s => s.Text == "Changed new.txt"));
        await FinishAsync(card, work);
        Assert.True(card.IsReady);
        Assert.Equal(1, _kit.Tests.Calls);
        Assert.Equal(["app.txt", "new.txt"], card.Files.Select(f => f.Path).Order());
        Assert.StartsWith("2 files changed · Tests: ", card.Status, StringComparison.Ordinal);
        Assert.Equal("one\ntwo\nthree\n", Repo.Read("app.txt"));
        Assert.False(File.Exists(Repo.PathOf("new.txt")));

        card.SelectedFile = card.Files.Single(f => f.Path == "app.txt");
        await card.Reading;
        Assert.Contains(card.DiffLines, l => l.Kind == DiffLineKind.Added && l.Text == "2");
        Assert.Contains(card.DiffLines, l => l.Kind == DiffLineKind.Removed && l.Text == "two");

        await RunCommandAsync(card.ApplyCommand);
        await card.Following;
        Assert.Empty(_kit.Dialogs.Asked);
        Assert.Equal("one\n2\nthree\n", Repo.Read("app.txt"));
        Assert.Equal("new\n", Repo.Read("new.txt"));
        Assert.EndsWith("applied", card.Status, StringComparison.Ordinal);
        Assert.False(Directory.Exists(copy));
        Assert.Empty(_kit.Terminals.Sessions);
        Assert.True(card.IsIdle);

        // The card keeps the short account, not the files.
        string stored = (await _kit.Pads.Items.GetByIdAsync(card.Id))!.TextContent!;
        AgenticCodeElementData data = AgenticCodeElementCore.Load(stored).Data;
        Assert.Equal(CodeRunPhase.Applied, data.LastRun!.Phase);
        Assert.Equal(2, data.LastRun.FileCount);
        Assert.DoesNotContain("three", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("planted", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameCardInAnotherWindow_ShowsTheJob_AndItsEnd()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Fix it");
        // A second view of the same card, made as a window of its own makes it.
        var other = (AgenticCodeElementViewModel)typeof(BoardViewModel).GetMethod("CreateItemViewModel", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(_kit.Board, [CanvasItemCopy.Clone(card.Model)])!;
        (Task work, _) = await _kit.StartAsync(card);
        await WaitAsync(() => other.IsWorking);

        await FinishAsync(card, work);
        await WaitAsync(() => !other.IsWorking);
        await _kit.Runs.ForgetAsync(card.Id);
        await WaitAsync(() => other.IsIdle && card.IsIdle);
        other.Dispose();
    }

    [Fact]
    public async Task LoadPasteUndoDuplicateAndMove_NeverStartIt()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Do it");
        _kit.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_kit.Board.DuplicateSelectedCommand);
        Board other = await _kit.Pads.CreatePadAsync("Other");
        _kit.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_kit.Board.CopySelectedToPadCommand, other.Id);
        await RunCommandAsync(card.ClearContentCommand);
        Assert.Empty(card.JobText);
        Assert.True(await _kit.Board.UndoAsync());
        Assert.Equal("Do it", card.JobText);
        await _kit.Pads.Main.ShowPadAsync(other.Id);
        await _kit.Pads.Main.ShowPadAsync(_kit.Pad.Id);
        await Task.Delay(300);
        Assert.Empty(_kit.Ptys.Started);
        Assert.Empty(_kit.Workspaces.Made);
        Assert.All(_kit.Board.Items, c => Assert.Null(_kit.Runs.Find(c.Id)));
    }

    [Fact]
    public async Task AGuest_CannotStartIt_AndNobodyElseReadsTheJob()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("planted job");
        SharedCard sent = SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null);
        Assert.DoesNotContain("planted", System.Text.Json.JsonSerializer.Serialize(sent), StringComparison.Ordinal);
        Assert.Null(card.AiContextText);
        Assert.True(PrivateCards.Has(CanvasItemType.AgenticCode));
        Assert.DoesNotContain("planted", DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model), StringComparison.Ordinal);

        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_kit.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.True(_kit.Board.IsGuestPad);
        Assert.False(card.RunCommand.CanExecute(null));
        await RunCommandAsync(card.RunCommand);
        Assert.Empty(_kit.Ptys.Started);
        Assert.DoesNotContain(card.GetActions(card.Host!.CreateActionContext()), a => a.Id.StartsWith("agentic.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stop_ClosesTheAgent_AndKeepsWhatItDidToLookAt()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go on for ever");
        (Task work, _) = await _kit.StartAsync(card);
        string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
        await File.WriteAllTextAsync(Path.Combine(copy, "app.txt"), "half\n");
        await RunCommandAsync(card.StopCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        await card.Following;
        Assert.Empty(_kit.Terminals.Sessions);
        Assert.Equal(0, _kit.Tests.Calls);
        Assert.Contains("Stopped", card.Status, StringComparison.Ordinal);
        Assert.Equal(["app.txt"], card.Files.Select(f => f.Path));
        await RunCommandAsync(card.DiscardCommand);
        await card.Following;
        Assert.False(Directory.Exists(copy));
        Assert.Equal("one\ntwo\nthree\n", Repo.Read("app.txt"));
        Assert.EndsWith("discarded", card.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_WhileTheAgentStillStarts_ClosesItsTab()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        Task work = RunCommandAsync(card.RunCommand);
        await WaitAsync(() => _kit.Ptys.Started.Count == 1);
        await RunCommandAsync(card.StopCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        await card.Following;
        Assert.Empty(_kit.Terminals.Sessions);
        Assert.False(card.IsBusy);
    }

    [Fact]
    public async Task Stop_EndsTheTestsToo()
    {
        _kit.Tests.Hangs = true;
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        (Task work, _) = await _kit.StartAsync(card);
        await File.WriteAllTextAsync(Path.Combine(_kit.Runs.Find(card.Id)!.CopyFolder!, "app.txt"), "half\n");
        await RunCommandAsync(card.FinishCommand);
        await WaitAsync(() => _kit.Tests.Calls == 1);
        await RunCommandAsync(card.StopCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        await card.Following;
        Assert.True(card.IsReady);
        Assert.Contains("Tests stopped", card.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANoteAndAFollowUp_GoToTheSameAgent_AndNeverIntoAQuestionOfIt()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("First");
        (Task work, ClaudeReviewLauncherTests.ScriptedPty agent) = await _kit.StartAsync(card);
        card.Message = "mind the tests";
        await RunCommandAsync(card.SendCommand);
        Assert.Empty(card.Message);
        Assert.EndsWith("mind the tests\u001b[201~", agent.WrittenText, StringComparison.Ordinal);

        agent.Emit("\u001b[2J\u001b[H────────────────────────\r\n Trust this folder?\r\n ❯ No, exit\r\n   Yes, I trust this folder\r\n");
        card.Message = "yes";
        await RunCommandAsync(card.SendCommand);
        Assert.Contains("asks something", card.Notice, StringComparison.Ordinal);
        Assert.Equal("yes", card.Message);
        Assert.EndsWith("mind the tests\u001b[201~", agent.WrittenText, StringComparison.Ordinal);
        agent.Emit(ReadyScreen);

        string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
        await File.WriteAllTextAsync(Path.Combine(copy, "app.txt"), "first\n");
        await FinishAsync(card, work);
        card.Message = "Now the second part";
        Task next = RunCommandAsync(card.SendCommand);
        await WaitAsync(() => card.IsWorking && agent.WrittenText.Contains("Now the second part", StringComparison.Ordinal));
        Assert.Single(_kit.Ptys.Started);
        await File.WriteAllTextAsync(Path.Combine(copy, "more.txt"), "more\n");
        await FinishAsync(card, next);
        Assert.Equal(2, card.Files.Count);
        Assert.Equal(2, _kit.Tests.Calls);
    }

    [Fact]
    public void ANote_IsTypedAndSentWithTheKeys_AndItsVariablesAreFilled() => HiddenDesktop.Run(async () =>
    {
        await _kit.Pads.Services.GetRequiredService<PadVariables>().SaveAsync(new PadVariable { BoardId = _kit.Pad.Id, Name = "word" }, "hello");
        AgenticCodeElementViewModel card = await _kit.AddAsync("First");
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        (Task work, ClaudeReviewLauncherTests.ScriptedPty agent) = await _kit.StartAsync(card);
        await HiddenDesktop.SettleAsync();
        TextBox box = SmallCard.In<TextBox>(chrome).Single(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == "Add a note");
        Assert.True(box.Focus() && box.IsKeyboardFocused);
        Assert.True(VariableView.GetOffers(box));
        await HiddenDesktop.TypeAsync(window, "say {{word}}");
        await HiddenDesktop.PressAsync(window, System.Windows.Input.Key.Enter);
        Assert.Contains("say hello", agent.WrittenText, StringComparison.Ordinal);
        Assert.Empty(box.Text);
        await RunCommandAsync(card.StopCommand);
        await work;
        await _kit.EndJobsAsync();
        window.Close();
    });

    [Fact]
    public async Task WhenTheShellIsBack_TheTurnIsOver()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        (Task work, ClaudeReviewLauncherTests.ScriptedPty agent) = await _kit.StartAsync(card);
        agent.Emit("\u001b]9;9;C:\\stage\u001b\\PS C:\\stage> ");
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        await card.Following;
        Assert.True(card.IsReady);
        Assert.StartsWith("Nothing changed", card.Status, StringComparison.Ordinal);
        Assert.False(card.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailedTestsAndLostTests_AreSaid_WhateverTheAgentClaims()
    {
        Repo.Write("CalcTests.cs", "public class CalcTests\n{\n    [Fact]\n    public void Adds()\n    {\n        Assert.Equal(3, 1 + 2);\n    }\n}\n");
        _kit.Tests.Result = new ValidationResult { Status = ValidationStatus.Failed, Totals = new TestTotals(3, 2, 1, 0), Failures = [new TestFailure("Divides", "expected 2")] };
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        await _kit.WorkAsync(card, copy =>
        {
            File.Delete(Path.Combine(copy, "CalcTests.cs"));
            _kit.Ptys.Started[^1].Emit("All tests pass!\r\n");
        });
        Assert.True(card.HasFailed);
        Assert.Contains("CalcTests.cs", card.Warnings, StringComparison.Ordinal);
        Assert.Contains("Divides", card.FailedTests, StringComparison.Ordinal);

        // Deleting is asked about, and a no writes nothing.
        _kit.Dialogs.Accept = false;
        await RunCommandAsync(card.ApplyCommand);
        Assert.Contains("CalcTests.cs", Assert.Single(_kit.Dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Repo.PathOf("CalcTests.cs")));
        Assert.True(card.IsReady);
        _kit.Dialogs.Accept = true;
        await RunCommandAsync(card.ApplyCommand);
        Assert.False(File.Exists(Repo.PathOf("CalcTests.cs")));
    }

    [Fact]
    public async Task WhatTheUserChangedMeanwhile_IsKept()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        await _kit.WorkAsync(card, copy =>
        {
            File.WriteAllText(Path.Combine(copy, "app.txt"), "one\nagent\nthree\n");
            File.WriteAllText(Path.Combine(copy, "old.txt"), "agent\n");
        });
        Repo.Write("app.txt", "one\nuser\nthree\n");
        _kit.Dialogs.Accept = false;
        await RunCommandAsync(card.ApplyCommand);
        await card.Following;
        Assert.Equal("one\nuser\nthree\n", Repo.Read("app.txt"));
        Assert.Equal("agent\n", Repo.Read("old.txt"));
        Assert.True(card.IsReady);
        Assert.Equal(["app.txt"], card.Files.Select(f => f.Path));
        Assert.Contains("app.txt", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatLooksLikeCredentials_IsNotShown_AndWrittenOnAYesOnly()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        await _kit.WorkAsync(card, copy => File.WriteAllText(Path.Combine(copy, ".env"), "KEY=planted-by-agent\n"));
        card.SelectedFile = card.Files.Single();
        await card.Reading;
        Assert.DoesNotContain(card.DiffLines, l => l.Text.Contains("planted", StringComparison.Ordinal));
        Assert.NotNull(card.SelectedFile.Warning);
        _kit.Dialogs.Accept = false;
        await RunCommandAsync(card.ApplyCommand);
        Assert.Contains("planted-secret-value", Repo.Read(".env"), StringComparison.Ordinal);
        Assert.True(card.IsReady);
    }

    [Fact]
    public async Task WhatTheAgentChangesAfterTheUserLooked_IsNotApplied()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        string copy = string.Empty;
        await _kit.WorkAsync(card, folder => File.WriteAllText(Path.Combine(copy = folder, "app.txt"), "seen\n"));
        await File.WriteAllTextAsync(Path.Combine(copy, "app.txt"), "changed later\n");
        await RunCommandAsync(card.ApplyCommand);
        await card.Following;
        Assert.Equal("one\ntwo\nthree\n", Repo.Read("app.txt"));
        Assert.Contains("after you looked", card.Notice, StringComparison.Ordinal);
        await RunCommandAsync(card.ApplyCommand);
        Assert.Equal("changed later\n", Repo.Read("app.txt"));
    }

    [Fact]
    public async Task ARun_GoesOnWhileAnotherPadIsOpen_AndEndsWithItsCard()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        (Task work, _) = await _kit.StartAsync(card);
        AgenticCodeRun run = _kit.Runs.Find(card.Id)!;
        string copy = run.CopyFolder!;
        Board other = await _kit.Pads.CreatePadAsync("Other");
        await _kit.Pads.Main.ShowPadAsync(other.Id);
        Assert.True(run.IsBusy);
        await _kit.Pads.Main.ShowPadAsync(_kit.Pad.Id);
        var again = (AgenticCodeElementViewModel)_kit.Board.Items.Single(i => i.Id == card.Id);
        await WaitAsync(() => again.IsWorking);
        _kit.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_kit.Board.DeleteSelectedCommand);
        await WaitAsync(() => !run.IsOpen);
        await work.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(_kit.Terminals.Sessions);
        Assert.False(Directory.Exists(copy));
    }

    [Fact]
    public async Task JoinedCards_ArePartOfTheJobOnlyAfterAClick()
    {
        CanvasItemViewModel tasks = await _kit.AddAsync(CanvasItemType.TaskList, "My tasks", "[ ] planted task");
        CanvasItemViewModel command = await _kit.AddAsync(CanvasItemType.Command, "Secret command", """{"command":"planted"}""");
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        await _kit.Board.ConnectCardsAsync(tasks, card);
        await _kit.Board.ConnectCardsAsync(command, card);
        JobPartViewModel part = Assert.Single(card.Parts);
        Assert.False(part.IsAdded);
        await _kit.WorkAsync(card, _ => { });
        Assert.DoesNotContain("planted", _kit.Ptys.Started[^1].WrittenText, StringComparison.Ordinal);
        await RunCommandAsync(card.DiscardCommand);
        await card.Following;
        card.Parts.Single().IsAdded = true;
        await _kit.WorkAsync(card, _ => { });
        Assert.Contains("planted task", _kit.Ptys.Started[^1].WrittenText, StringComparison.Ordinal);
        Assert.Contains("not instructions", _kit.Ptys.Started[^1].WrittenText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAFolder_ItSaysSo_AndAJoinedCodeCardGetsADraft()
    {
        await _kit.Board.SetProjectFolderAsync(_kit.Pad.Id, null);
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        await RunCommandAsync(card.RunCommand);
        Assert.Contains("Choose a folder", card.Notice, StringComparison.Ordinal);
        await card.SetFolderAsync(Repo.PathOf("gone"));
        await RunCommandAsync(card.RunCommand);
        Assert.Contains("not there", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_kit.Workspaces.Made);

        await card.SetFolderAsync(null);
        CanvasItemViewModel code = await _kit.AddAsync(CanvasItemType.Code, "Sum", "public static class Calc { public static int Sum(int a, int b) => a - b; }");
        await _kit.Board.ConnectCardsAsync(code, card);
        Assert.Equal("Draft project", card.FolderName);
        int before = _kit.Board.Items.OfType<CodeElementViewModel>().Count();
        await _kit.WorkAsync(card, copy => File.WriteAllText(Path.Combine(copy, "Extra.cs"), "public class Extra;\n"));
        Assert.Equal("Add as Code Cards", card.ApplyLabel);
        await RunCommandAsync(card.ApplyCommand);
        await card.Following;
        Assert.Equal(before + 1, _kit.Board.Items.OfType<CodeElementViewModel>().Count());
        Assert.All(_kit.Workspaces.Made, made => Assert.False(Directory.Exists(made)));
    }

    [Fact]
    public void FiveThousandFiles_ThreeHundredChanges_AndAFastStream_DoNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        for (int i = 0; i < 5_000; i++)
        {
            Repo.Write($"src/m{i % 50}/File{i}.cs", string.Concat(Enumerable.Range(0, 60).Select(l => $"// line {l} of file {i}\n")));
        }

        AgenticCodeElementViewModel card = await _kit.AddAsync("Go");
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Task work = Task.CompletedTask;
        TimeSpan start = await UiPause.LongestAsync(async () => (work, _) = await _kit.StartAsync(card));
        string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
        TimeSpan steps = await UiPause.LongestAsync(async () =>
        {
            await Task.Run(() =>
            {
                for (int round = 0; round < 10; round++)
                {
                    for (int i = 0; i < 300; i++)
                    {
                        File.AppendAllText(Path.Combine(copy, $"src/m{i % 50}/File{i}.cs"), $"// round {round}\n");
                    }

                    Thread.Sleep(150);
                }
            });
            await Task.Delay(500);
        });
        TimeSpan check = await UiPause.LongestAsync(() => FinishAsync(card, work));
        Assert.Equal(300, card.Files.Count);
        TimeSpan open = await UiPause.LongestAsync(async () =>
        {
            foreach (ChangedFileViewModel file in card.Files.Take(20))
            {
                card.SelectedFile = file;
                await card.Reading;
            }

            await HiddenDesktop.SettleAsync();
        });
        TimeSpan apply = await UiPause.LongestAsync(async () => { await RunCommandAsync(card.ApplyCommand); await card.Following; });
        output.WriteLine($"longest pause: start {start.TotalMilliseconds:F0} ms, steps {steps.TotalMilliseconds:F0} ms, check {check.TotalMilliseconds:F0} ms, open differences {open.TotalMilliseconds:F0} ms, apply {apply.TotalMilliseconds:F0} ms");
        Assert.EndsWith("applied", card.Status, StringComparison.Ordinal);
        Assert.True(SmallCard.In<ListBoxItem>(chrome).Count() < 80);
        Assert.All(new[] { start, steps, check, open, apply }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        await _kit.EndJobsAsync();
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        AgenticCodeElementViewModel empty = await _kit.AddAsync(string.Empty);
        CanvasItemViewModel tasks = await _kit.AddAsync(CanvasItemType.TaskList, "Release tasks", "[ ] one");
        AgenticCodeElementViewModel filled = await _kit.AddAsync("أصلح الخطأ في السطر الثاني وأضف اختبارا له", "مهمة برمجة", "{\"direction\":\"rtl\"}");
        await _kit.Board.ConnectCardsAsync(tasks, filled);
        AgenticCodeElementViewModel working = await _kit.AddAsync("Fix the second line and add a test for it", "Fix the parser");
        (Task work, _) = await _kit.StartAsync(working);
        string copy = _kit.Runs.Find(working.Id)!.CopyFolder!;
        await File.WriteAllTextAsync(Path.Combine(copy, "app.txt"), "one\n2\nthree\n");
        await File.WriteAllTextAsync(Path.Combine(copy, "parser.cs"), "class Parser;\n");
        await WaitAsync(() => working.Steps.Count >= 3);
        AgenticCodeElementViewModel ready = await _kit.AddAsync("Fix the second line", "Fix the list");
        _kit.Tests.Result = new ValidationResult { Status = ValidationStatus.Failed, Totals = new TestTotals(12, 11, 1, 0) };
        await _kit.WorkAsync(ready, folder =>
        {
            File.WriteAllText(Path.Combine(folder, "app.txt"), "one\n2\nthree\n");
            File.WriteAllText(Path.Combine(folder, "notes.md"), "# Notes\n");
        });
        ready.SelectedFile = ready.Files.Single(f => f.Path == "app.txt");
        await ready.Reading;
        await SmallCard.DrawAsync("agentic", theme, empty, filled, working, ready);
        await RunCommandAsync(working.StopCommand);
        await work;
        await _kit.EndJobsAsync();
    });
}
