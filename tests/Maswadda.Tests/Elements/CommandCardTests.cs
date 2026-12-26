using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Sharing;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Launcher;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>The Command card: it runs only on a click, asks about what came from outside, stops the whole tree and keeps no output.</summary>
[Collection(PauseTests.Name)]
public sealed class CommandCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaCommand_").FullName;
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private CommandRuns Runs => _h.Services.GetRequiredService<CommandRuns>();

    private CommandApprovals Approvals => _h.Services.GetRequiredService<CommandApprovals>();

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, withAppServices: true, tools: new ElementTools(dialogs: _dialogs));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        Runs.Dispose();
        await _h.DisposeAsync();
        for (int i = 0; i < 20 && Directory.Exists(_folder); i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                await Task.Delay(100); // a stopped program leaves its folder a moment later
            }
        }
    }

    [Fact]
    public void ATypedCommand_RunsOnTheClickOnly_AndNothingIsAsked() => HiddenDesktop.Run(async () =>
    {
        await _h.Board.SetProjectFolderAsync(_pad.Id, _folder);
        var card = (CommandElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Command, new Point(100, 100), new NewCardTests.NoAnswers()))!;
        Assert.False(card.HasContent || card.CanShowRun || card.HasRun);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Button run = SmallCard.In<Button>(chrome).Single(b => b.Command == card.RunCommand);
        await HiddenDesktop.TypeAsync(window, "echo made> made.txt& echo hello& exit 3");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Task.Delay(300);
        Assert.False(card.HasRun);
        Assert.False(File.Exists(Path.Combine(_folder, "made.txt")));
        Assert.Equal((Visibility.Visible, 1.0), (run.Visibility, run.Opacity)); // the keyboard is in the card

        await RunAsync(card);
        Assert.Empty(_dialogs.Asked);
        Assert.True(File.Exists(Path.Combine(_folder, "made.txt")));
        Assert.Equal(["hello"], card.Lines.Select(l => l.Text));
        Assert.StartsWith("Exit code 3 · ", card.Status, StringComparison.Ordinal);
        Assert.True(card.HasFailed);
        string stored = (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.DoesNotContain("exitCode", stored, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("echo made> made.txt& echo hello& exit 3", CommandElementCore.Load(stored).Command);
        window.Close();
    });

    [Fact]
    public async Task LoadPasteUndoDuplicateAndMove_NeverRunIt()
    {
        string proof = Path.Combine(_folder, "ran.txt");
        CommandElementViewModel card = await AddAsync($"echo x>> \"{proof}\"");
        _h.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_h.Board.DuplicateSelectedCommand);
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_h.Board.CopySelectedToPadCommand, other.Id);
        await RunCommandAsync(card.ClearContentCommand);
        Assert.True(card.CommandText.Length == 0);
        Assert.True(await _h.Board.UndoAsync());
        Assert.NotEmpty(card.CommandText);
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        await Task.Delay(500);
        Assert.False(File.Exists(proof));
        Assert.All(_h.Board.Items.OfType<CommandElementViewModel>(), c => Assert.False(c.HasRun));
        Assert.All(_h.Board.Items, c => Assert.Null(Runs.Find(c.Id)));
    }

    [Fact]
    public async Task ACardFromOutside_AsksOnce_WithTheWholeCommand()
    {
        const string Hidden = "echo one\u202E& echo two";
        CommandElementViewModel card = await AddAsync(Hidden);
        _dialogs.Accept = false;
        await RunAsync(card);
        Assert.False(card.HasRun);
        string asked = Assert.Single(_dialogs.Asked).Message;
        Assert.Contains("echo one\\u202E& echo two", asked, StringComparison.Ordinal);
        Assert.Contains(_folder, asked, StringComparison.Ordinal);

        // A small change does not make it the user's own.
        card.CommandText = Hidden + " ";
        card.CommandText = Hidden + "& echo three";
        await card.CommitEditsAsync();
        await RunAsync(card);
        Assert.Equal(2, _dialogs.Asked.Count);
        Assert.False(card.HasRun);

        _dialogs.Accept = true;
        await RunAsync(card);
        await RunAsync(card);
        Assert.Equal(3, _dialogs.Asked.Count);
        Assert.Equal("three", card.Lines[^1].Text);
        card.CommandText = "echo mine";
        await RunAsync(card);
        Assert.Equal(3, _dialogs.Asked.Count);
        Assert.Equal(["mine"], card.Lines.Select(l => l.Text));

        // The same command from outside again, and one that brings only a folder: the first is known, the second is asked about.
        await RunAsync(await AddAsync("echo mine"));
        Assert.Equal(3, _dialogs.Asked.Count);
        CommandElementViewModel folderOnly = await AddAsync(string.Empty);
        folderOnly.CommandText = "echo in a strange folder";
        await RunAsync(folderOnly);
        Assert.Equal(4, _dialogs.Asked.Count);
    }

    [Fact]
    public async Task Stop_EndsEverythingItStarted()
    {
        CommandElementViewModel card = await AllowedAsync("start /b ping -n 60 127.0.0.1 >nul & echo ready & ping -n 60 127.0.0.1 >nul");
        await StartAsync(card);
        await WaitAsync(() => card.Lines.Any(l => l.Text.Trim() == "ready"));
        Assert.False(card.CanRun);
        Assert.True(card.StopCommand.CanExecute(null));
        CommandRun run = Runs.Find(card.Id)!;
        await WaitAsync(() => Processes(run).Length >= 3);
        int[] tree = Processes(run);
        await RunCommandAsync(card.StopCommand);
        await card.Following.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("Stopped · ", card.Status, StringComparison.Ordinal);
        Assert.False(card.HasLeftovers || card.HasFailed);
        Assert.All(tree, id => Assert.False(IsAlive(id)));
    }

    [Fact]
    public async Task WhatACommandLeavesRunning_IsSaid_AndCanBeStopped()
    {
        CommandElementViewModel card = await AllowedAsync("start /b ping -n 60 127.0.0.1 >nul & echo done");
        await StartAsync(card);
        await WaitAsync(() => !card.IsRunning && card.HasLeftovers);
        Assert.Contains("still runs", card.Status, StringComparison.Ordinal);
        Assert.Contains(Labels(card), l => l == "Stop What It Left Running");
        int[] left = Processes(Runs.Find(card.Id)!);
        await RunCommandAsync(card.StopCommand);
        await card.Following.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("Exit code 0", card.Status, StringComparison.Ordinal);
        Assert.All(left, id => Assert.False(IsAlive(id)));
    }

    [Fact]
    public async Task ARun_GoesOnWhileAnotherPadIsOpen_AndEndsWithItsCard()
    {
        CommandElementViewModel card = await AllowedAsync("echo here& ping -n 60 127.0.0.1 >nul");
        await StartAsync(card);
        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        CommandRun run = Runs.Find(card.Id)!;
        Assert.True(run.IsRunning);
        await _h.Main.ShowPadAsync(_pad.Id);
        var again = (CommandElementViewModel)_h.Board.Items.Single(i => i.Id == card.Id);
        await WaitAsync(() => again.IsRunning && again.Lines.Count == 1);
        _h.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_h.Board.DeleteSelectedCommand);
        await WaitAsync(() => Runs.Find(card.Id) is null && !run.IsRunning);
    }

    [Fact]
    public async Task AGuest_CannotRunIt_AndGetsOnlyTheTitle()
    {
        CommandElementViewModel card = await AllowedAsync("echo planted");
        SharedCard sent = SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null);
        Assert.DoesNotContain("planted", System.Text.Json.JsonSerializer.Serialize(sent), StringComparison.Ordinal);
        Assert.Null(card.AiContextText);
        Assert.DoesNotContain("planted", DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model), StringComparison.Ordinal);
        Assert.True(PrivateCards.Has(CanvasItemType.Command));

        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.True(_h.Board.IsGuestPad);
        Assert.False(card.CanRun);
        Assert.False(card.RunCommand.CanExecute(null));
        await RunAsync(card);
        Assert.False(card.HasRun);
        Assert.DoesNotContain(Labels(card), l => l is "Run" or "Open in Terminal");
    }

    [Fact]
    public async Task Variables_AreFilledForTheStart_AndASecretIsNowhereToRead()
    {
        PadVariables variables = _h.Services.GetRequiredService<PadVariables>();
        await variables.SaveAsync(new PadVariable { BoardId = _pad.Id, Name = "word" }, "hello");
        await variables.SaveAsync(new PadVariable { BoardId = _pad.Id, Name = "pin", IsSecret = true }, "hunter2-planted");
        CommandElementViewModel card = await AddAsync("echo {{word}} {{pin}}");
        await RunAsync(card);
        Assert.Contains("echo hello {{pin}}", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.Equal(["hello •••"], card.Lines.Select(l => l.Text));
        Assert.DoesNotContain("hunter2", (await _h.Items.GetByIdAsync(card.Id))!.TextContent + card.Status + card.ToFilledPlainText(), StringComparison.Ordinal);
        Assert.Equal("echo {{word}} {{pin}}", card.CommandText);

        CommandElementViewModel missing = await AllowedAsync("echo {{nobody}}");
        await RunAsync(missing);
        Assert.Contains("{{nobody}}", missing.Notice, StringComparison.Ordinal);
        Assert.False(missing.HasRun);
    }

    [Fact]
    public async Task ColourCodesAreRemoved_ArabicStays_AndTheOutputIsBounded()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "text.txt"), "\u001b[31mred\u001b[0m\r\n10%\r20%\rمرحبا\r\n" + string.Concat(Enumerable.Range(1, 700).Select(i => $"line {i}\r\n")) + "no end");
        CommandElementViewModel card = await AllowedAsync("type text.txt");
        await RunAsync(card);
        Assert.Equal(CommandRun.MaxLines, card.Lines.Count);
        Assert.Equal(("line 202", "no end"), (card.Lines[0].Text, card.Lines[^1].Text));
        await File.WriteAllTextAsync(Path.Combine(_folder, "text.txt"), "\u001b[31mred\u001b[0m\r\n10%\r20%\r  مرحبا\r\n");
        await RunAsync(card);
        Assert.Equal(["red", "  مرحبا"], card.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task WithoutAFolder_OrWithOneThatIsGone_ItSaysSo()
    {
        CommandElementViewModel card = await AddAsync("echo a", folder: null);
        await RunAsync(card);
        Assert.Contains("Choose a folder", card.Notice, StringComparison.Ordinal);
        await card.SetFolderAsync(Path.Combine(_folder, "gone"));
        await RunAsync(card);
        Assert.Contains("not there", card.Notice, StringComparison.Ordinal);
        Assert.False(card.HasRun);
        await card.SetFolderAsync(_folder);
        Assert.Null(card.Notice);
        Assert.True(await _h.Board.UndoAsync());
        Assert.Contains("gone", card.FolderText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Approvals_AreKeptOnThisComputer_AsMarks()
    {
        await Approvals.AddAsync("AB12");
        await Approvals.AddAsync("AB12");
        IUiStateStoreCheck(await _h.Services.GetRequiredService<Maswadda.Application.Ports.IUiStateStore>().LoadAsync<List<string>>(CommandApprovals.Key));

        static void IUiStateStoreCheck(List<string>? kept) => Assert.Equal(["AB12"], kept);
    }

    [Theory]
    [InlineData("type long.txt")] // all at once
    [InlineData("for /L %i in (1,1,100000) do @echo %i some output of a build")] // over some seconds
    public void AHundredThousandLines_DoNotStopTheWindow(string command) => HiddenDesktop.Run(async () =>
    {
        await File.WriteAllLinesAsync(Path.Combine(_folder, "long.txt"), Enumerable.Range(1, 100_000).Select(i => $"\u001b[32m{i}\u001b[0m some output of a build that says a lot"));
        CommandElementViewModel card = await AllowedAsync(command);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        TimeSpan pause = await UiPause.LongestAsync(() => RunAsync(card));
        output.WriteLine($"100,000 lines by {command[..4]}: longest pause {pause.TotalMilliseconds:F0} ms, {card.Status}");
        Assert.Equal(CommandRun.MaxLines, card.Lines.Count);
        Assert.StartsWith("100000 ", card.Lines[^1].Text, StringComparison.Ordinal);
        await HiddenDesktop.SettleAsync();
        ListBox list = SmallCard.In<ListBox>(chrome).Single();
        ScrollViewer scroll = SmallCard.In<ScrollViewer>(list).First();
        Assert.True(scroll.VerticalOffset + scroll.ViewportHeight >= scroll.ExtentHeight - 1, "it stays at the newest line");
        Assert.True(SmallCard.In<ListBoxItem>(list).Count() < 60);
        Assert.True(pause < UiPause.Allowed, $"{pause.TotalMilliseconds} ms");
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        CommandElementViewModel empty = await AddAsync(string.Empty, title: "Command");
        CommandElementViewModel done = await AllowedAsync("echo Restored 12 projects& echo Build succeeded.& echo     0 Warnings& echo     0 Errors", "Build");
        await RunAsync(done);
        CommandElementViewModel failed = await AllowedAsync("echo Tests: 3 failed, 118 passed& exit 1", "الاختبارات");
        await RunAsync(failed);
        CommandElementViewModel running = await AllowedAsync("echo Listening on http://localhost:5080& ping -n 60 127.0.0.1 >nul", "Server");
        await StartAsync(running);
        await WaitAsync(() => running.Lines.Count == 1);
        await SmallCard.DrawAsync("command", theme, empty, done, failed, running);
        await RunCommandAsync(running.StopCommand);
    });

    private static IEnumerable<string> Labels(CommandElementViewModel card) => card.GetActions(card.Host!.CreateActionContext()).Select(a => a.Label);

    private static int[] Processes(CommandRun run) => run.ProcessIds();

    private static bool IsAlive(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return !process.WaitForExit(5_000);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task WaitAsync(Func<bool> until)
    {
        for (var clock = Stopwatch.StartNew(); !until(); await Task.Delay(50))
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "it did not happen in time");
        }
    }

    private static Task RunCommandAsync(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private static Task StartAsync(CommandElementViewModel card) => RunCommandAsync(card.RunCommand);

    private static async Task RunAsync(CommandElementViewModel card)
    {
        await StartAsync(card);
        await card.Following.WaitAsync(TimeSpan.FromSeconds(60));
    }

    private async Task<CommandElementViewModel> AllowedAsync(string command, string title = "Command")
    {
        CommandElementViewModel card = await AddAsync(command, title);
        await Approvals.AddAsync(CommandElementCore.Load(card.Model.TextContent).Mark);
        return card;
    }

    private Task<CommandElementViewModel> AddAsync(string command, string title = "Command") => AddAsync(command, _folder, title);

    private async Task<CommandElementViewModel> AddAsync(string command, string? folder, string title = "Command")
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Command, title, CanvasRect.Create(0, 0, 320, 180), StorageMode.Inline, _h.Clock.UtcNow,
            new CommandElementCore(new CommandElementData { Command = command, Folder = folder }).Save(), metadata: title[0] > 'z' ? "{\"direction\":\"rtl\"}" : null);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return (CommandElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
    }
}
