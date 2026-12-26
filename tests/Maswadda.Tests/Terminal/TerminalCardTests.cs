using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.Terminal;
using Maswadda.App.Terminal.Native;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Terminal;

/// <summary>
/// The Terminal card: the panel's terminal on a pad. It starts only by a click, keeps the pad's hands off its keys, ends with its
/// card, and tells nobody what it shows. Real shells run only harmless commands in a temp folder.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class TerminalCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaTerminalCard_").FullName;
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly QuietPtyFactory _quiet = new();
    private readonly ShellProfileCatalog _catalog = new(new SystemShellEnvironment());
    private readonly SwitchedFactory _shells = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private TerminalCardSessions _sessions = null!;
    private TerminalSessionService _panel = null!;
    private bool _isDisposed;

    private FakeClipboardPort Clipboard => (FakeClipboardPort)_h.Services.GetRequiredService<IClipboardPort>();

    public async Task InitializeAsync()
    {
        _shells.Now = _quiet;
        _panel = new TerminalSessionService(_catalog, _quiet, _ => null);
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, tools: new ElementTools(dialogs: _dialogs), appServices: h =>
        {
            _sessions = new TerminalCardSessions(_catalog, _shells, h.Items, h.History, NullLogger<TerminalCardSessions>.Instance);
            return new DictionaryServiceProvider(h.Services).Add(_sessions).Add(_panel);
        });
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _sessions.Dispose();
        _panel.Dispose();
        await _h.DisposeAsync();
        for (int i = 0; i < 20 && Directory.Exists(_folder); i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                await Task.Delay(100); // an ended shell leaves its folder a moment later
            }
        }
    }

    // ---------------------------------------------------------------- when it runs

    [Fact]
    public void OnlyAClickOrEnterStartsIt_InThePadsFolder_WithTheSizeOfTheCard() => HiddenDesktop.Run(async () =>
    {
        await _h.Board.SetProjectFolderAsync(_pad.Id, _folder);
        TerminalElementViewModel card = await AddAsync();
        Stage at = await ShowAsync(card);
        Button start = at.StartButton;
        Assert.True(start.IsVisible);
        Assert.Contains("start", card.StartText, StringComparison.Ordinal);
        Assert.Empty(_quiet.All);

        start.Focus();
        Assert.True(start.IsKeyboardFocused);
        await at.Terminal.KeyAsync(Key.Enter);
        await Eventually.TrueAsync(() => _quiet.All.Count == 1);
        await Eventually.TrueAsync(() => at.View.Session is not null);
        await Eventually.TrueAsync(() => at.View.Session is not null && at.View.IsKeyboardFocused);
        QuietPtyFactory.Pty shell = Assert.Single(_quiet.All);
        Assert.Equal(_folder, shell.Spec.WorkingDirectory);
        Assert.Equal(at.View.ComputeGridSize()!.Value.Columns, shell.Columns);
        Assert.True(card.IsWaiting);
        Assert.False(start.IsVisible);

        shell.Show("\u001b[?25h\u001b[2J");
        await HiddenDesktop.SettleAsync();
        Assert.True(card.IsWaiting); // codes, and nothing to read yet
        shell.Show("ready> ");
        await Eventually.TrueAsync(() => !card.IsWaiting);

        // The card changes its size, the shell is told.
        int before = shell.Columns;
        Widen(card, -120);
        await HiddenDesktop.SettleAsync();
        await Eventually.TrueAsync(() => shell.Columns < before);
    });

    [Fact]
    public async Task LoadPasteUndoDuplicateAndCopy_NeverStartIt()
    {
        TerminalElementViewModel card = await AddAsync("""{"shell":"Cmd"}""");
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.CopySelectedToPadCommand, other.Id);
        await card.SetFolderAsync(_folder);
        Assert.True(await _h.Board.UndoAsync());
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        await Task.Delay(300);
        Assert.Equal(2, _h.Board.Items.OfType<TerminalElementViewModel>().Count());
        Assert.Empty(_quiet.All);
    }

    [Fact]
    public async Task ItRunsWhileAnotherPadIsOpen_AndEndsWithItsCard_ItsPadOrTheApp()
    {
        TerminalElementViewModel card = await AddAsync();
        TerminalElementViewModel second = await AddAsync();
        await RunAsync(card.StartCommand);
        await RunAsync(second.StartCommand);
        Assert.NotSame(card.Session, second.Session);
        TerminalSession session = card.Session!;
        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        Assert.True(session.IsRunning);
        await _h.Main.ShowPadAsync(_pad.Id);
        card = Card(card.Id);
        Assert.Same(session, card.Session);

        await DeleteAsync(card.Id);
        await Eventually.TrueAsync(() => _quiet.All[0].IsDisposed);
        Assert.Null(_sessions.Find(card.Id));
        Assert.True(await _h.Board.UndoAsync());
        card = Card(card.Id);
        Assert.False(card.IsStarted);
        Assert.Equal(2, _quiet.All.Count);
        await RunAsync(card.StartCommand);
        Assert.Equal(3, _quiet.All.Count);

        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.DeletePadAsync(_h.Main.Boards.Single(b => b.Id == _pad.Id));
        _pad = other;
        await Eventually.TrueAsync(() => _quiet.All.All(s => s.IsDisposed));

        await _h.Main.ShowPadAsync(other.Id);
        TerminalElementViewModel last = await AddAsync();
        await RunAsync(last.StartCommand);
        _sessions.Dispose();
        Assert.True(_quiet.All[^1].IsDisposed);
        await RunAsync(last.StartCommand);
        Assert.Equal(4, _quiet.All.Count); // nothing starts while the app closes
    }

    [Fact]
    public void AProgramLeftBehind_EndsWithTheCard() => HiddenDesktop.Run(async () =>
    {
        _shells.Now = new ConPtyTerminalFactory();
        TerminalElementViewModel card = await AddAsync("""{"shell":"Cmd","folder":FOLDER}""");
        await RunAsync(card.StartCommand);
        await PromptAsync(card);
        card.Session!.Write($"{LauncherTestFolder.TestProgram} terminal vt \"{Path.Combine(_folder, "in.txt")}\" \"1049\"\r");
        await UntilAsync(() => Text(card).Contains("READY"), () => Text(card));
        using Process shell = Process.GetProcessById(((PseudoConsoleProcess)_shells.Last!).ProcessId);
        Process[] all = [.. ((PseudoConsoleProcess)_shells.Last!).Job!.ProcessIds().Select(id => Process.GetProcessById(id))];
        Assert.True(all.Length >= 2);
        await DeleteAsync(card.Id);
        await Eventually.TrueAsync(() => all.All(p => p.HasExited));
    });

    // ---------------------------------------------------------------- the switch

    [Fact]
    public async Task TheSwitch_ListsTheShellsThatAreHere_AsksOnlyWhenAProgramRuns_AndKeepsTheChoice()
    {
        TerminalElementViewModel card = await AddAsync();
        await Eventually.TrueAsync(() => card.ShellChoices.Count == _catalog.Profiles.Count);
        Assert.Equal(_catalog.Profiles.Select(p => p.DisplayName), card.ShellChoices.Select(c => c.Label));
        Assert.Equal(_catalog.DefaultProfile!.ShortName, card.ShellName);
        ActionDescriptor cmd = card.ShellChoices.Single(c => c.Id == "terminal.shell.Cmd");
        await RunAsync(card.StartCommand);
        await RunAsync(cmd.Command!);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal(TerminalShellKind.Cmd, card.Session!.Profile.Kind);
        Assert.True(_quiet.All[0].IsDisposed);
        Assert.Equal("CMD", card.ShellName);
        Assert.Equal("Cmd", TerminalElementCore.Load((await _h.Items.GetByIdAsync(card.Id))!.TextContent).Data.Shell);

        card.Session.Write("ping\r");
        _dialogs.Accept = false;
        ActionDescriptor first = card.ShellChoices.First(c => c.Id != "terminal.shell.Cmd");
        await RunAsync(first.Command!);
        Assert.Single(_dialogs.Asked);
        Assert.Equal(2, _quiet.All.Count);
        Assert.Equal("CMD", card.ShellName);
        await RunAsync(card.ShellChoices.Single(c => c.Id == "terminal.shell.Cmd").Command!); // the one that is there
        Assert.Single(_dialogs.Asked);
        _dialogs.Accept = true;
        await RunAsync(first.Command!);
        Assert.Equal(3, _quiet.All.Count);
        Assert.NotEqual("CMD", card.ShellName);
    }

    [Theory]
    [InlineData("""{"shell":"C:\\Windows\\System32\\calc.exe","folder":"\\\\elsewhere\\share"}""")]
    [InlineData("""{"shell":"Cmd /c calc","folder":"C:\\a\" & calc"}""")]
    [InlineData("""{"shell":"1","folder":"file:///C:/Windows"}""")]
    [InlineData("""{"shell":"cmd","folder":"C:relative"}""")]
    public void AStoredTextFromOutside_IsAKnownShellAndAFolder_OrNothing(string stored)
    {
        TerminalElementData data = TerminalElementCore.Load(stored).Data;
        Assert.Null(data.Shell);
        Assert.Null(data.Folder);
        Assert.Equal(Enum.GetNames<TerminalShellKind>(), TerminalElementCore.Shells);
    }

    [Fact]
    public async Task ItsFolder_RestartAndPanel_AreInTheMenu()
    {
        TerminalElementViewModel card = await AddAsync();
        await card.SetFolderAsync(@"\\elsewhere\share");
        Assert.True(card.HasNotice);
        await card.SetFolderAsync(_folder);
        Assert.Empty(_quiet.All);
        await RunAsync(card.StartCommand);
        Assert.Equal(_folder, _quiet.All[0].Spec.WorkingDirectory);
        await RunAsync(card.StartCommand); // Restart
        Assert.Equal(2, _quiet.All.Count);
        Assert.True(_quiet.All[0].IsDisposed);

        _quiet.Last!.Show("one\r\ntwo");
        await RunAsync(card.CopyAllCommand);
        Assert.Contains("one", Clipboard.LastSetText, StringComparison.Ordinal);
        card.ClearScreenCommand.Execute(null);
        Assert.DoesNotContain("one", card.Session!.Buffer.GetScreenText(), StringComparison.Ordinal);
        card.OpenInPanelCommand.Execute(null);
        Assert.Equal(_folder, _panel.ActiveSession!.WorkingDirectory);
        Assert.True(card.Session.IsRunning);

        Directory.Delete(_folder);
        await RunAsync(card.StartCommand);
        Assert.Contains(_folder, card.Notice, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- keys, wheel and mouse

    [Fact]
    public void ItsKeysAreItsOwn_UntilCtrlBacktickOrAClickOnThePad() => HiddenDesktop.Run(async () =>
    {
        TerminalElementViewModel card = await AddAsync();
        Stage at = await StartedAsync(card);
        (Key Key, ModifierKeys Held, string Sent)[] keys =
        [
            (Key.Delete, ModifierKeys.None, "\u001b[3~"), (Key.Z, ModifierKeys.Control, "\u001a"), (Key.A, ModifierKeys.Control, "\u0001"),
            (Key.C, ModifierKeys.Control, "\u0003"), (Key.Tab, ModifierKeys.None, "\t"), (Key.Escape, ModifierKeys.None, "\u001b"),
            (Key.Up, ModifierKeys.None, "\u001b[A"), (Key.Left, ModifierKeys.None, "\u001b[D"), (Key.Space, ModifierKeys.Control, "\0"), (Key.Back, ModifierKeys.None, "\u007f")
        ];
        foreach ((Key key, ModifierKeys held, string sent) in keys)
        {
            at.PadKeys.Clear();
            await at.Terminal.KeyAsync(key, held);
            Assert.Equal((key, sent), (key, _quiet.Last!.TakeSent()));
            Assert.Empty(at.PadKeys);
        }

        await HiddenDesktop.TypeAsync(at.Window, " x");
        Assert.Equal(" x", _quiet.Last!.TakeSent());
        await at.Terminal.KeyAsync(Key.Oem3, ModifierKeys.Control);
        Assert.False(at.View.IsKeyboardFocused);
        Assert.Equal("", _quiet.Last!.TakeSent());
    });

    [Fact]
    public void TheWheel_ScrollsItOnlyWithTheKeyboard_AndTheMouseHitsTheCellAtEveryZoom() => HiddenDesktop.Run(async () =>
    {
        TerminalElementViewModel card = await AddAsync();
        Stage at = await StartedAsync(card);
        _quiet.Last!.Show(string.Concat(Enumerable.Range(1, 200).Select(i => $"line {i}\r\n")));
        await HiddenDesktop.SettleAsync();
        await at.Terminal.WheelAsync(at.Terminal.Cell(5, 5), 120);
        (int top, int end, _) = at.View.ScrollState;
        Assert.True(top < end);
        Assert.Equal(0, at.PadWheels);
        at.Pad.Focus();
        await at.Terminal.WheelAsync(at.Terminal.Cell(5, 5), 120);
        Assert.Equal((top, 1), (at.View.ScrollState.Top, at.PadWheels));

        at.View.Focus();
        at.View.ScrollToEnd();
        _quiet.Last!.Show("\u001b[?1000h\u001b[?1006h");
        foreach (double zoom in new[] { 0.35, 0.8, 1, 1.37, 2 })
        {
            at.Pad.LayoutTransform = new ScaleTransform(zoom, zoom);
            await HiddenDesktop.SettleAsync();
            _quiet.Last!.TakeSent();
            foreach ((int column, int row) in new[] { (0, 0), (17, 3), (30, 9) })
            {
                await at.Terminal.PressAsync(at.Terminal.Cell(column, row));
                await at.Terminal.ReleaseAsync(at.Terminal.Cell(column, row));
                Assert.Equal($"{zoom}: \u001b[<0;{column + 1};{row + 1}M\u001b[<0;{column + 1};{row + 1}m", $"{zoom}: {_quiet.Last!.TakeSent()}");
            }
        }
    });

    [Fact]
    public void ASecondViewOfTheCard_TakesTheTerminal_AndGivesItBack() => HiddenDesktop.Run(async () =>
    {
        TerminalElementViewModel card = await AddAsync();
        Stage at = await StartedAsync(card);
        at.View.TerminalFontSize = 17;
        var preview = new TerminalCardView { DataContext = card, Width = 300, Height = 200 };
        at.Row.Children.Add(preview);
        await HiddenDesktop.SettleAsync();
        Assert.Null(at.View.Session);
        Assert.Same(card.Session, preview.Terminal.View.Session);
        at.Row.Children.Remove(preview);
        await HiddenDesktop.SettleAsync();
        Assert.Same(card.Session, at.View.Session);
        Assert.Equal(17, at.View.TerminalFontSize);
    });

    private const string OwnProcess = "MASWADDA_TERMINAL_CARD_PAD";

    /// <summary>
    /// The real pad finds its converters only through an <c>Application</c>, and other tests count on there being none: so this test
    /// runs itself in a process of its own.
    /// </summary>
    [Fact]
    public async Task OnTheRealPad_TheWheelZoomsWithoutTheKeyboard_AndCtrlBacktickOrAClickGivesItBack()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) is not null)
        {
            HiddenDesktop.Run(UseRealPadAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(TerminalCardTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(OnTheRealPad_TheWheelZoomsWithoutTheKeyboard_AndCtrlBacktickOrAClickGivesItBack) })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = "1";
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await errors);
    }

    private async Task UseRealPadAsync()
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        TerminalElementViewModel card = await AddAsync();
        var pad = new SpatialCanvasControl { DataContext = _h.Board };
        var window = new Window { Content = pad, Left = 0, Top = 0, Width = 1000, Height = 700, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
        window.Show();
        window.Activate();
        await Eventually.TrueAsync(() => SmallCard.In<TerminalSurface>(pad).Any());
        await RunAsync(card.StartCommand);
        var at = new TerminalStage(window, SmallCard.In<TerminalSurface>(pad).First());
        await Eventually.TrueAsync(() => at.View.Session is not null && at.View.IsKeyboardFocused);
        double zoom = _h.Board.Zoom;
        await at.WheelAsync(at.Cell(5, 5), 120);
        Assert.Equal(zoom, _h.Board.Zoom);
        await HiddenDesktop.TypeAsync(window, " ");
        await at.KeyAsync(Key.Space);
        Assert.NotEqual(Cursors.Hand, pad.Cursor); // Space does not grab the pad
        await at.KeyAsync(Key.Oem3, ModifierKeys.Control);
        Assert.True(pad.IsKeyboardFocused);
        await at.WheelAsync(at.Cell(5, 5), 120);
        Assert.True(_h.Board.Zoom > zoom);

        _quiet.Last!.Show("\u001b[?1000h\u001b[?1006h");
        await HiddenDesktop.SettleAsync();
        _quiet.Last!.TakeSent();
        await at.PressAsync(at.Cell(12, 6));
        await at.ReleaseAsync(at.Cell(12, 6));
        Assert.True(at.View.IsKeyboardFocused);
        Assert.Equal("\u001b[<0;13;7M\u001b[<0;13;7m", _quiet.Last!.TakeSent());
        Point outside = pad.TranslatePoint(new Point(4, 4), at.View);
        await at.PressAsync(outside);
        await at.ReleaseAsync(outside);
        Assert.False(at.View.IsKeyboardFocused);
        CardPictures.Save(pad, "terminal-on-the-pad", 1);
        window.Close();
        await DisposeAsync(); // on the thread of the pad
    }

    // ---------------------------------------------------------------- private

    [Fact]
    public async Task NothingOfIt_GoesToModelsAgentsExportsOrGuests()
    {
        Assert.True(PrivateCards.Has(CanvasItemType.Terminal));
        TerminalElementViewModel card = await AddAsync("""{"shell":"Cmd","folder":FOLDER}""");
        await RunAsync(card.StartCommand);
        _quiet.Last!.Show("token-of-the-user\u001b]52;c;dG9rZW4=\u0007");
        Assert.Null(card.AiContextText);
        Assert.Equal("", TerminalElementCore.Load(card.Model.TextContent).ToPlainText());
        Assert.Null(Clipboard.LastSetText); // OSC 52: a program does not write to the clipboard
        string markdown = BoardMarkdownExporter.CardMarkdown(card.Model, 1);
        string shared = System.Text.Json.JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null));
        string name = Path.GetFileName(_folder);
        Assert.All([markdown, shared, DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model) ?? ""], text =>
        {
            Assert.DoesNotContain(name, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Cmd", text, StringComparison.Ordinal);
        });

        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.Null(card.Session);
        Assert.False(card.StartCommand.CanExecute(null));
        await RunAsync(card.StartCommand);
        Assert.Single(_quiet.All);
    }

    // ---------------------------------------------------------------- speed

    [Fact]
    public void AFloodAndThreeBusyCards_NeverStallTheWindow_AndAnUnseenOneDrawsNothing() => HiddenDesktop.Run(async () =>
    {
        _shells.Now = new ConPtyTerminalFactory();
        var cards = new List<TerminalElementViewModel>();
        for (int i = 0; i < 3; i++)
        {
            cards.Add(await AddAsync("""{"shell":"Cmd","folder":FOLDER}"""));
        }

        Stage at = await ShowAsync([.. cards]);
        TimeSpan starting = await UiPause.LongestAsync(async () =>
        {
            foreach (TerminalElementViewModel card in cards)
            {
                await RunAsync(card.StartCommand);
            }

            foreach (TerminalElementViewModel card in cards)
            {
                await PromptAsync(card);
            }
        });
        output.WriteLine($"Starting three shells: longest pause {starting.TotalMilliseconds:F0} ms");

        TimeSpan one = await FloodAsync("one card, 100,000 lines", 100_000, cards[0]);
        TimeSpan three = await FloodAsync("three cards, 30,000 lines each", 30_000, [.. cards]);
        TimeSpan resizing = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 20; i++)
            {
                Widen(cards[0], i < 10 ? 12 : -12);
                await Task.Delay(20);
            }
        });
        output.WriteLine($"Resizing with 5,000 lines: longest pause {resizing.TotalMilliseconds:F0} ms");

        // Out of the window, as a card that was moved off the visible part of the pad.
        at.Pad.RenderTransform = new TranslateTransform(-5000, 0);
        await Eventually.TrueAsync(() => at.Views.All(v => !v.IsSeen || v.IsKeyboardFocused));
        at.Pad.Focus();
        await Eventually.TrueAsync(() => at.Views.All(v => !v.IsSeen));
        await HiddenDesktop.SettleAsync();
        int drawn = 0;
        at.Views[1].ViewChanged += (_, _) => drawn++;
        TimeSpan unseen = await FloodAsync("one unseen card, 100,000 lines", 100_000, cards[1]);
        Assert.Equal(0, drawn);
        at.Pad.RenderTransform = Transform.Identity;
        await Eventually.TrueAsync(() => drawn > 0);
        Assert.All([starting, one, three, resizing, unseen], pause => Assert.InRange(pause, TimeSpan.Zero, UiPause.Allowed));
    });

    private async Task<TimeSpan> FloodAsync(string name, int lines, params TerminalElementViewModel[] cards)
    {
        long before = Stopwatch.GetTimestamp();
        TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            foreach (TerminalElementViewModel card in cards)
            {
                card.Session!.Write($"cls & {LauncherTestFolder.TestProgram} lines {lines} & echo end-{lines}\r");
            }

            foreach (TerminalElementViewModel card in cards)
            {
                await UntilAsync(() => card.Session!.Buffer.GetScreenText().Split('\n').Any(l => l.Trim() == $"end-{lines}"), () => Text(card), 60);
            }
        });
        output.WriteLine($"{name}: longest pause {pause.TotalMilliseconds:F0} ms, {Stopwatch.GetElapsedTime(before).TotalSeconds:F1} s, {(Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds:F1} s of processor time in the app");
        return pause;
    }

    // ---------------------------------------------------------------- pictures

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        _shells.Now = new ConPtyTerminalFactory();
        Stage empty = await ShowAsync([await AddAsync()], theme);
        CardPictures.Save((FrameworkElement)empty.Window.Content, $"terminal-empty-{theme}", 1.5);
        empty.Window.Close();
        foreach (ShellProfile shell in _catalog.Profiles.Where(p => p.Kind != TerminalShellKind.Wsl))
        {
            TerminalElementViewModel card = await AddAsync($$"""{"shell":"{{shell.Id}}","folder":FOLDER}""");
            Stage at = await ShowAsync([card], theme);
            await RunAsync(card.StartCommand);
            await UntilAsync(() => !card.IsWaiting && Text(card).Length > 0, () => Text(card), 40);
            await Task.Delay(1500);
            card.Session!.Write("echo hello\r");
            await UntilAsync(() => Text(card).Split('\n').Any(l => l.Trim() == "hello"), () => Text(card));
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)at.Window.Content, $"terminal-{shell.Id}-{theme}", 1.5);
            at.Window.Close();
            await _sessions.EndAsync(card.Id);
        }

        _shells.Now = _quiet;
        TerminalElementViewModel starting = await AddAsync();
        Stage waiting = await StartedAsync(starting, theme);
        await Task.Delay(600);
        CardPictures.Save((FrameworkElement)waiting.Window.Content, $"terminal-starting-{theme}", 1.5);
        waiting.Window.Close();
        TerminalElementViewModel full = await AddAsync("""{"shell":"Cmd"}""");
        Stage on = await StartedAsync(full, theme);
        (int columns, int rows) = on.View.ComputeGridSize()!.Value;
        var screen = new System.Text.StringBuilder("\u001b[?1049h\u001b[2J\u001b[44;97m" + " Name                Size   Changed".PadRight(columns) + "\u001b[0m\r\n");
        for (int i = 1; i < rows - 1; i++)
        {
            screen.Append(System.Globalization.CultureInfo.InvariantCulture, $"\u001b[3{(i % 6) + 1}m│ file-{i:00}.txt\u001b[0m \u001b[48;2;{20 * i % 255};90;160m  {i * 37} KB \u001b[0m \u001b[1mbold\u001b[0m \u001b[4munderlined\u001b[0m سلام 日本\r\n");
        }

        _quiet.Last!.Show(screen + "\u001b[7m F1 Help  F10 Quit \u001b[0m");
        foreach (double zoom in new[] { 0.4, 1, 2 })
        {
            on.Pad.LayoutTransform = new ScaleTransform(zoom, zoom);
            on.Window.Width = Math.Max(500, 720 * zoom);
            on.Window.Height = Math.Max(300, 460 * zoom);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)on.Window.Content, $"terminal-fullscreen-{theme}-{zoom * 100:F0}", 1);
        }
    });

    // ---------------------------------------------------------------- helpers

    private async Task<TerminalElementViewModel> AddAsync(string text = "{}")
    {
        text = text.Replace("FOLDER", System.Text.Json.JsonSerializer.Serialize(_folder), StringComparison.Ordinal);
        TerminalElementViewModel card;
        if (text == "{}")
        {
            card = (TerminalElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Terminal, new Point(400, 300), new NewCardTests.NoAnswers()))!;
        }
        else
        {
            CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Terminal, "Terminal", CanvasRect.Create(0, 0, 620, 360), StorageMode.Inline, _h.Clock.UtcNow, text);
            await _h.Items.SaveAsync(item);
            _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
            card = Card(item.Id);
        }

        await Eventually.TrueAsync(() => card.ShellName != "Shell");
        return card;
    }

    private static void Widen(TerminalElementViewModel card, double by) => card.UpdateBoundsFromResize(card.X, card.Y, card.Width + by, card.Height, DateTimeOffset.UtcNow);

    private TerminalElementViewModel Card(Guid id) => _h.Board.Items.OfType<TerminalElementViewModel>().Single(c => c.Id == id);

    private async Task DeleteAsync(Guid id)
    {
        _h.Board.SelectByIds([id]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
    }

    private async Task<Stage> StartedAsync(TerminalElementViewModel card, string theme = "Light")
    {
        Stage at = await ShowAsync([card], theme);
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => at.View.Session is not null && at.View.IsKeyboardFocused);
        return at;
    }

    private static Task<Stage> ShowAsync(TerminalElementViewModel card) => ShowAsync([card]);

    private static async Task<Stage> ShowAsync(TerminalElementViewModel[] cards, string theme = "Light")
    {
        var row = new WrapPanel();
        foreach (TerminalElementViewModel card in cards)
        {
            row.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card }), Margin = new Thickness(12) });
        }

        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var pad = new Border { Child = row, Focusable = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window
        {
            Resources = resources, Left = 0, Top = 0, Width = 700, Height = 450, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            Content = new Border { Background = (Brush)resources["CanvasBackgroundBrush"], Child = pad }
        };
        if (cards.Length > 1)
        {
            (window.Width, window.Height) = (1300, 850);
        }

        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return new Stage(window, pad, row);
    }

    private static string Text(TerminalElementViewModel card) => card.Session?.Buffer.GetScreenText() ?? "(no session)";

    private static Task PromptAsync(TerminalElementViewModel card) => UntilAsync(() => Text(card).Contains('>'), () => Text(card), 30);

    private static async Task UntilAsync(Func<bool> done, Func<string> state, int seconds = 20)
    {
        for (long began = Stopwatch.GetTimestamp(); !done(); await Task.Delay(30))
        {
            Assert.True(Stopwatch.GetElapsedTime(began).TotalSeconds < seconds, state());
        }
    }

    private static async Task RunAsync(ICommand command, object? parameter = null)
    {
        if (command is AsyncRelayCommand run)
        {
            await run.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    /// <summary>Real shells or quiet ones, as the test says.</summary>
    private sealed class SwitchedFactory : IPseudoTerminalFactory
    {
        public IPseudoTerminalFactory Now { get; set; } = null!;

        public IPseudoTerminal? Last { get; private set; }

        public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows) => Last = Now.Start(spec, columns, rows);
    }

    /// <summary>The cards on something that takes the keyboard and the wheel, as the pad does.</summary>
    private sealed class Stage
    {
        public Stage(Window window, Border pad, WrapPanel row)
        {
            (Window, Pad, Row) = (window, pad, row);
            Terminal = new TerminalStage(window, SmallCard.In<TerminalSurface>(row).First());
            pad.KeyDown += (_, e) => PadKeys.Add(e.Key);
            pad.MouseWheel += (_, _) => PadWheels++;
        }

        public Window Window { get; }

        public Border Pad { get; }

        public WrapPanel Row { get; }

        public TerminalStage Terminal { get; }

        public AnsiTerminalControl View => Terminal.View;

        public AnsiTerminalControl[] Views => [.. SmallCard.In<AnsiTerminalControl>(Row)];

        public Button StartButton => SmallCard.In<Button>(Row).Single(b => b.Name == "Start");

        public List<Key> PadKeys { get; } = [];

        public int PadWheels { get; private set; }
    }
}
