using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Terminal;
using Maswadda.App.Terminal.Native;
using Maswadda.App.ViewModels;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Terminal;

/// <summary>
/// The SSH card with a pretend ssh (Maswadda.LauncherTestProgram) in a real terminal, or a quiet one that only notes what it was
/// asked to start. No server is contacted and the user's .ssh folder is not touched.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class SshCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaSshCard_").FullName;
    private readonly Answers _dialogs = new();
    private readonly QuietPtyFactory _quiet = new();
    private readonly Switched _factory = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private TerminalCardSessions _sessions = null!;
    private SshClient _client = null!;

    private static string Program => Path.Combine(AppContext.BaseDirectory, "Maswadda.LauncherTestProgram.exe");

    private FakeClipboardPort Clipboard => (FakeClipboardPort)_h.Services.GetRequiredService<IClipboardPort>();

    public async Task InitializeAsync()
    {
        _factory.Now = _quiet;
        _client = new SshClient(new SystemShellEnvironment(), Program, Path.Combine(_folder, "config"));
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, tools: new ElementTools(dialogs: _dialogs), appServices: h =>
        {
            _sessions = new TerminalCardSessions(new ShellProfileCatalog(new SystemShellEnvironment()), _factory, h.Items, h.History, NullLogger<TerminalCardSessions>.Instance);
            return new DictionaryServiceProvider(h.Services).Add(_sessions).Add(_client);
        });
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        _sessions.Dispose();
        await _h.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    // ---------------------------------------------------------------- adding and connecting

    [Fact]
    public void ATypedServer_IsKept_AndOnlyTheClickConnects() => HiddenDesktop.Run(async () =>
    {
        var card = (SshElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Ssh, new Point(300, 300), new NewCardTests.NoAnswers()))!;
        Assert.True(card.ShowsBox);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        await HiddenDesktop.TypeAsync(window, "bob@web1;calc");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.True(card.HasNotice && card.ShowsBox && card.IsEmpty);
        card.Line = "ssh -p 2200 bob@web1";
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Eventually.TrueAsync(() => card.ShowsServer);
        Assert.Equal(("bob@web1", "Not connected", false), (card.ServerName, card.StateText, card.HasNotice));
        Assert.Empty(_quiet.All);

        Button connect = SmallCard.In<Button>(chrome).Single(b => b.IsVisible && Equals(b.Content, "Connect"));
        await ((AsyncRelayCommand)connect.Command).ExecuteAsync(null);
        QuietPtyFactory.Pty ssh = Assert.Single(_quiet.All);
        Assert.Equal($"\"{Program}\" -p 2200 -l bob -o ServerAliveInterval=30 -o ServerAliveCountMax=3 web1", ssh.Spec.CommandLine);
        Assert.Equal((SshState.Connecting, true), (card.State, card.IsWaiting));
        TerminalSurface surface = SmallCard.In<TerminalSurface>(chrome).Single();
        await Eventually.TrueAsync(() => surface.IsVisible && surface.View.IsKeyboardFocused);
        ssh.Show("bob@web1:~$ ");
        await Eventually.TrueAsync(() => card.State == SshState.Connected && !card.IsWaiting);
        await HiddenDesktop.TypeAsync(window, "ls");
        Assert.Equal("ls", ssh.TakeSent());

        await RunAsync(card.DisconnectCommand);
        Assert.True(ssh.IsDisposed);
        Assert.Equal((SshState.NotConnected, true), (card.State, card.ShowsServer));
        window.Close();
    });

    [Fact]
    public async Task LoadPasteUndoCopyAndAnEndedConnection_NeverConnect()
    {
        SshElementViewModel card = await AddAsync("bob@web1");
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.CopySelectedToPadCommand, other.Id);
        await RunAsync(card.KeepAliveCommand);
        Assert.True(await _h.Board.UndoAsync());
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        await Task.Delay(300);
        Assert.Empty(_quiet.All);

        card = Card(card.Id);
        await RunAsync(card.ConnectCommand);
        _quiet.Last!.Show("bob@web1:~$ ");
        _quiet.Last!.Exit(255);
        await Eventually.TrueAsync(() => card.State == SshState.Ended);
        card.Session!.Write("\r"); // what the user was typing when it dropped
        card.Session.Paste("ls\n");
        await Task.Delay(300);
        Assert.Single(_quiet.All);
        Assert.False(card.IsRunning);
    }

    [Fact]
    public async Task ASavedServer_IsUsedByItsName_AndTheListIsReadOnlyWhenOpened()
    {
        SshElementViewModel card = await AddAsync(null);
        await RunAsync(card.ChooseSavedCommand);
        Assert.Contains("name no server", card.Notice, StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(_folder, "config"), "Host web1\n  User bob\n  IdentityFile ~/.ssh/id_private\nHost db\n");
        _dialogs.Pick = "db";
        await RunAsync(card.ChooseSavedCommand);
        Assert.Equal(["web1", "db"], _dialogs.Offered);
        Assert.Equal("db", card.ServerName);
        Assert.Equal("db", SshElementCore.Load((await _h.Items.GetByIdAsync(card.Id))!.TextContent).Data.Host);
        await RunAsync(card.ConnectCommand);
        Assert.EndsWith(" db", _quiet.Last!.Spec.CommandLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutTheProgram_TheCardSaysHowToAddIt()
    {
        SshElementViewModel card = await AddAsync("bob@web1");
        typeof(SshClient).GetField("_program", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_client, Path.Combine(_folder, "ssh.exe"));
        await RunAsync(card.ConnectCommand);
        Assert.Equal(SshClient.HowToAdd, card.Notice);
        Assert.Empty(_quiet.All);
    }

    // ---------------------------------------------------------------- the menu

    [Fact]
    public async Task TheMenu_IsShort_AndChangesTheNextConnection()
    {
        SshElementViewModel card = await AddAsync("bob@web1:2200");
        ActionList actions = Actions(card);
        Assert.Equal(["card.edit", "ssh.copy", "ssh.after", "ssh.forward", "ssh.alive"],
            actions.Build(ActionPlacement.ContextMenu).Select(a => a.Id).Where(i => i == "card.edit" || i.StartsWith("ssh.", StringComparison.Ordinal)));
        await RunAsync(card.CopyCommand);
        Assert.Equal("ssh -p 2200 bob@web1", Clipboard.LastSetText);

        _dialogs.Prompt = "0.0.0.0:8080:localhost:80";
        await RunAsync(card.ForwardCommand);
        Assert.True(card.HasNotice);
        _dialogs.Prompt = "8080:localhost:80";
        await RunAsync(card.ForwardCommand);
        await RunAsync(card.KeepAliveCommand);
        await RunAsync(card.ConnectCommand);
        Assert.EndsWith(" -p 2200 -l bob -L 127.0.0.1:8080:localhost:80 web1", _quiet.Last!.Spec.CommandLine, StringComparison.Ordinal);
        Assert.False(card.EditCommand.CanExecute(null)); // the server of a connection stays
        await RunAsync(card.ConnectCommand); // Reconnect
        Assert.Equal((2, true), (_quiet.All.Count, _quiet.All[0].IsDisposed));
        await RunAsync(card.DisconnectCommand);
        _dialogs.Prompt = "";
        await RunAsync(card.ForwardCommand);
        await RunAsync(card.EditCommand);
        Assert.True(card.ShowsBox);
        Assert.Equal("bob@web1:2200", card.Line);
        card.Line = "eve@web2";
        await card.CommitEditsAsync();
        Assert.Equal("eve@web2", card.ServerName);
    }

    [Fact]
    public async Task TheStartCommand_IsShownAndAllowedOnce_OnThisCardOnly()
    {
        SshElementViewModel card = await AddAsync("bob@web1");
        _dialogs.Prompt = "cd /srv && ls";
        await RunAsync(card.AfterConnectCommand);
        Assert.Empty(_dialogs.Asked);
        _dialogs.Accept = false;
        await RunAsync(card.ConnectCommand);
        Assert.Contains("cd /srv && ls", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Contains("bob@web1", _dialogs.Asked[0], StringComparison.Ordinal);
        Assert.Empty(_quiet.All);
        _dialogs.Accept = true;
        await RunAsync(card.ConnectCommand);
        await RunAsync(card.ConnectCommand);
        Assert.Equal((2, 2), (_dialogs.Asked.Count, _quiet.All.Count)); // asked once more, then allowed
        Assert.Contains("-t web1 -- \"cd /srv && ls\nexec $SHELL -l\"", _quiet.Last!.Spec.CommandLine, StringComparison.Ordinal);

        // The same text on another card, as after a copy or an import, asks again. So does another server.
        SshElementViewModel copy = await AddTextAsync(card.Model.TextContent!);
        _dialogs.Accept = false;
        await RunAsync(copy.ConnectCommand);
        Assert.Equal((3, 2), (_dialogs.Asked.Count, _quiet.All.Count));
        await RunAsync(card.DisconnectCommand);
        card.Line = "bob@web2";
        await card.CommitEditsAsync();
        await RunAsync(card.ConnectCommand);
        Assert.Equal((4, 2), (_dialogs.Asked.Count, _quiet.All.Count));

        // An option can't hide as a command, and what nobody sees is refused.
        foreach (string bad in new[] { "-oProxyCommand=calc", "ls\u202Ecalc" })
        {
            _dialogs.Prompt = bad;
            await RunAsync(card.AfterConnectCommand);
            Assert.True(card.HasNotice);
        }

        Assert.Equal("cd /srv && ls", SshElementCore.Load(card.Model.TextContent).Data.AfterConnect);
    }

    [Fact]
    public async Task Variables_FillTheServer_AndSecretsAreRefused()
    {
        PadVariables variables = _h.Services.GetRequiredService<PadVariables>();
        await variables.SaveAsync(new PadVariable { Name = "box", BoardId = _pad.Id }, "web1");
        await variables.SaveAsync(new PadVariable { Name = "door", BoardId = _pad.Id }, "2200");
        await variables.SaveAsync(new PadVariable { Name = "evil", BoardId = _pad.Id }, "-oProxyCommand=calc");
        await variables.SaveAsync(new PadVariable { Name = "hidden", BoardId = _pad.Id, IsSecret = true }, "tr0ub4dor");
        SshElementViewModel card = await AddAsync("bob@{{box}}:{{door}}");
        Assert.Equal("bob@web1", card.ServerName);
        Assert.Contains("{{box}}", card.Model.TextContent, StringComparison.Ordinal);
        await RunAsync(card.ConnectCommand);
        Assert.Contains("-p 2200 -l bob ", _quiet.Last!.Spec.CommandLine, StringComparison.Ordinal);
        Assert.EndsWith(" web1", _quiet.Last!.Spec.CommandLine, StringComparison.Ordinal);
        foreach ((string line, string word) in new[] { ("bob@{{evil}}", "server"), ("{{hidden}}@web1", "secret"), ("bob@{{nobody}}", "No value") })
        {
            SshElementViewModel bad = await AddAsync(line);
            await RunAsync(bad.ConnectCommand);
            Assert.Contains(word, bad.Notice, StringComparison.Ordinal);
            Assert.DoesNotContain("tr0ub4dor", bad.Notice + bad.ServerText, StringComparison.Ordinal);
        }

        Assert.Single(_quiet.All);
    }

    // ---------------------------------------------------------------- how it ends

    [Fact]
    public async Task Deleting_AsksWhileConnected_AndEndsIt_AsDoThePadAndTheApp()
    {
        SshElementViewModel card = await AddAsync("bob@web1");
        SshElementViewModel second = await AddAsync("bob@web1");
        SshElementViewModel idle = await AddAsync("bob@web1");
        await RunAsync(card.ConnectCommand);
        await RunAsync(second.ConnectCommand);
        Assert.NotSame(card.Session, second.Session);
        _dialogs.Accept = false;
        await DeleteAsync(card.Id);
        Assert.Contains("The SSH connection to bob@web1 ends.", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.True(card.IsRunning);
        _dialogs.Accept = true;
        await DeleteAsync(card.Id);
        await Eventually.TrueAsync(() => _quiet.All[0].IsDisposed);
        _dialogs.Asked.Clear();
        await DeleteAsync(idle.Id);
        Assert.DoesNotContain(_dialogs.Asked, a => a.Contains("SSH", StringComparison.Ordinal));
        Assert.True(await _h.Board.UndoAsync());
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal(SshState.NotConnected, Card(card.Id).State);

        // It goes on while another pad is open, and ends with its pad.
        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        Assert.False(_quiet.All[1].IsDisposed);
        await _h.Main.DeletePadAsync(_h.Main.Boards.Single(b => b.Id == _pad.Id));
        await Eventually.TrueAsync(() => _quiet.All[1].IsDisposed);
        _pad = other;
        await _h.Main.ShowPadAsync(other.Id);
        SshElementViewModel last = await AddAsync("bob@web1");
        await RunAsync(last.ConnectCommand);
        _sessions.Dispose();
        Assert.True(_quiet.Last!.IsDisposed);
        await RunAsync(last.ConnectCommand);
        Assert.Equal(3, _quiet.All.Count);
    }

    [Theory]
    [InlineData("refused", "refused the connection")]
    [InlineData("unknown", "No server has this name")]
    [InlineData("changed", "identity is not the one")]
    [InlineData("drop", "was lost")]
    public async Task ItEnds_WithItsReason(string kind, string reason)
    {
        _factory.Now = new ConPtyTerminalFactory();
        SshElementViewModel card = await AddAsync($"bob@{kind}.pretend");
        await RunAsync(card.ConnectCommand);
        if (kind == "drop")
        {
            await UntilAsync(() => card.State == SshState.Connected, card);
        }

        await UntilAsync(() => card.State == SshState.Ended, card);
        Assert.Contains(reason, card.Notice, StringComparison.Ordinal);
        Assert.True(card.HasSession); // ssh's own words stay to be read
        if (kind == "changed")
        {
            Assert.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", Text(card), StringComparison.Ordinal);
            Assert.DoesNotContain(Actions(card).Build(ActionPlacement.ContextMenu), a => a.Label.Contains("key", StringComparison.OrdinalIgnoreCase) || a.Label.Contains("trust", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task APasswordAndAnUnknownServer_AreAnsweredInTheTerminal_AndKeptNowhere()
    {
        _factory.Now = new ConPtyTerminalFactory();
        SshElementViewModel card = await AddAsync("bob@password.pretend");
        await RunAsync(card.ConnectCommand);
        await UntilAsync(() => Text(card).Contains("password:"), card);
        await Task.Delay(600);
        Assert.Equal(SshState.Connecting, card.State); // the greeting is not the server's prompt
        card.Session!.Write("wrong\r");
        await UntilAsync(() => Text(card).Contains("try again"), card);
        card.Session.Write("open sesame\r");
        await UntilAsync(() => card.State == SshState.Connected, card);
        Assert.DoesNotContain("sesame", Text(card), StringComparison.Ordinal);
        Assert.DoesNotContain("sesame", (await _h.Items.GetByIdAsync(card.Id))!.TextContent, StringComparison.Ordinal);
        card.Session.Write("exit 3\r");
        await UntilAsync(() => card.State == SshState.Ended, card);
        Assert.Contains("code 3", card.Notice, StringComparison.Ordinal);

        SshElementViewModel unknown = await AddAsync("bob@new.pretend");
        await RunAsync(unknown.ConnectCommand);
        await UntilAsync(() => Text(unknown).Contains("(yes/no"), unknown);
        await Task.Delay(600);
        Assert.Equal(SshState.Connecting, unknown.State);
        Assert.False(unknown.Session!.WasTypedInto); // nobody answered for the user
        unknown.Session.Write("yes\r");
        await UntilAsync(() => unknown.State == SshState.Connected, unknown);
        unknown.Session.Write("exit\r");
        await UntilAsync(() => unknown.State == SshState.Ended, unknown);
        Assert.Equal("The connection was closed.", unknown.Notice);

        await RunAsync(unknown.ConnectCommand);
        await UntilAsync(() => Text(unknown).Contains("(yes/no"), unknown);
        unknown.Session!.Write("no\r");
        await UntilAsync(() => unknown.State == SshState.Ended, unknown);
        Assert.Contains("not accepted", unknown.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARealProgram_GetsEveryArgumentAsItIs_AndItsPortForwardWorks()
    {
        _factory.Now = new ConPtyTerminalFactory();
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        string key = Path.Combine(_folder, "my key");
        SshElementViewModel card = await AddAsync($"ssh -i \"{key}\" -L {port}:localhost:80 bob@web.pretend");
        _dialogs.Prompt = "echo \"a b\" \\ 'c' %PATH% & calc \"";
        await RunAsync(card.AfterConnectCommand);
        await RunAsync(card.ConnectCommand);
        await UntilAsync(() => card.State == SshState.Connected && Text(card).Contains("ran ["), card);
        Assert.Contains($"ran [{_dialogs.Prompt}]", Text(card), StringComparison.Ordinal);
        string[] got = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(key + ".args"))!;
        Assert.Equal(SshElementCore.Arguments(SshElementCore.Load(card.Model.TextContent).Data), got);
        using var through = new TcpClient();
        await through.ConnectAsync(IPAddress.Loopback, port);
        using var reader = new StreamReader(through.GetStream());
        Assert.Equal("from the server", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task NoProgramStaysBehind_AlsoNotOneThatSshStarted()
    {
        _factory.Now = new ConPtyTerminalFactory();
        SshElementViewModel card = await AddAsync("bob@helper.pretend");
        await RunAsync(card.ConnectCommand);
        await UntilAsync(() => card.State == SshState.Connected, card);
        Process[] all = [.. ((PseudoConsoleProcess)_factory.Last!).Job!.ProcessIds().Select(id => Process.GetProcessById(id))];
        Assert.True(all.Length >= 2);
        await RunAsync(card.DisconnectCommand);
        await Eventually.TrueAsync(() => all.All(p => p.HasExited));
    }

    // ---------------------------------------------------------------- private

    [Fact]
    public async Task NothingOfIt_GoesToModelsAgentsExportsOrGuests_AndTheServerCanNotReachThisPc()
    {
        Assert.True(PrivateCards.Has(CanvasItemType.Ssh));
        Assert.False(ExportRules.Goes(CanvasItemType.Ssh));
        SshElementViewModel card = await AddAsync("ssh -i C:/keys/id_private bob@secret-server");
        await RunAsync(card.ConnectCommand);
        string folder = card.Session!.WorkingDirectory;
        _quiet.Last!.Show("token-of-the-user\u001b]52;c;dG9rZW4=\u0007\u001b]9;9;\"C:\\Windows\"\u001b\\\u001b]7;file://elsewhere/share\u0007");
        await Eventually.TrueAsync(() => card.State == SshState.Connected);
        Assert.Equal((folder, null), (card.Session.WorkingDirectory, card.Session.GitBranch)); // a server's words about folders are not looked up here
        Assert.Null(Clipboard.LastSetText);
        Assert.Null(card.AiContextText);
        string[] texts =
        [
            card.ToPlainText(), card.ToMarkdown(), card.ToFilledPlainText(), card.SearchText,
            BoardMarkdownExporter.CardMarkdown(card.Model, 1),
            JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null)),
            DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model) ?? ""
        ];
        Assert.All(texts, t => Assert.False(t.Contains("secret-server", StringComparison.Ordinal) || t.Contains("id_private", StringComparison.Ordinal) || t.Contains("token-of", StringComparison.Ordinal), t));

        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.Null(card.Session);
        Assert.False(card.ConnectCommand.CanExecute(null));
        await RunAsync(card.ConnectCommand);
        Assert.Single(_quiet.All);
    }

    // ---------------------------------------------------------------- speed and pictures

    [Fact]
    public void ConnectingAFloodAndASilentServer_NeverStallTheWindow() => HiddenDesktop.Run(async () =>
    {
        _factory.Now = new ConPtyTerminalFactory();
        SshElementViewModel card = await AddAsync("bob@web.pretend");
        SshElementViewModel silent = await AddAsync("bob@silent.pretend");
        (Window window, _) = await SmallCard.ShowAsync(card);
        TimeSpan connecting = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.ConnectCommand);
            await UntilAsync(() => card.State == SshState.Connected, card);
        });
        TimeSpan flood = await UiPause.LongestAsync(async () =>
        {
            card.Session!.Write("lines 100000\r");
            await UntilAsync(() => Text(card).Contains("end-100000"), card, 60);
        });
        window.Close();
        (window, _) = await SmallCard.ShowAsync(silent);
        TimeSpan waiting = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(silent.ConnectCommand);
            await Task.Delay(1500);
            Assert.Equal((SshState.Connecting, true), (silent.State, silent.IsWaiting));
            await RunAsync(silent.DisconnectCommand);
        });
        Assert.Equal(SshState.NotConnected, silent.State);
        window.Close();
        output.WriteLine($"Longest pause: connecting {connecting.TotalMilliseconds:F0} ms, 100,000 lines {flood.TotalMilliseconds:F0} ms, a server that does not answer {waiting.TotalMilliseconds:F0} ms");
        Assert.All([connecting, flood, waiting], pause => Assert.InRange(pause, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        await PictureAsync(await AddAsync(null), "empty");
        await PictureAsync(await AddAsync("deploy@web.example.com"), "not-connected");
        SshElementViewModel problem = await AddAsync(null);
        problem.Line = "ssh -A deploy@web.example.com";
        await problem.CommitEditsAsync();
        await PictureAsync(problem, "refused-line");
        SshElementViewModel connected = await AddAsync("deploy@web.example.com");
        await PictureAsync(connected, "connected", "Linux web 6.8.0 x86_64\r\nLast login: Sun Dec 27 09:12:44 2026\r\n\u001b[32mdeploy@web\u001b[0m:\u001b[34m~\u001b[0m$ ls\r\n\u001b[34mreleases\u001b[0m  \u001b[34mshared\u001b[0m  notes.txt\r\n\u001b[32mdeploy@web\u001b[0m:\u001b[34m~\u001b[0m$ cat notes.txt\r\nنشر النسخة الجديدة يوم الأحد\r\n\u001b[32mdeploy@web\u001b[0m:\u001b[34m~\u001b[0m$ ");
        SshElementViewModel ended = await AddAsync("deploy@web.example.com");
        await PictureAsync(ended, "ended", "ssh: connect to host web.example.com port 22: Connection refused\r\n", 255);
        SshElementViewModel arabic = await AddAsync("deploy@web.example.com");
        arabic.Title = "خادم الموقع";
        arabic.Direction = FlowDirection.RightToLeft;
        await PictureAsync(arabic, "arabic");
        SshElementViewModel arabicEmpty = await AddAsync(null);
        arabicEmpty.Title = "خادم الموقع";
        arabicEmpty.Direction = FlowDirection.RightToLeft;
        await PictureAsync(arabicEmpty, "arabic-empty");

        async Task PictureAsync(SshElementViewModel card, string name, string? says = null, int? ends = null)
        {
            (Window window, _) = await SmallCard.ShowAsync(card, theme);
            (window.Width, window.Height) = (680, 460);
            window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
            if (says is not null)
            {
                await RunAsync(card.ConnectCommand);
                await HiddenDesktop.SettleAsync();
                _quiet.Last!.Show(says);
                if (ends is { } code)
                {
                    _quiet.Last!.Exit(code);
                }

                await Eventually.TrueAsync(() => card.State == (ends is null ? SshState.Connected : SshState.Ended));
            }

            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
            window.Close();
        }
    });

    // ---------------------------------------------------------------- helpers

    private Task<SshElementViewModel> AddAsync(string? line)
    {
        var core = new SshElementCore();
        if (line is not null)
        {
            Assert.True(SshElementCore.TryParse(line, new SshElementData(), out SshElementData? data, out string? problem), problem);
            core.Set(data);
        }

        return AddTextAsync(core.Save());
    }

    private async Task<SshElementViewModel> AddTextAsync(string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Ssh, "SSH", CanvasRect.Create(0, 0, 620, 360), StorageMode.Inline, _h.Clock.UtcNow, text);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return Card(item.Id);
    }

    private SshElementViewModel Card(Guid id) => _h.Board.Items.OfType<SshElementViewModel>().Single(c => c.Id == id);

    private ActionList Actions(SshElementViewModel card)
    {
        var list = new ActionList();
        typeof(SshElementViewModel).GetMethod("ContributeActions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [list, _h.Board.CreateActionContext()]);
        return list;
    }

    private async Task DeleteAsync(Guid id)
    {
        _h.Board.SelectByIds([id]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
    }

    private static string Text(SshElementViewModel card) => card.Session?.Buffer.GetScreenText() ?? "(no session)";

    private static async Task UntilAsync(Func<bool> done, SshElementViewModel card, int seconds = 20)
    {
        for (long began = Stopwatch.GetTimestamp(); !done(); await Task.Delay(30))
        {
            Assert.True(Stopwatch.GetElapsedTime(began).TotalSeconds < seconds, $"{card.State}, {card.Notice}: {Text(card)}");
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

    private sealed class Switched : IPseudoTerminalFactory
    {
        public IPseudoTerminalFactory Now { get; set; } = null!;

        public IPseudoTerminal? Last { get; private set; }

        public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows) => Last = Now.Start(spec, columns, rows);
    }

    private sealed class Answers : IDialogService
    {
        public bool Accept { get; set; } = true;

        public string? Prompt { get; set; }

        public string? Pick { get; set; }

        public List<string> Asked { get; } = [];

        public IReadOnlyList<string> Offered { get; private set; } = [];

        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
        {
            Asked.Add($"{title}\n{message}");
            return Task.FromResult(Accept);
        }

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") => Task.FromResult(Prompt);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter")
        {
            Offered = [.. choices.Select(c => c.Label)];
            return Task.FromResult(choices.FirstOrDefault(c => c.Key == Pick));
        }
    }
}
