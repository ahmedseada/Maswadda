using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Application.TestServers;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.TestServers;
using Maswadda.Infrastructure.Web;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.TestServers;

/// <summary>The card with a pretend server that only notes what it was asked to start, and with a real nginx in its box.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class TestServerCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaTestServerCard_").FullName;
    private readonly Answers _dialogs = new();
    private readonly PretendServers _port = new();
    private readonly HttpApiRequestPort _http = new();
    private readonly Picker _picker = new();
    private readonly Addresses _addresses = new();
    private readonly State _state = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private TestServerRuns _runs = null!;

    private string Site => Path.Combine(_folder, "My Shop", "publish");

    public async Task InitializeAsync()
    {
        TestServerKit.PublishStatic(Site);
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, tools: new ElementTools(dialogs: _dialogs), appServices: h =>
        {
            _runs = new TestServerRuns(_port, _state, h.Items, h.History, NullLogger<TestServerRuns>.Instance);
            return new DictionaryServiceProvider(h.Services).Add(_runs).Add<IApiRequestPort>(_http).Add<IElementFilePicker>(_picker).Add<IShareAddresses>(_addresses);
        });
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
        Assert.Null(await _runs.SetNginxAsync("nginx"));
    }

    public async Task DisposeAsync()
    {
        _runs.Dispose();
        (_port.Real as IDisposable)?.Dispose();
        _http.Dispose();
        await _h.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ADroppedFolder_IsKeptWithItsName_AndOnlyTheClickStarts()
    {
        TestServerElementViewModel card = await AddAsync(null);
        Assert.True(card.AsksForTarget && !card.HasFolder);
        Assert.False(card.StartCommand.CanExecute(null));
        await RunAsync(card.UseFileCommand!, Path.Combine(Site, "index.html"));
        Assert.Contains("not a folder", card.EmptyNotice, StringComparison.Ordinal);
        await RunAsync(card.UseFileCommand!, Site);
        Assert.Equal((false, true, "my-shop", "Stopped", null), (card.AsksForTarget, card.HasFolder, card.ServerName, card.StateText, card.EmptyNotice));
        Assert.Equal(Site, TestServerElementCore.Load((await _h.Items.GetByIdAsync(card.Id))!.TextContent).Data.Folder);
        Assert.Empty(_port.Starts);

        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => card.IsStarting && card.Progress == "Copying… 40%");
        Assert.False(card.ShowsStart);
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
        TestServerStart start = Assert.Single(_port.Starts);
        Assert.Equal((Site, "my-shop", "nginx", false), (start.Folder, start.Name, start.Nginx, start.Https));
        Assert.InRange(start.FirstPort, 1024, 49_150);
        string opened = "";
        card.OpenAddress = a => opened = a;
        await RunAsync(card.OpenCommand);
        Assert.Equal("http://my-shop.localhost:21000", opened);

        await RunAsync(card.StartCommand); // Test again
        await Eventually.TrueAsync(() => _port.Starts.Count == 2 && _port.Runs[0].IsDisposed);
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
        await RunAsync(card.StopCommand);
        await Eventually.TrueAsync(() => card.State == TestServerState.Stopped);
        Assert.True(_port.Runs[1].IsDisposed);
    }

    [Fact]
    public async Task LoadPasteUndoAndCopy_NeverStart()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.CopySelectedToPadCommand, other.Id);
        await RunAsync(card.HttpsCommand);
        Assert.True(await _h.Board.UndoAsync());
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        await Task.Delay(300);
        Assert.Empty(_port.Starts);
    }

    [Fact]
    public async Task WithoutNginx_ItAsksOnce_AndStartsNothing()
    {
        _port.Problem = "no nginx.exe";
        TestServerElementViewModel card = await AddAsync(Site);
        await RunAsync(card.StartCommand);
        Assert.True(card.NeedsNginx && !card.ShowsStart);
        Assert.Empty(_port.Starts);
        string opened = "";
        card.OpenAddress = a => opened = a;
        await RunAsync(card.GetNginxCommand);
        Assert.Equal("https://nginx.org/en/download.html", opened);
        Assert.Equal("no nginx.exe", await _runs.SetNginxAsync("x"));
        await RunAsync(card.BackCommand);
        Assert.True(card.ShowsStart);
    }

    [Fact]
    public async Task ItEndsByItself_AndTheReasonAndTheLogStay()
    {
        TestServerElementViewModel card = await RunningAsync();
        _port.Runs[0].End("nginx ended by itself.");
        await Eventually.TrueAsync(() => card.State == TestServerState.Failed);
        Assert.Equal("nginx ended by itself.", card.Fault);
        card.ShowsLog = true;
        await Eventually.TrueAsync(() => card.Lines.Any(l => l.Text == "a line of the log"));
        Assert.True(card.ShowsStart);

        _port.Fails = new TestServerException("The closed box could not be made.");
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => card.Fault == "The closed box could not be made.");
    }

    [Fact]
    public async Task DeletingIt_AsksWhileItRuns_AndEndsIt_AsDoThePadAndTheApp()
    {
        TestServerElementViewModel card = await RunningAsync();
        TestServerElementViewModel second = await RunningAsync();
        _dialogs.Accept = false;
        await DeleteAsync(card.Id);
        Assert.Contains("The test server shop stops", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.False(_port.Runs[0].IsDisposed);
        _dialogs.Accept = true;
        await DeleteAsync(card.Id);
        await Eventually.TrueAsync(() => _port.Runs[0].IsDisposed);
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal(TestServerState.Stopped, Card(card.Id).State);

        // A start that goes on is given up, too.
        await RunAsync(Card(card.Id).StartCommand);
        await Eventually.TrueAsync(() => _port.Starts.Count == 3);
        await DeleteAsync(card.Id);
        await Eventually.TrueAsync(() => _port.GivenUp == 1);

        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        Assert.False(_port.Runs[1].IsDisposed); // it goes on while another pad is open
        await _h.Main.DeletePadAsync(_h.Main.Boards.Single(b => b.Id == _pad.Id));
        await Eventually.TrueAsync(() => _port.Runs[1].IsDisposed);
        _pad = other;
        await _h.Main.ShowPadAsync(other.Id);
        TestServerElementViewModel last = await RunningAsync();
        _runs.Dispose();
        Assert.True(_port.Runs[^1].IsDisposed);
        int starts = _port.Starts.Count;
        await RunAsync(last.StartCommand);
        await Task.Delay(200);
        Assert.Equal(starts, _port.Starts.Count);
    }

    [Fact]
    public async Task TheMenu_ChangesTheNextStart_AndNeverKeepsTheOwnCertificate()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        Assert.Equal(["testserver.folder", "testserver.name", "testserver.https", "testserver.port", "testserver.network", "testserver.reach", "testserver.nginx"], MenuOf(card));
        await RunAsync(card.HttpsCommand);
        Assert.Contains("testserver.certificate", MenuOf(card));
        await RunAsync(card.RedirectCommand);
        _dialogs.Prompt = "متجر";
        await RunAsync(card.RenameCommand);
        Assert.Contains("needs letters", card.Notice, StringComparison.Ordinal);
        _dialogs.Prompt = "New Shop";
        await RunAsync(card.RenameCommand);
        _dialogs.Pick = "Expired";
        await RunAsync(card.CertificateCommand);
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => _port.Starts.Count == 1);
        Assert.Equal(("new-shop", true, true, TestCertificateKind.Expired, null), (_port.Starts[0].Name, _port.Starts[0].Https, _port.Starts[0].RedirectToHttps, _port.Starts[0].Certificate, _port.Starts[0].Own));
        Assert.False(card.HttpsCommand.CanExecute(null)); // it keeps what it was started with
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
        Assert.Equal("https://new-shop.localhost:21001", card.Address);
        await RunAsync(card.StopCommand);

        _picker.File = Path.Combine(_folder, "own-secret.pfx");
        _dialogs.Pick = "own";
        await RunAsync(card.CertificateCommand);
        await RunAsync(card.StartCommand);
        Assert.True(card.AsksPassword);
        Assert.Single(_port.Starts);
        HiddenDesktop.Run(async () =>
        {
            var box = new PasswordBox { Password = "tr0ub4dor" };
            Task started = RunAsync(card.StartWithPasswordCommand, box);
            Assert.Empty(box.Password);
            await started;
        });
        await Eventually.TrueAsync(() => _port.Starts.Count == 2);
        Assert.Equal((_picker.File, "tr0ub4dor"), (_port.Starts[1].Own!.File, _port.Starts[1].Own!.Password));
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
        await RunAsync(card.StartCommand); // Test again asks again
        Assert.True(card.AsksPassword);
        string stored = (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.DoesNotContain("own-secret", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("tr0ub4dor", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("21001", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingOfIt_GoesToModelsAgentsExportsOrGuests()
    {
        Assert.True(PrivateCards.Has(CanvasItemType.TestServer));
        Assert.False(ExportRules.Goes(CanvasItemType.TestServer));
        TestServerElementViewModel card = await AddAsync(@"C:\Clients\secret-client");
        Assert.Null(card.AiContextText);
        string[] texts =
        [
            card.ToPlainText(), card.ToMarkdown(), card.ToFilledPlainText(), card.SearchText,
            BoardMarkdownExporter.CardMarkdown(card.Model, 1),
            JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null)),
            DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model) ?? ""
        ];
        Assert.All(texts, t => Assert.DoesNotContain("secret-client", t, StringComparison.Ordinal));

        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.False(card.StartCommand.CanExecute(null));
        await RunAsync(card.StartCommand);
        Assert.False(card.ShowsStart);
        Assert.Empty(MenuOf(card));
        Assert.Empty(_port.Starts);
    }

    [Fact]
    public async Task AChosenPort_IsForTheNextStart_AndEmptyIsAnyFreeOne()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        foreach (string wrong in new[] { "abc", "0", "65535", "-1", "80 81" })
        {
            _dialogs.Prompt = wrong;
            await RunAsync(card.PortCommand);
            Assert.Contains("1 to 65534", card.Notice, StringComparison.Ordinal);
        }

        _dialogs.Prompt = " 8080 ";
        await RunAsync(card.PortCommand);
        Assert.Null(card.Notice);
        Assert.Equal(8080, TestServerElementCore.Load(await StoredAsync(card)).Data.Port);
        _port.Fails = new TestServerException("Port 8080 is taken");
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => card.Fault == "Port 8080 is taken");
        Assert.Equal(8080, Assert.Single(_port.Starts).Port);
        _dialogs.Prompt = null; // cancelled
        await RunAsync(card.PortCommand);
        Assert.Equal(8080, TestServerElementCore.Load(await StoredAsync(card)).Data.Port);
        _dialogs.Prompt = "";
        await RunAsync(card.PortCommand);
        Assert.DoesNotContain("ort", (await StoredAsync(card)).Replace("Folder", "", StringComparison.Ordinal).Replace("shop", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Empty(_dialogs.Asked);
    }

    [Fact]
    public async Task TheNetwork_NeedsAYesEachTime_AndClosesAtOnce()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        _dialogs.Accept = false;
        await RunAsync(card.NetworkCommand);
        Assert.Null(card.NetworkText);
        string asked = Assert.Single(_dialogs.Asked);
        Assert.All(["shop", "192.0.2.10", "Wi-Fi", "passwords", "firewall"], w => Assert.Contains(w, asked, StringComparison.Ordinal));
        _dialogs.Accept = true;
        await RunAsync(card.NetworkCommand);
        Assert.Equal("Start opens it to your network, at 192.0.2.10.", card.NetworkText);
        Assert.Empty(_port.Starts);
        Assert.DoesNotContain("192.0.2", await StoredAsync(card), StringComparison.Ordinal);

        await StartAsync(card);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), _port.Starts[0].Network);
        Assert.Equal("Open to your network: http://192.0.2.10:21000", card.NetworkText);
        card.ShowsLog = true;
        Assert.NotNull(card.NetworkText); // the sign stays beside the log
        await RunAsync(card.NetworkCommand); // off, while it runs
        Assert.Null(_port.Runs[0].NetworkAddress);
        Assert.Null(card.NetworkText);
        Assert.True(card.IsRunning);
        Assert.False(card.NetworkCommand.CanExecute(null)); // on again only when stopped
        Assert.Equal(2, _dialogs.Asked.Count);
        await RunAsync(card.StopCommand);
        await StartAsync(card);
        Assert.Null(_port.Starts[1].Network);
        await RunAsync(card.StopCommand);

        await RunAsync(card.NetworkCommand);
        Assert.Equal(3, _dialogs.Asked.Count);
        _addresses.Now = [new(IPAddress.Parse("192.0.2.77"), "Cafe")]; // the PC went to another network
        await RunAsync(card.StartCommand);
        Assert.Contains("no longer at 192.0.2.10", card.Notice, StringComparison.Ordinal);
        Assert.Null(card.NetworkText);
        Assert.Equal(2, _port.Starts.Count);
        _addresses.Now = [];
        await RunAsync(card.NetworkCommand);
        Assert.Contains("not in a network", card.Notice, StringComparison.Ordinal);
        _addresses.Now = [new(IPAddress.Parse("192.0.2.1"), "LAN"), new(IPAddress.Parse("192.0.2.2"), "VPN")];
        _dialogs.Pick = "192.0.2.2";
        await RunAsync(card.NetworkCommand);
        await StartAsync(card);
        Assert.Equal(IPAddress.Parse("192.0.2.2"), _port.Starts[2].Network);
    }

    [Fact]
    public async Task ThePortOfThisPc_NeedsAYesThatNamesIt_AndClosesAtOnce()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        Assert.Contains("no database", card.LimitsText, StringComparison.Ordinal);
        int inBox = TestServerElementCore.PortInBox(card.Id);
        (_dialogs.Prompt, _dialogs.Accept) = ("1433", false);
        await RunAsync(card.ReachCommand);
        Assert.Null(card.ReachText);
        string asked = Assert.Single(_dialogs.Asked);
        Assert.All(["port 1433", "read, change and delete", $"127.0.0.1,{inBox}"], w => Assert.Contains(w, asked, StringComparison.Ordinal));
        _dialogs.Accept = true;
        await RunAsync(card.ReachCommand);
        Assert.DoesNotContain("database", card.LimitsText, StringComparison.Ordinal);
        Assert.Contains($"port 1433 of this PC as 127.0.0.1:{inBox}", card.ReachText, StringComparison.Ordinal);
        await RunAsync(card.NetworkCommand);
        Assert.Contains("also reaches port 1433", _dialogs.Asked[^1], StringComparison.Ordinal);
        await StartAsync(card);
        Assert.Equal(new TestServerReach(1433, inBox), _port.Starts[0].Reach);
        await RunAsync(card.ReachCommand); // off, while it runs
        Assert.Null(_port.Runs[0].ReachesPort);
        Assert.Null(card.ReachText);
        Assert.NotNull(card.NetworkText); // the other one stays
        await RunAsync(card.StopCommand);
        await StartAsync(card);
        Assert.Equal((null, IPAddress.Parse("192.0.2.10")), (_port.Starts[1].Reach, _port.Starts[1].Network));
    }

    [Fact]
    public async Task AYes_IsForThisCardAsItIs_OnThisComputer()
    {
        TestServerElementViewModel card = await AllowedAsync();
        _dialogs.Prompt = "new-name";
        await RunAsync(card.RenameCommand); // the user's own change keeps it
        await RunAsync(card.HttpsCommand);
        await AssertAsync(card.Id, isOpen: true);

        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        TestServerElementViewModel copy = _h.Board.Items.OfType<TestServerElementViewModel>().Single(c => c.Id != card.Id);
        Assert.Equal(1433, TestServerElementCore.Load(await StoredAsync(copy)).Data.ReachPort);
        await AssertAsync(copy.Id, isOpen: false);

        // The same computer, opened again; then another one, where the card has the same id.
        using (var again = new TestServerRuns(_port, _state, _h.Items, _h.History, NullLogger<TestServerRuns>.Instance))
        using (var elsewhere = new TestServerRuns(_port, new State(), _h.Items, _h.History, NullLogger<TestServerRuns>.Instance))
        {
            await Task.WhenAll(again.Switches.LoadAsync(), elsewhere.Switches.LoadAsync());
            string text = await StoredAsync(card);
            Assert.NotNull(again.Switches.Get(card.Id, _pad.Id, text));
            Assert.Null(again.Switches.Get(card.Id, Guid.NewGuid(), text));
            Assert.Null(elsewhere.Switches.Get(card.Id, _pad.Id, text));
        }

        string other = TestServerKit.PublishStatic(Path.Combine(_folder, "Other"));
        await (Task)typeof(TestServerElementViewModel).GetMethod("UseFileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [other])!;
        await AssertAsync(card.Id, isOpen: false);

        TestServerElementViewModel deleted = await AllowedAsync();
        await DeleteAsync(deleted.Id);
        Assert.True(await _h.Board.UndoAsync());
        await Task.Delay(200);
        await AssertAsync(deleted.Id, isOpen: false);
    }

    [Fact]
    public async Task ACardThatSomebodyElseChanged_IsClosed_AlsoWhileItRuns()
    {
        TestServerElementViewModel card = await AllowedAsync();
        await StartAsync(card);
        PretendRun run = _port.Runs[^1];
        Assert.Equal(1433, run.ReachesPort);
        (CanvasItem before, CanvasItem after) = ((await _h.Items.GetByIdAsync(card.Id))!, (await _h.Items.GetByIdAsync(card.Id))!);
        Assert.NotSame(before, after);
        after.UpdateText(new TestServerElementCore(TestServerElementCore.Load(after.TextContent).Data with { ReachPort = 22 }).Save(), _h.Clock.UtcNow);
        await _h.Items.SaveAsync(after);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Agent", [before], [after], [], []));
        await Eventually.TrueAsync(() => run.NetworkAddress is null && run.ReachesPort is null);
        Assert.True(Card(card.Id).IsRunning);
        await RunAsync(Card(card.Id).StopCommand);
        await AssertAsync(card.Id, isOpen: false);
    }

    [Fact]
    public async Task AGuest_CanAllowNothing()
    {
        TestServerElementViewModel card = await AllowedAsync();
        int asked = _dialogs.Asked.Count;
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        foreach (ICommand command in new[] { card.PortCommand, card.NetworkCommand, card.ReachCommand })
        {
            Assert.False(command.CanExecute(null));
            await RunAsync(command);
        }

        Assert.Equal((asked, null, null), (_dialogs.Asked.Count, card.NetworkText, card.ReachText));
        Assert.Empty(MenuOf(card));
    }

    // ---------------------------------------------------------------- with a real nginx

    [NginxFact]
    public void ARealRun_AnswersTheCardsOwnRequest_AndNeverStallsTheWindow() => HiddenDesktop.Run(async () =>
    {
        UseReal();
        string app = TestServerKit.PublishApp(Path.Combine(_folder, "App"));
        for (int i = 0; i < 3000; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(app, $"file{i}.txt"), "x");
        }

        await File.WriteAllTextAsync(Path.Combine(app, "appsettings.json"), """{"Jwt":{"Key":"hunter2222"}}""");
        TestServerElementViewModel card = await AddAsync(app);
        (Window window, _) = await SmallCard.ShowAsync(card);
        await RunAsync(card.HttpsCommand);
        TimeSpan starting = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.StartCommand);
            await UntilAsync(() => card.IsRunning || card.Fault is not null);
        });
        Assert.Null(card.Fault);
        Assert.Contains("appsettings.json › Jwt:Key", card.SecretsText, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter", card.SecretsText, StringComparison.Ordinal);
        card.ShowsLog = true;
        Assert.Null(card.SecretsText);
        card.Request = "shop.example.com/login?a=1";
        await RunAsync(card.SendCommand);
        await Eventually.TrueAsync(() => card.Lines.Any(l => l.Text.Contains("app host=shop.example.com scheme=https path=/login?a=1", StringComparison.Ordinal)));
        card.Request = "http://user:pw@x";
        await RunAsync(card.SendCommand);
        await Eventually.TrueAsync(() => card.Lines.Any(l => l.Text.StartsWith("Write a host name", StringComparison.Ordinal)));

        TimeSpan flood = await UiPause.LongestAsync(() => Task.Run(() => Parallel.ForEachAsync(Enumerable.Range(0, 3000), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
            await TestServerKit.GetAsync(_http, _runs.Find(card.Id)!.Run!.Address, $"/{i}"))));
        await UntilAsync(() => card.Lines.Count == TestServerLog.MaxLines);
        TimeSpan stopping = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.StopCommand);
            await Eventually.TrueAsync(() => card.State == TestServerState.Stopped);
        });
        window.Close();
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_folder, "data", "TestServers")));
        output.WriteLine($"Longest pause: starting {starting.TotalMilliseconds:F0} ms, 3,000 requests with the log open {flood.TotalMilliseconds:F0} ms, stopping {stopping.TotalMilliseconds:F0} ms");
        Assert.All([starting, flood, stopping], p => Assert.InRange(p, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [NginxFact]
    public void Pictures() => HiddenDesktop.Run(async () =>
    {
        UseReal();
        Assert.Null(await _runs.SetNginxAsync(TestServerKit.Nginx!));
        string pfx = Path.Combine(_folder, "shop.example.com.pfx");
        using (RSA key = RSA.Create(2048))
        using (X509Certificate2 made = new CertificateRequest("CN=shop.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1)))
        {
            await File.WriteAllBytesAsync(pfx, made.Export(X509ContentType.Pfx, "x"));
        }

        string app = TestServerKit.PublishApp(Path.Combine(_folder, "App"));
        await File.WriteAllTextAsync(Path.Combine(app, "appsettings.json"), """{"ConnectionStrings":{"Shop":"Server=db;Password=hunter2222"},"Jwt":{"Key":"hunter3333"}}""");
        foreach (string theme in new[] { "Light", "Dark" })
        {
            await PictureAsync(await AddAsync(null), "empty", theme);
            await PictureAsync(await AddAsync(Site), "ready", theme);
            TestServerElementViewModel small = await AddAsync(Site);
            await StartAsync(small);
            await PictureAsync(small, "running", theme);
            await RunAsync(small.StopCommand);
            _addresses.Now = [new(IPAddress.IPv6Loopback, "Wi-Fi")]; // only this PC, also in a test
            (_dialogs.Prompt, _dialogs.Accept) = ("1433", true);
            TestServerElementViewModel open = await AddAsync(Site);
            await RunAsync(open.NetworkCommand);
            await RunAsync(open.ReachCommand);
            await PictureAsync(open, "open-ready", theme);
            await StartAsync(open);
            Assert.Null(open.Fault);
            await PictureAsync(open, "open-running", theme);
            (open.Title, open.Direction) = ("تجربة المتجر", FlowDirection.RightToLeft);
            await PictureAsync(open, "open-arabic", theme);
            await RunAsync(open.StopCommand);
            using (var other = new TcpListener(IPAddress.Loopback, 0))
            {
                other.Start();
                _dialogs.Prompt = ((IPEndPoint)other.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                TestServerElementViewModel taken = await AddAsync(Site);
                await RunAsync(taken.PortCommand);
                await StartAsync(taken);
                Assert.Contains("is taken", taken.Fault, StringComparison.Ordinal);
                await PictureAsync(taken, "port-taken", theme);
            }

            TestServerElementViewModel card = await AddAsync(Site, size: new Size(560, 340));
            await StartAsync(card);
            card.ShowsLog = true;
            card.Request = "shop.example.com/";
            await RunAsync(card.SendCommand);
            await TestServerKit.GetAsync(_http, _runs.Find(card.Id)!.Run!.Address, "/missing.png");
            await Eventually.TrueAsync(() => card.Lines.Any(l => l.Text.Contains("missing.png", StringComparison.Ordinal)));
            await PictureAsync(card, "log", theme);
            await RunAsync(card.StopCommand);

            TestServerElementViewModel secure = await AddAsync(app, "admin");
            await RunAsync(secure.HttpsCommand);
            await StartAsync(secure);
            await PictureAsync(secure, "https-secrets", theme);
            await RunAsync(secure.StopCommand);
            _picker.File = pfx;
            _dialogs.Pick = "own";
            await RunAsync(secure.CertificateCommand);
            await RunAsync(secure.StartCommand);
            await PictureAsync(secure, "own-certificate", theme);

            string broken = TestServerKit.PublishApp(Path.Combine(_folder, "Broken" + theme));
            File.Delete(Path.Combine(broken, "Maswadda.LauncherTestProgram.dll"));
            TestServerElementViewModel failed = await AddAsync(broken, "broken");
            await StartAsync(failed);
            failed.ShowsLog = true;
            await Eventually.TrueAsync(() => failed.Lines.Count > 0);
            await PictureAsync(failed, "failed", theme);

            TestServerElementViewModel arabic = await AddAsync(Site);
            (arabic.Title, arabic.Direction) = ("تجربة المتجر", FlowDirection.RightToLeft);
            await StartAsync(arabic);
            await PictureAsync(arabic, "arabic", theme);
            await RunAsync(arabic.StopCommand);
        }

        _port.Real = null;
        TestServerElementViewModel starting = await AddAsync(Site);
        await RunAsync(starting.StartCommand);
        await Eventually.TrueAsync(() => starting.Progress == "Copying… 40%");
        await PictureAsync(starting, "starting", "Light");
        await RunAsync(starting.StopCommand);
        _port.Problem = "x";
        await RunAsync(starting.StartCommand);
        await PictureAsync(starting, "needs-nginx", "Light");

        async Task StartAsync(TestServerElementViewModel card)
        {
            await RunAsync(card.StartCommand);
            await UntilAsync(() => card.IsRunning || card.Fault is not null);
        }

        async Task PictureAsync(TestServerElementViewModel card, string name, string theme)
        {
            (Window window, _) = await SmallCard.ShowAsync(card, theme);
            (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
            window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
            await HiddenDesktop.SettleAsync();
            await Task.Delay(400);
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
            window.Close();
        }
    });

    // ---------------------------------------------------------------- helpers

    private void UseReal()
    {
        _port.Real = new Maswadda.Infrastructure.TestServers.TestServers(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_folder, "data") });
        Assert.Null(_runs.SetNginxAsync(TestServerKit.Nginx!).GetAwaiter().GetResult());
    }

    private async Task<string> StoredAsync(TestServerElementViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;

    private async Task StartAsync(TestServerElementViewModel card)
    {
        int before = _port.Starts.Count;
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => _port.Starts.Count == before + 1);
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
    }

    /// <summary>A card with a yes for the network and for port 1433.</summary>
    private async Task<TestServerElementViewModel> AllowedAsync()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        (_dialogs.Prompt, _dialogs.Accept) = ("1433", true);
        await RunAsync(card.NetworkCommand);
        await RunAsync(card.ReachCommand);
        await AssertAsync(card.Id, isOpen: true);
        return card;
    }

    private async Task AssertAsync(Guid id, bool isOpen)
    {
        TestServerElementViewModel card = Card(id);
        Assert.Equal((isOpen, isOpen), (card.NetworkText is not null, card.ReachText is not null));
        int before = _port.Starts.Count;
        await StartAsync(card);
        Assert.Equal((isOpen, isOpen), (_port.Starts[before].Network is not null, _port.Starts[before].Reach is not null));
        await RunAsync(card.StopCommand);
        await Eventually.TrueAsync(() => card.State == TestServerState.Stopped);
    }

    private async Task<TestServerElementViewModel> RunningAsync()
    {
        TestServerElementViewModel card = await AddAsync(Site);
        int before = _port.Starts.Count;
        await RunAsync(card.StartCommand);
        await Eventually.TrueAsync(() => _port.Starts.Count == before + 1);
        _port.Go();
        await Eventually.TrueAsync(() => card.IsRunning);
        return card;
    }

    private async Task<TestServerElementViewModel> AddAsync(string? folder, string name = "shop", Size? size = null)
    {
        var core = new TestServerElementCore(new TestServerElementData { Folder = folder, Name = folder is null ? null : name });
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.TestServer, "Test Server", CanvasRect.Create(0, 0, size?.Width ?? 440, size?.Height ?? 200), StorageMode.Inline, _h.Clock.UtcNow, core.Save());
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return Card(item.Id);
    }

    private TestServerElementViewModel Card(Guid id) => _h.Board.Items.OfType<TestServerElementViewModel>().Single(c => c.Id == id);

    private List<string> MenuOf(TestServerElementViewModel card)
    {
        var list = new ActionList();
        typeof(TestServerElementViewModel).GetMethod("ContributeActions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [list, _h.Board.CreateActionContext()]);
        return [.. list.Build(ActionPlacement.ContextMenu).Select(a => a.Id).Where(i => i.StartsWith("testserver.", StringComparison.Ordinal))];
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; !done(); i++)
        {
            Assert.True(i < 1200, "It took longer than a minute.");
            await Task.Delay(50);
        }
    }

    private async Task DeleteAsync(Guid id)
    {
        _h.Board.SelectByIds([id]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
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

    private sealed class PretendServers : ITestServerPort
    {
        private TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ITestServerPort? Real { get; set; }

        public string? Problem { get; set; }

        public Exception? Fails { get; set; }

        public int GivenUp { get; private set; }

        public List<TestServerStart> Starts { get; } = [];

        public List<PretendRun> Runs { get; } = [];

        public void Go() => Interlocked.Exchange(ref _go, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).SetResult();

        public string? NginxProblem(string? folder) => Real is null ? Problem : Real.NginxProblem(folder);

        public Task CleanUpAsync() => Task.CompletedTask;

        public async Task<ITestServerRun> StartAsync(TestServerStart start, TestServerLog log, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            if (Real is not null)
            {
                return await Real.StartAsync(start, log, progress, ct);
            }

            Task go = _go.Task;
            Starts.Add(start);
            log.Add("a line of the log");
            progress?.Report("Copying… 40%");
            if (Fails is not null)
            {
                throw Fails;
            }

            try
            {
                await go.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                GivenUp++;
                throw;
            }

            var run = new PretendRun(start);
            Runs.Add(run);
            return run;
        }
    }

    private sealed class PretendRun(TestServerStart start) : ITestServerRun
    {
        private readonly TaskCompletionSource<string> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsDisposed { get; private set; }

        public Uri Address { get; } = new($"http://{start.Name}.localhost:21000/");

        public Uri? SecureAddress { get; } = start.Https ? new($"https://{start.Name}.localhost:21001/") : null;

        public Uri? NetworkAddress { get; private set; } = start.Network is { } address ? new($"{(start.Https ? "https" : "http")}://{address}:{(start.Https ? 21001 : 21000)}/") : null;

        public int? ReachesPort { get; private set; } = start.Reach?.Port;

        public void CloseToNetwork() => NetworkAddress = null;

        public void CloseWayOut() => ReachesPort = null;

        public IReadOnlyList<string> Secrets => [];

        public Task<string> Ended => _ended.Task;

        public void End(string reason) => _ended.SetResult(reason);

        public void Dispose() => IsDisposed = true;
    }

    private sealed class State : IUiStateStore
    {
        private readonly ConcurrentDictionary<string, object> _all = new();

        public Task<T?> LoadAsync<T>(string key, CancellationToken ct = default) where T : class => Task.FromResult(_all.GetValueOrDefault(key) as T);

        public Task SaveAsync<T>(string key, T value, CancellationToken ct = default) where T : class
        {
            _all[key] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>What the PC would have in its network. The pretend server opens nothing; the real one gets ::1.</summary>
    private sealed class Addresses : IShareAddresses
    {
        public IReadOnlyList<ShareAddress> Now { get; set; } = [new(IPAddress.Parse("192.0.2.10"), "Wi-Fi")];

        public IReadOnlyList<ShareAddress> All() => Now;
    }

    private sealed class Picker : IElementFilePicker
    {
        public string? File { get; set; }

        public string? PickSaveFile(string title, string filter, string suggestedFileName) => null;

        public string? PickOpenFile(string title, string filter) => File;
    }

    private sealed class Answers : IDialogService
    {
        public bool Accept { get; set; } = true;

        public string? Prompt { get; set; }

        public string? Pick { get; set; }

        public List<string> Asked { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
        {
            Asked.Add($"{title}\n{message}");
            return Task.FromResult(Accept);
        }

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") => Task.FromResult(Prompt);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
            Task.FromResult(choices.FirstOrDefault(c => c.Key == Pick));
    }
}
