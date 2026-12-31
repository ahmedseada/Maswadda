using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Automation;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.TestServers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Deploy;

/// <summary>The card with a pretend IIS, a pretend publisher and real folders for the published files.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed partial class DeployCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string OwnProcess = "MASWADDA_DEPLOY_MENUS";
    private const string Password = "planted-password";

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaDeployCard_").FullName;
    private readonly DeployAnswers _dialogs = new();
    private readonly PretendIis _iis = new();
    private readonly PretendPublisher _publisher = new();
    private readonly PretendWindows _windows = new();
    private readonly Creation _creation = new();
    private readonly PretendPublishFolder _published = new();
    private readonly FakeState _state = new();
    private readonly PretendChanges _changes = new();
    private PretendFiles _files = null!;
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;
    private DeployRuns _runs = null!;
    private bool _isDisposed;

    public async Task InitializeAsync()
    {
        _files = new PretendFiles(_folder);
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, tools: new ElementTools(dialogs: _dialogs), appServices: h =>
        {
            _runs = Runs(h);
            return new DictionaryServiceProvider(h.Services).Add(_runs).Add<IClipboardPort>(h.Clipboard).Add<IShellLauncherPort>(h.Shell).Add(MakeVariables(h)).Add<ISourceOutputs>(new SourceOutputs(Bin, new PretendGit())).Add<ISourceChanges>(_changes);
        });
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
        _h.Board.CreationServices = _creation;
        _windows.Place = _ => { };
    }

    public async Task DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _runs.Dispose();
        await _h.DisposeAsync();
        _store.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task OpeningAPad_AsksWindowsForNothing_UntilConnectIsClicked()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.RefreshCommand);
        await RunAsync(card.RefreshCommand);
        Assert.Equal((0, 0), (_iis.Connects, _iis.Asked));
        Assert.True(card.ShowsConnect);
        Assert.Equal("Not checked", card.Rows[0].StateText);

        _iis.ConnectFails = new DeployException("An administrator is needed, and the answer was no.");
        await RunAsync(card.ConnectCommand);
        Assert.Equal("An administrator is needed, and the answer was no.", card.Notice);
        Assert.True(card.ShowsConnect);
        _iis.ConnectFails = null;
        await RunAsync(card.ConnectCommand);
        Assert.False(card.ShowsConnect);
        Assert.Null(card.Notice);
        Assert.Equal("Not deployed", card.Rows[0].StateText);
        Assert.Empty(_iis.Taken());

        // The helper ended: what was known is not shown as true any more.
        _iis.Readiness = _iis.Readiness with { Connected = false };
        await RunAsync(card.RefreshCommand);
        Assert.Equal((true, "Not checked", 2), (card.ShowsConnect, card.Rows[0].StateText, _iis.Connects));
    }

    [Fact]
    public async Task InAnExportedAppAsAdministrator_ItConnectsByItself_AndFindsWhatIsThere()
    {
        DeployProject project = Project("shop");
        _iis.Install(Installed(project, project.Versions[0], new("Default Web Site", "/shop", 80, "", "shop")), new(DeployState.Running, null, project.Versions[0].Id, new Uri("http://localhost/shop")));
        using DeployRuns runs = Runs(_h, connectsByItself: true);
        await runs.RefreshAsync([project.Id]);
        await runs.RefreshAsync([project.Id]);
        Assert.Equal((1, DeployState.Running, "Default Web Site"), (_iis.Connects, runs.StatusOf(project.Id)!.State, runs.InstalledOf(project.Id)!.Target.Site));
    }

    /// <summary>As App.xaml.cs registers it.</summary>
    [Fact]
    public void TheApp_CanMakeIt()
    {
        var services = new ServiceCollection();
        services.AddLogging().AddSingleton(_h.Items).AddSingleton<ICardGraphRewriter>(Rewriter(_h)).AddSingleton<ICanvasChangeHistory>(_h.History).AddSingleton<IDateTimeProvider>(_h.Clock)
            .AddSingleton<IDialogService>(_dialogs).AddSingleton<IIisManager>(_iis).AddSingleton<IDeployFiles>(_files).AddSingleton<IDeployPublisher>(_publisher)
            .AddSingleton(sp => ActivatorUtilities.CreateInstance<DeployRuns>(sp, true)).AddSingleton<IDeployCards, DeployCards>();
        using ServiceProvider made = services.BuildServiceProvider();
        DeployRuns runs = made.GetRequiredService<DeployRuns>();
        Assert.Equal((true, _iis, _files, _publisher), (runs.ConnectsByItself, runs.Iis, runs.Files, runs.Publisher));
        Assert.IsType<DeployCards>(made.GetRequiredService<IDeployCards>());
    }

    [Fact]
    public async Task WithoutIisOrTheBundle_ItSaysSo_AndInstallsNothing()
    {
        _iis.Readiness = new(false, false, false);
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.ConnectCommand);
        Assert.True(card.NeedsIis && !card.ShowsConnect);
        Assert.Equal(0, _iis.Connects);
        string opened = "";
        card.OpenAddress = a => opened = a;
        await RunAsync(card.OpenIisPageCommand);
        Assert.StartsWith("https://learn.microsoft.com/", opened, StringComparison.Ordinal);

        _iis.Readiness = new(true, false, false);
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.True(card.NeedsBundle);
        Assert.Contains("Hosting Bundle", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_iis.Deployed);
    }

    [Fact]
    public async Task AProject_IsAdded_Published_Deployed_StoppedAndStarted()
    {
        DeployElementViewModel card = await AddAsync();
        Assert.True(card.ShowsHint);
        _publisher.Choices = _publisher.Choices with { Environments = ["production", "staging"] };
        _creation.Folder = Path.Combine(_folder, "work", "shop");
        await RunAsync(card.AddFolderCommand);
        Assert.Equal((false, 0, "production"), (card.ShowsUpdate, _publisher.Requests.Count, Assert.Single(card.Rows).Project.Environment)); // only added
        card.Rows[0].OpenStop = DeployPlaceInLine.Source; // where its environment is
        await Eventually.TrueAsync(() => card.Rows[0].HasEnvironments);
        await RunAsync(card.Rows[0].EnvironmentChoices.Single(a => a.Label == "staging").Command!);
        await RunAsync(card.Rows[0].PublishCommand);
        Assert.False(card.ShowsUpdate);
        Assert.Empty(_iis.Taken());
        DeployRow row = Assert.Single(card.Rows);
        Assert.Equal(("shop", "staging", 1), (row.Name, row.Project.Environment, row.Project.Versions.Count));
        Assert.True(File.Exists(Path.Combine(_files.FolderOf(card.Id, row.Project.Id, row.Newest!.Id), "shop.dll")));

        _windows.Place = w =>
        {
            w.IsDefaultSite = true;
            w.Path = "/group/shop";
            w.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
            w.Account.UserName = @"CORP\svc";
        };
        _windows.Password = Password;
        await RunAsync(row.DeployCommand);
        Assert.Equal(["create pool shop ServiceAccount CORP\\svc", "deploy shop Default Web Site/group/shop"], _iis.Taken());
        Assert.Equal(Password, _iis.LastPassword);
        Assert.Equal(("Running", "http://localhost/group/shop", true), (row.StateText, row.Address, row.IsUp));
        string stored = await StoredAsync(card.Id);
        Assert.Contains("CORP", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("Running", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(_runs.Find(row.Project.Id)!.Lines(), l => l.Text.Contains(Password, StringComparison.Ordinal));

        // A new version goes to the same place without a question.
        _windows.Places.Clear();
        Assert.True(row.DeployCommand.CanExecute(null));
        await RunAsync(row.PublishAndDeployCommand);
        Assert.Empty(_windows.Places);
        Assert.Equal((1, 2), (row.Project.Versions.Count, _publisher.Requests.Count));
        Assert.Equal(row.Newest!.Id, row.Live);

        _iis.Taken();
        await RunAsync(row.ToggleCommand);
        Assert.Equal(["stop pool shop"], _iis.Taken());
        await RunAsync(row.RestartCommand);
        Assert.Equal(["recycle pool shop"], _iis.Taken());

        await RunAsync(row.RemoveFromIisCommand);
        Assert.Equal(["remove shop"], _iis.Taken());
        Assert.Equal("Not deployed", row.StateText);
        Assert.Single(card.Rows);
    }

    [Fact]
    public async Task AWebsiteOfItsOwn_IsStoppedAsAWebsite_AndASharedPoolAsksFirst()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"));
        await RunAsync(card.Rows[0].DeployCommand);
        _windows.Place = w => (w.IsDefaultSite, w.Pool) = (true, "DefaultAppPool");
        await RunAsync(card.Rows[1].DeployCommand);
        _iis.Taken();
        await RunAsync(card.Rows[0].ToggleCommand);
        Assert.Equal(["stop site shop"], _iis.Taken());
        Assert.Equal(("Stopped", "Start"), (card.Rows[0].StateText, card.Rows[0].ToggleText));
        await RunAsync(card.Rows[0].ToggleCommand);
        Assert.Equal(["start site shop"], _iis.Taken());

        _dialogs.Accept = false;
        _dialogs.Asked.Clear();
        await RunAsync(card.Rows[1].ToggleCommand);
        Assert.Empty(_iis.Taken());
        Assert.Contains("DefaultAppPool", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Moving_LeavesTheOldPlace_WithTheVersionThatRuns()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 2));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        string live = row.Live!;
        _iis.Taken();
        _windows.Place = w => (w.IsDefaultSite, w.Path) = (true, "/shop");
        await RunAsync(row.PlaceCommand);
        Assert.Equal(["deploy shop Default Web Site/shop"], _iis.Taken()); // the helper leaves the old place itself, once the new one is there
        Assert.Equal((live, "http://localhost/shop"), (row.Live, row.Address));

        // A backup belongs to its place, so there is none here yet.
        Assert.Equal(("None yet", "The next deploy keeps what is live now as the backup"), (BackupOf(row).Value, BackupOf(row).Tip));
        Assert.False(row.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task ANewPortOfItsOwnWebsite_IsSetBeforeTheDeploy()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        _iis.Taken();
        _windows.Place = w => w.Port = "8099";
        await RunAsync(card.Rows[0].PlaceCommand);
        Assert.Equal(["bindings shop http::8099", "deploy shop shop/"], _iis.Taken());
    }

    [Fact]
    public async Task WhatNoDeployCardMade_IsReplacedOnlyAfterAYesThatNamesIt()
    {
        _iis.Sites[0] = _iis.Sites[0] with { Applications = [.. _iis.Sites[0].Applications, new("/old", "DefaultAppPool", @"C:\old", false)] };
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api") with { Target = new("Default Web Site", "/old", 80, "", "api") });
        _windows.Place = w => (w.IsDefaultSite, w.Path) = (true, "/old");
        _dialogs.Accept = false;
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Empty(_iis.Taken());
        Assert.Contains("Default Web Site/old", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Contains("puts it back", _dialogs.Asked[0], StringComparison.Ordinal);

        // A place that the card remembers from another computer is no yes either.
        await DeployAllAsync(card);
        Assert.Empty(_iis.Taken());
        _dialogs.Accept = true;
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Equal("deploy shop Default Web Site/old", _iis.Taken()[^1]);
    }

    [Fact]
    public async Task Warnings_Stay_AndAnAddressInAMessage_CanBeOpened()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        string opened = "";
        card.OpenAddress = a => opened = a;
        _iis.DeployFails = new DeployException("Install it from https://www.iis.net/downloads/microsoft/url-rewrite and deploy again.");
        await RunAsync(row.DeployCommand);
        await RunAsync(row.Trouble!.Others.Single(a => a.Label == "Open www.iis.net").Command!);
        Assert.Equal("https://www.iis.net/downloads/microsoft/url-rewrite", opened);

        _iis.DeployFails = null;
        _iis.Steps.Add("Warning: the rule “SPA” leads to /, which is the website above.");
        await RunAsync(row.DeployCommand);
        await RunAsync(card.RefreshCommand);
        Assert.StartsWith("Warning: the rule", row.Warnings, StringComparison.Ordinal);
        Assert.Equal((row.Warnings, false, DeployPlaceInLine.Live), (row.Trouble!.Text, row.Trouble.IsBad, row.Trouble.At));
        await RunAsync(row.Trouble.Others.Single(a => a.Label == "OK").Command!);
        await RunAsync(card.RefreshCommand);
        Assert.Null(row.Trouble); // it was read

        _iis.Set(row.Project.Id, new(DeployState.Deployed, "It has not answered yet.", row.Live));
        await RunAsync(card.RefreshCommand);
        Assert.Equal((DeployTone.Good, false, "It has not answered yet."), (row.Tone, row.Trouble!.IsBad, row.Trouble.Text));
    }

    [Fact]
    public async Task Watching_ReadsIis_AndAsksTheProjectsOnlyWhenSomethingChanged()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        await RunAsync(card.RefreshCommand); // after the look in the background
        int asked = _iis.Asked;
        for (int i = 0; i < 5; i++)
        {
            await RunAsync(card.WatchCommand);
        }

        Assert.Equal(asked, _iis.Asked);
        await _iis.StopSiteAsync("shop"); // somebody else, in IIS Manager
        await RunAsync(card.WatchCommand);
        Assert.Equal((asked + 1, "Stopped"), (_iis.Asked, card.Rows[0].StateText));
        await RunAsync(card.RefreshCommand);
        Assert.Equal(asked + 2, _iis.Asked);
        _iis.Readiness = _iis.Readiness with { Connected = false };
        await RunAsync(card.WatchCommand);
        Assert.True(card.ShowsConnect);
    }

    [Fact]
    public async Task AFailure_SaysWhyAtItsStop_WithWhatHelps_AndTheNextTryClearsIt()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        _iis.DeployFails = new DeployException("The port is taken.");
        await RunAsync(row.DeployCommand);
        Assert.Equal(("Deploy failed", DeployTone.Bad, "The port is taken.", DeployPlaceInLine.Deploy, "Deploy again"), (row.StateText, row.Tone, row.Trouble!.Text, row.Trouble.At, row.Trouble.Fix!.Label));
        Assert.Equal((DeployWayState.Failed, true), (row.DeployWay.State, row.IsOpen));
        _iis.DeployFails = null;
        await RunAsync(row.Trouble.Fix.Command!);
        Assert.Equal(("Running", null, null), (row.StateText, row.Reason, row.Trouble));

        _iis.Set(row.Project.Id, new(DeployState.FailedToStart, "It needs .NET 11.", row.Live));
        await RunAsync(card.RefreshCommand);
        Assert.Equal(("Failed to start", "It needs .NET 11."), (row.StateText, row.Reason));
        _iis.Set(row.Project.Id, new(DeployState.Missing));
        await RunAsync(card.RefreshCommand);
        Assert.Equal(DeployTone.Bad, row.Tone);
    }

    [Fact]
    public async Task APublish_CanBeCancelled_AndGoesOnWhenThePadIsClosed()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: "x"));
        DeployRow row = card.Rows[0];
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string kept = row.Newest!.Id;
        Task first = RunAsync(row.PublishCommand);
        await Eventually.TrueAsync(() => row.IsBusy && row.Step == "Building…");
        Assert.False(row.DeployCommand.CanExecute(null));
        await RunAsync(row.CancelCommand);
        await first;
        Assert.Equal((false, 1, null), (row.IsBusy, row.Project.Versions.Count, row.Reason));

        Task second = RunAsync(row.PublishCommand);
        await Eventually.TrueAsync(() => row.IsBusy);
        await _h.Main.ShowPadAsync(_other.Id);
        await Eventually.TrueAsync(() => _h.Board.Items.Count == 0);
        _publisher.Gate.SetResult();
        await second;
        Assert.NotEqual(kept, Assert.Single(DeployElementCore.Load(await StoredAsync(card.Id)).Data.Projects[0].Versions).Id);
    }

    [Fact]
    public async Task DeployAll_ShowsWhatItWouldDo_AndTakesOnlyWhatIsNew()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"), Project("web"));
        await RunAsync(card.Rows[0].DeployCommand);
        _iis.Taken();
        _dialogs.Asked.Clear();
        await RunAsync(card.DeployAllCommand);
        Assert.Equal([(false, "Up to date"), (true, "2 Nov is ready, asks where it goes"), (true, "2 Nov is ready, asks where it goes")], card.Update!.Items.Select(i => (i.Deploys, i.Why.Replace("1 Nov", "2 Nov", StringComparison.Ordinal))));
        Assert.Equal("Deploy 2", card.Update.DoText);
        await RunAsync(card.Update.AcceptCommand);
        Assert.Equal(["deploy api api/", "deploy web web/"], _iis.Taken().Where(c => c.StartsWith("deploy", StringComparison.Ordinal)).Order());
        Assert.Empty(_dialogs.Asked); // what it showed was the question
        Assert.True(card.DeployAllCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(IisIdentity.ApplicationPool, "")]
    [InlineData(IisIdentity.ServiceAccount, "CORP\\svc")]
    public async Task DeployAll_MakesASharedNewPoolOnce_AndAsksForItsAccountOnce(IisIdentity identity, string user)
    {
        DeployElementViewModel card = await AddAsync(Shared("api"), Shared("web"));
        int asked = 0;
        await _runs.ChangeAsync(card.Id, "Account", core => core.SetAccount("both", identity, user));
        _windows.Place = _ => asked++;
        _windows.Password = Password;
        await DeployAllAsync(card);
        Assert.All(card.Rows, r => Assert.Null(r.Reason));
        string[] deploys = ["deploy api Default Web Site/group/api", "deploy web Default Web Site/group/web"];
        Assert.Equal(identity == IisIdentity.ServiceAccount ? ["create pool both ServiceAccount CORP\\svc", .. deploys] : deploys, _iis.Taken().Order());
        Assert.Equal(identity == IisIdentity.ServiceAccount ? 1 : 0, asked);

        DeployProject Shared(string name) => Project(name) with { Target = new("Default Web Site", "/group/" + name, 80, "", "both") };
    }

    /// <summary>The state of the others is looked at in the background, and what an older look says is not believed.</summary>
    [Theory]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("switch")]
    [InlineData("deploy")]
    [InlineData("remove")]
    [InlineData("stop in IIS")]
    [InlineData("recycle in IIS")]
    [InlineData("remove in IIS")]
    public async Task AnAction_DoesNotWait_ForAnotherProjectThatIsSlow(string what)
    {
        DeployProject[] projects = [Shared("api"), Shared("web"), Project("slow")];
        DeployElementViewModel card = await AddAsync(projects);
        await DeployAllAsync(card);
        (DeployRow api, DeployRow web, Guid slow) = (card.Rows[0], card.Rows[1], projects[2].Id);
        if (what == "switch")
        {
            _iis.Install(_runs.InstalledOf(api.Project.Id)! with { Versions = api.Project.Versions, Backup = api.Project.Versions[1].Id }, _runs.StatusOf(api.Project.Id)!);
        }

        await RunAsync(card.RefreshCommand);
        if (what.EndsWith("IIS", StringComparison.Ordinal))
        {
            await RunAsync(card.ShowIisCommand);
            await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 0);
        }

        await RunAsync(card.RefreshCommand);
        TaskCompletionSource gate = _iis.SlowProjects[slow] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = _iis.Asked;
        Task old = RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => _iis.Asked > asked);
        ICommand command = what switch
        {
            "stop" => api.ToggleCommand,
            "restart" => api.RestartCommand,
            "switch" => api.RestoreCommand,
            "deploy" => api.PlaceCommand,
            "remove" => api.RemoveFromIisCommand,
            "stop in IIS" => Pool().ToggleCommand,
            "recycle in IIS" => Pool().RecycleCommand,
            _ => card.Iis!.Rows.Single(r => r.Name == "/group/api").BuildMenu().Single(a => a.Id == "iis.remove").Command!
        };
        Task action = RunAsync(command);
        try
        {
            Assert.Same(action, await Task.WhenAny(action, Task.Delay(TimeSpan.FromSeconds(5))));
            Check();
        }
        finally
        {
            gate.TrySetResult();
        }

        // The old look ends now, and it says how things were before.
        await old;
        Check();
        await RunAsync(card.RefreshCommand);
        Check();

        void Check()
        {
            string both = what.StartsWith("stop", StringComparison.Ordinal) ? "Stopped" : "Running";
            Assert.Equal((what.StartsWith("remove", StringComparison.Ordinal) ? "Not deployed" : both, both), (api.StateText, web.StateText));
            Assert.Equal(!what.StartsWith("remove", StringComparison.Ordinal), api.ToggleCommand.CanExecute(null));
            Assert.True(web.ToggleCommand.CanExecute(null));
            Assert.Equal(both == "Stopped" ? "Start" : "Stop", web.ToggleText);
            Assert.Equal(api.Project.Versions[what == "switch" ? 1 : 0].Id, what.StartsWith("remove", StringComparison.Ordinal) ? api.Project.Versions[0].Id : api.Live);
            if (what is "stop in IIS")
            {
                Assert.Equal(("Start", true), (Pool().ToggleText, Pool().ToggleCommand.CanExecute(null)));
            }
        }

        DeployIisRow Pool() => card.Iis!.Rows.Single(r => r is { Name: "both", IsPool: true });

        DeployProject Shared(string name) => Project(name, versions: 2) with { Target = new("Default Web Site", "/group/" + name, 80, "", "both") };
    }

    [Fact]
    public async Task WhatAnotherCopyDeployed_IsKnownBeforeTheProjectAnswers()
    {
        DeployProject[] projects = [Project("shop", versions: 2), Project("api")];
        DeployElementViewModel card = await AddAsync(projects);
        await DeployAllAsync(card);
        InstalledProject shop = _runs.InstalledOf(projects[0].Id)!;
        _iis.Install(shop with { LiveVersion = projects[0].Versions[1].Id }, new(DeployState.Running, null, projects[0].Versions[1].Id));
        await RunAsync(card.RefreshCommand);
        _iis.Taken();
        _dialogs.Asked.Clear();
        Assert.True(card.DeployAllCommand.CanExecute(null));

        _iis.Install(shop, new(DeployState.Running, null, shop.LiveVersion));
        TaskCompletionSource gate = _iis.SlowProjects[projects[0].Id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await RunAsync(card.DeployAllCommand);
        Assert.Equal((shop.LiveVersion, "Running"), (card.Rows[0].Live, card.Rows[0].StateText));
        Assert.Empty(_iis.Taken());
        Assert.Empty(_dialogs.Asked);
        Assert.Equal("Deploy 2 again", card.Update!.DoText); // the other copy did it, and the card knows
        gate.SetResult();
    }

    [Fact]
    public async Task ASecondClick_WaitsForTheNewState_AndAnOldStateIsNotActedOn()
    {
        DeployProject[] projects = [Shared("api"), Shared("web")];
        DeployElementViewModel card = await AddAsync(projects);
        await DeployAllAsync(card);
        await RunAsync(card.RefreshCommand);
        (DeployRow api, DeployRow web) = (card.Rows[0], card.Rows[1]);
        _iis.Taken();
        TaskCompletionSource gate = _iis.SlowProjects[projects[1].Id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task stop = RunAsync(api.ToggleCommand);
        await Eventually.TrueAsync(() => _iis.Calls.Count > 0);
        Assert.All([api, web], r => Assert.False(r.ToggleCommand.CanExecute(null) || r.RemoveFromIisCommand.CanExecute(null) || r.DeployCommand.CanExecute(null)));
        gate.SetResult();
        _iis.SlowProjects.Clear();
        await stop;
        Assert.All([api, web], r => Assert.Equal(("Start", true), (r.ToggleText, r.ToggleCommand.CanExecute(null))));
        Assert.Equal(["stop pool both"], _iis.Taken());

        // A menu that was opened before says "Start" until it closes, whatever happens meanwhile.
        ICommand start = web.BuildMenu().Single(a => a.Id == "deploy.toggle").Command!;
        await RunAsync(web.ToggleCommand);
        Assert.Equal(["start pool both"], _iis.Taken());
        await RunAsync(start);
        Assert.Empty(_iis.Taken());
        await RunAsync(web.ToggleCommand);
        Assert.Equal(["stop pool both"], _iis.Taken());

        // Somebody started it in IIS Manager, and the card has not looked yet: "Start" must not touch what runs.
        await _iis.StartPoolAsync("both");
        _iis.Taken();
        _dialogs.Asked.Clear();
        await RunAsync(web.ToggleCommand);
        Assert.Empty(_iis.Taken());
        Assert.Empty(_dialogs.Asked);
        Assert.All([api, web], r => Assert.Equal(("Running", "Stop"), (r.StateText, r.ToggleText)));

        DeployProject Shared(string name) => Project(name) with { Target = new("Default Web Site", "/group/" + name, 80, "", "both") };
    }

    [Fact]
    public async Task VersionsOfTheSameMinute_ShowTheirSeconds_EverywhereTheirDateIs()
    {
        DateTimeOffset at = new(2026, 12, 30, 14, 45, 3, TimeSpan.Zero);
        DeployProject project = Project("shop") with { Versions = [.. new[] { at.AddSeconds(20).AddMilliseconds(7), at.AddSeconds(20), at, at.AddMinutes(-1) }.Select(d => new DeployVersion(PretendFiles.IdOf(d), d, "Release", 1_000_000, 8))] };
        DeployElementViewModel card = await AddAsync(project);
        DeployRow row = card.Rows[0];
        string minute = at.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"The version of {minute}:23.007", row.DeployWay.Tip);
        await RunAsync(row.DeployCommand);
        _iis.Install(_runs.InstalledOf(project.Id)! with { Versions = [project.Versions[0], project.Versions[1]], Backup = project.Versions[1].Id }, _runs.StatusOf(project.Id)!);
        await RunAsync(card.RefreshCommand);
        Assert.Contains($"{minute}:23.007", row.LiveStop.Tip, StringComparison.Ordinal);
        Assert.Contains($"{minute}:23.000", BackupOf(row).Tip, StringComparison.Ordinal);

        await RunAsync(row.RestoreCommand);
        Assert.Contains(row.Run!.Lines(), l => l.Text == $"Restoring the version of {minute}:23.000…");
        _dialogs.Asked.Clear();
        await RunAsync(row.DeleteBackupCommand);
        Assert.Contains($"{minute}:23.007,", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal("None yet", BackupOf(row).Value);
    }

    [Fact]
    public async Task TheBackup_IsRestored_AndDeletedAfterAQuestion_AndTheLiveOneStays()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")));
        DeployRow row = card.Rows[0];
        await RunAsync(row.LiveStopCommand);
        Assert.Equal(("Not checked", false, "Connect to IIS first"), (row.LiveStop.Text, row.RestoreCommand.CanExecute(null), row.ToggleTip));
        Assert.DoesNotContain(row.Facts!, f => f.Label == "Backup"); // it is in IIS
        await RunAsync(card.ConnectCommand);
        Assert.Equal(("Not deployed", null), (row.LiveStop.Text, card.Note));

        await RunAsync(row.DeployCommand);
        string first = row.Live!;
        Assert.Equal(("None yet", DeployWayState.Quiet), (BackupOf(row).Value, row.DeployWay.State));
        await RunAsync(row.PublishCommand);
        string second = Assert.Single(row.Project.Versions).Id;
        Assert.False(Directory.Exists(_files.FolderOf(card.Id, row.Project.Id, first))); // the card holds only the newest, and IIS the rest
        Assert.Equal((DeployWayState.Waiting, "New"), (row.DeployWay.State, row.PublishedStop.Detail));
        await RunAsync(row.DeployCommand);
        Assert.Equal((second, first), (row.Live, row.Installed!.Backup));
        Assert.Equal(["Restore", "Delete…"], BackupOf(row).Actions.Select(a => a.Label));

        _iis.Taken();
        await RunAsync(row.RestoreCommand);
        Assert.Equal([$"switch {first}"], _iis.Taken());
        Assert.Equal((first, second), (row.Live, row.Installed!.Backup));
        Assert.StartsWith("Running ", row.LiveStop.Text, StringComparison.Ordinal); // which one, because it is not the newest
        Assert.Equal((false, DeployWayState.Quiet), (row.HasNew, row.DeployWay.State)); // it was live, and the user went back

        _dialogs.Asked.Clear();
        _dialogs.Accept = false;
        await RunAsync(row.DeleteBackupCommand);
        Assert.Contains("Delete the backup of shop?", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Empty(_iis.Taken());
        _dialogs.Accept = true;
        await RunAsync(row.DeleteBackupCommand);
        Assert.Equal([$"delete version {second}"], _iis.Taken());
        Assert.Equal("None yet", BackupOf(row).Value);
        Assert.True(Directory.Exists(_files.FolderOf(card.Id, row.Project.Id, second)));
        Assert.Equal((first, "Running"), (row.Live, row.StateText));
    }

    [Fact]
    public async Task WhatWasThereBeforeMaswadda_IsNamed_AndRunsInItsOwnPool()
    {
        _iis.WasThere = new DeployVersion("before-1", new DateTimeOffset(2027, 1, 2, 9, 0, 0, TimeSpan.Zero), string.Empty, 3_000_000, 12);
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        Assert.False(row.HasNew);
        Assert.EndsWith(", from before Maswadda", BackupOf(row).Value, StringComparison.Ordinal);
        await RunAsync(row.RestoreCommand);
        Assert.Contains("which was there before Maswadda", row.LiveStop.Tip, StringComparison.Ordinal);
        Assert.Equal(("Theirs", "shop"), (row.Installed!.LivePool, row.Installed.Target.Pool));
        _iis.Taken();
        await RunAsync(row.RestartCommand);
        Assert.Equal(["recycle pool Theirs"], _iis.Taken());

        // The next deploy goes to the pool of the project.
        await RunAsync(row.DeployCommand);
        Assert.Equal("shop", _iis.Deployed[^1].Target.Pool);
    }

    [Fact]
    public async Task ACardFromBefore_WithThreeVersions_LoadsWhole_AndTheNextPublishLeavesOne()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 3, source: Source("shop")));
        DeployRow row = card.Rows[0];
        string[] before = [.. row.Project.Versions.Select(v => _files.FolderOf(card.Id, row.Project.Id, v.Id))];
        await _runs.CleanUpAsync();
        Assert.Equal((3, true), (row.Project.Versions.Count, before.All(Directory.Exists)));
        await RunAsync(row.PublishCommand);
        Assert.Single(row.Project.Versions);
        Assert.DoesNotContain(before, Directory.Exists);
        Assert.True(Directory.Exists(_files.FolderOf(card.Id, row.Project.Id, row.Newest!.Id)));
    }

    [Fact]
    public async Task TheLog_IsLive_Filtered_AndCopied()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        DateTimeOffset at = DateTimeOffset.Now.AddMinutes(1);
        _iis.Say(new(at, DeployLogSource.Project, false, "Now listening"));
        _iis.Say(new(at.AddSeconds(1), DeployLogSource.Windows, true, "The app ended"));
        await RunAsync(card.Rows[0].LogCommand);
        DeployLogView log = card.Log!;
        await Eventually.TrueAsync(() => log.Lines.Any(l => l.Text.EndsWith("The app ended", StringComparison.Ordinal)));
        int before = log.Lines.Count;
        _iis.Say(new(at.AddSeconds(2), DeployLogSource.Project, true, "fail: no database"));
        await Eventually.TrueAsync(() => log.Lines.Count == before + 1);
        log.OnlyErrors = true;
        Assert.Equal(2, log.Lines.Count);
        log.ShowsWindows = false;
        Assert.EndsWith("fail: no database", Assert.Single(log.Lines).Text, StringComparison.Ordinal);
        await RunAsync(log.CopyCommand);
        await Eventually.TrueAsync(() => _h.Clipboard.LastSetText?.EndsWith("fail: no database", StringComparison.Ordinal) == true);
        await RunAsync(card.ShowAppsCommand);
        Assert.True(card.ShowsApps);
    }

    [Fact]
    public async Task TheIisView_MarksWhatIsNotOurs_AndAsksBeforeItChangesThat()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        _iis.Pools.Add(new("lonely", IisRunState.Stopped, IisIdentity.NetworkService, "", [], true));
        await RunAsync(card.ShowIisCommand);
        DeployIisView view = card.Iis!;
        await Eventually.TrueAsync(() => view.Rows.Any(r => r.Name == "lonely"));
        DeployIisRow foreign = view.Rows.Single(r => r.Name == "Default Web Site"), ours = view.Rows.Single(r => r is { Name: "shop", Kind: DeployIisKind.Site }), lonely = view.Rows.Single(r => r.Name == "lonely");
        Assert.Equal((true, false, "Network Service"), (foreign.IsMarked, ours.IsMarked, lonely.Detail));
        _iis.Taken();
        _dialogs.Asked.Clear();

        _dialogs.Accept = false;
        await RunAsync(foreign.ToggleCommand);
        foreach (string id in new[] { "iis.bindings", "iis.folder", "iis.pool", "iis.delete" })
        {
            await RunAsync(foreign.BuildMenu().Single(a => a.Id == id).Command!);
        }

        Assert.Empty(_iis.Taken());
        Assert.Equal(5, _dialogs.Asked.Count);
        Assert.All(_dialogs.Asked, q => Assert.True(q.Contains("Default Web Site", StringComparison.Ordinal) && q.Contains("No Deploy card made", StringComparison.Ordinal)));

        _dialogs.Accept = true;
        _windows.Form = f => f.Bindings = "8088";
        await RunAsync(ours.BuildMenu().Single(a => a.Id == "iis.bindings").Command!);
        await RunAsync(lonely.ToggleCommand);
        await RunAsync(lonely.RecycleCommand);
        (_windows.Form, _windows.Password) = (f =>
        {
            f.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
            f.Account.UserName = "svc";
        }, Password);
        await RunAsync(lonely.BuildMenu().Single(a => a.Id == "iis.account").Command!);
        _windows.Form = f => (f.Name, f.Port) = ("new", "8099");
        await RunAsync(view.NewChoices.Single(a => a.Id == "iis.new.site").Command!);
        await RunAsync(lonely.BuildMenu().Single(a => a.Id == "iis.delete").Command!);
        Assert.Equal(["bindings shop http::8088", "start pool lonely", "recycle pool lonely", "account lonely ServiceAccount svc", "create pool new ApplicationPool", "create site new 8099 new", "delete pool lonely"], _iis.Taken());
        Assert.DoesNotContain(view.Rows, r => r.Name == "lonely");
        Assert.DoesNotContain(ours.BuildMenu(), a => a.Id == "iis.folder");

        // A refusal of IIS is said on the card.
        await RunAsync(view.Rows.Single(r => r is { Name: "shop", IsPool: true }).BuildMenu().Single(a => a.Id == "iis.delete").Command!);
        Assert.Contains("still uses", card.Notice, StringComparison.Ordinal);

        // What IIS needs, and what is used, is not offered for deleting.
        Assert.Equal((false, "It stays: IIS puts new applications into it"), view.Rows.Single(r => r.Name == "DefaultAppPool").BuildMenu().Single(a => a.Id == "iis.delete") is var delete ? (delete.IsEnabled, delete.ToolTip) : default);
    }

    [Theory]
    [InlineData("added")]
    [InlineData("publishing")]
    [InlineData("published")]
    [InlineData("deployed")]
    [InlineData("failed")]
    public async Task Clear_TakesEveryProjectAway_AndNothingBringsItBack(string what)
    {
        DeployElementViewModel card = await AddAsync();
        _creation.Folder = Path.Combine(_folder, "work", "shop");
        await OnlyAddAsync();
        DeployRow row = Assert.Single(card.Rows);
        Task? publishing = null;
        switch (what)
        {
            case "publishing":
                _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                publishing = RunAsync(row.PublishCommand);
                await Eventually.TrueAsync(() => row.IsBusy);
                break;
            case "published":
                await RunAsync(row.PublishCommand);
                break;
            case "deployed":
                await RunAsync(row.PublishAndDeployCommand);
                Assert.Equal("Running", row.StateText);
                break;
            case "failed":
                _publisher.Fails = new DeployException("It does not build.");
                await RunAsync(row.PublishCommand);
                Assert.Equal("Publish failed", row.StateText);
                break;
        }

        _dialogs.Accept = true;
        Assert.True(card.HasContent);
        await RunAsync(card.ClearContentCommand);
        if (publishing is not null)
        {
            _publisher.Gate!.TrySetResult();
            await publishing;
        }

        await RunAsync(card.RefreshCommand);
        Assert.Empty(card.Rows);
        Assert.Empty(DeployElementCore.Load(await StoredAsync(card.Id)).Data.Projects);
        Assert.False(card.HasContent);
        await OnlyAddAsync();
        Assert.Equal(("shop", "Not published"), (Assert.Single(card.Rows).Name, card.Rows[0].StateText));

        async Task OnlyAddAsync()
        {
            await RunAsync(card.AddFolderCommand);
            Assert.False(card.ShowsUpdate);
        }
    }

    [Fact]
    public async Task APublishedFolder_IsTaken_AndUpdated_AndDroppedFoldersToo()
    {
        string site = Path.Combine(_folder, "work", "web");
        TestServerKit.PublishStatic(site);
        DeployElementViewModel card = await AddAsync();
        _creation.Folder = site;
        await RunAsync(card.AddFolderCommand);
        DeployRow row = Assert.Single(card.Rows);
        Assert.Equal((DeployKind.Static, "", 1), (row.Project.Kind, row.Project.Source, row.Project.Versions.Count));
        Assert.NotEmpty(Directory.GetFiles(_files.FolderOf(card.Id, row.Project.Id, row.Newest!.Id)));
        string before = row.Newest!.Id;
        await RunAsync(row.UpdateCommand);
        Assert.NotEqual(before, Assert.Single(Assert.Single(card.Rows).Project.Versions).Id);

        await RunAsync(card.DropCommand, new[] { Path.Combine(_folder, "work", "api") });
        Assert.Equal(("work api", 0), (card.Rows[^1].Name, card.Rows[^1].Project.Versions.Count));
        Assert.Empty(_publisher.Requests);
        await RunAsync(card.DropCommand, new[] { Path.Combine(_folder, "nothing.txt") });
        Assert.Contains("no project", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACopy_GetsItsOwnFiles_AndNothingOfItIsInIis()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.CopySelectedToPadCommand, _other.Id);
        CanvasItem copy = Assert.Single(await _h.Items.GetByBoardIdAsync(_other.Id));
        DeployProject project = Assert.Single(DeployElementCore.Load(copy.TextContent).Data.Projects);
        Assert.NotEqual(card.Rows[0].Project.Id, project.Id);
        await Eventually.TrueAsync(() => File.Exists(Path.Combine(_files.FolderOf(copy.Id, project.Id, project.Versions[0].Id), "shop.dll")));
        await _h.Main.ShowPadAsync(_other.Id);
        await Eventually.TrueAsync(() => _h.Board.Items.Any(i => i.Id == copy.Id));
        DeployElementViewModel shown = Assert.Single(_h.Board.Items.OfType<DeployElementViewModel>());
        await RunAsync(shown.RefreshCommand);
        Assert.Equal("Not deployed", shown.Rows[0].StateText);
    }

    [Fact]
    public async Task DeletingAndClearing_NeverTouchIis_AndUndoBringsTheFilesBack()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.Rows[0].DeployCommand);
        (Guid id, Guid project, string version) = (card.Id, card.Rows[0].Project.Id, card.Rows[0].Newest!.Id);
        _iis.Taken();
        _dialogs.Asked.Clear();
        _h.Board.SelectByIds([id]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
        Assert.Contains("IIS is not touched", string.Join('\n', _dialogs.Asked), StringComparison.Ordinal);
        Assert.Null(await _h.Items.GetByIdAsync(id));
        Assert.True(await _h.Board.UndoAsync());
        DeployElementViewModel back = Card(id);
        await RunAsync(back.RefreshCommand);
        Assert.Equal("Running", back.Rows[0].StateText);
        Assert.True(Directory.Exists(_files.FolderOf(id, project, version)));
        Assert.Empty(_iis.Taken());

        await RunAsync(back.Rows[0].RemoveCommand);
        Assert.True(back.IsEmpty);
        Assert.True(Directory.Exists(_files.FolderOf(id, project, version)));
        Assert.Empty(_iis.Taken());

        // The next start of the program takes what no card needs, and nothing else.
        DeployElementViewModel kept = await AddAsync(Project("kept"));
        using DeployRuns next = Runs(_h);
        await Task.Delay(50);
        await next.CleanUpAsync();
        Assert.False(Directory.Exists(_files.FolderOf(id, project, version)));
        Assert.True(Directory.Exists(_files.FolderOf(kept.Id, kept.Rows[0].Project.Id, kept.Rows[0].Newest!.Id)));
    }

    [Fact]
    public async Task ThePublishersSide_FindsMakesAndFillsACard()
    {
        var cards = new DeployCards(_runs, _h.Items, Rewriter(_h), _dialogs, _h.Clock);
        CanvasItem near = CanvasItem.Create(_pad.Id, CanvasItemType.Text, "Backend", CanvasRect.Create(100, 100, 200, 200), StorageMode.Inline, _h.Clock.UtcNow, "x");
        await _h.Items.SaveAsync(near);
        Guid card = (await cards.ChooseAsync(_pad.Id, near.Id, default))!.Value;
        Assert.Equal(card, await cards.ChooseAsync(_pad.Id, near.Id, default));
        Assert.False((await _h.Items.GetByIdAsync(card))!.Bounds.X < 300);

        // Two at once, from other threads.
        await Task.WhenAll(new[] { "shop", "api" }.Select(name => Task.Run(async () =>
        {
            Guid id = await cards.ProjectIdAsync(_pad.Id, card, @"C:\Work\" + name, default);
            DeployVersion version = await _files.AddAsync(card, id, "Release", (f, ct) => File.WriteAllTextAsync(Path.Combine(f, "a"), name, ct));
            await cards.AddVersionAsync(_pad.Id, card, new DeployProject { Id = id, Name = name, Source = @"C:\Work\" + name }, version, default);
            Assert.Equal(id, await cards.ProjectIdAsync(_pad.Id, card, @"c:\work\" + name, default));
        })));
        Assert.Equal(["api", "shop"], DeployElementCore.Load(await StoredAsync(card)).Data.Projects.Select(p => p.Name).Order());

        DeployElementViewModel second = await AddAsync();
        _dialogs.Pick = null;
        Assert.Null(await cards.ChooseAsync(_pad.Id, near.Id, default));
        _dialogs.Pick = second.Id.ToString("D");
        Assert.Equal(second.Id, await cards.ChooseAsync(_pad.Id, near.Id, default));
        _h.Board.SelectByIds([card]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
        await Assert.ThrowsAsync<DeployException>(() => cards.AddVersionAsync(_pad.Id, card, new DeployProject(), new DeployVersion("x", default, "", 0, 0), default));
    }

    [Fact]
    public async Task Guests_SeeNamesAndStatesOnly_AndAModelNothing()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: @"C:\Private\shop"), Project("api"));
        _windows.Place = w => (w.SiteName, w.Pool) = ("PrivateSite", "PrivatePool");
        await RunAsync(card.Rows[0].DeployCommand);
        CanvasItem item = (await _h.Items.GetByIdAsync(card.Id))!;
        SharedCard shared = SharedCards.From(item, new HashSet<Guid>(), null);
        Assert.Equal((SharedCard.Hidden, "Deploy", "shop: Running\napi: Not deployed"), (shared.Kind, shared.Of, shared.Text));
        Assert.DoesNotContain("Private", System.Text.Json.JsonSerializer.Serialize(shared), StringComparison.Ordinal);
        Assert.Equal(shared.Text, SharedCards.Clean(shared)!.Text);
        Assert.Null(SharedCards.Clean(shared with { Of = "Secret" })!.Text);
        long before = DeployStates.Revision;
        await RunAsync(card.Rows[0].ToggleCommand);
        Assert.NotEqual(before, DeployStates.Revision);

        Assert.Null(card.AiContextText);
        Assert.True(PrivateCards.Has(CanvasItemType.Deploy));
        Assert.Equal("shop\napi", DefaultCardPlainTextProvider.Readable(item));
    }

    [Fact]
    public async Task TheMenu_HasWhatTheRowHides_AndNothingForASpectator()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: "x"));
        Assert.Equal(["deploy.add", "deploy.publishAll", "deploy.ask", "deploy.all", "deploy.map", "deploy.iis", "deploy.refresh", "deploy.folder", "deploy.iisFolder", "deploy.variables", "deploy.clear"], MenuOf(card).Where(i => i.StartsWith("deploy", StringComparison.Ordinal)));
        Assert.Equal(["deploy.publish", "deploy.deploy", "deploy.both", "deploy.toggle", "deploy.restart", "deploy.open", "deploy.iisFolder", "deploy.log", "deploy.backup", "deploy.settings", "deploy.variables", "deploy.rename", "deploy.place", "deploy.pool", "deploy.folder", "deploy.openFolder",
            "deploy.copyPath", "deploy.copy", "deploy.duplicate", "deploy.clear", "deploy.remove"], card.Rows[0].BuildMenu().Select(a => a.Id));
        await RunAsync(card.Rows[0].DeployCommand);
        string[] menu = [.. card.Rows[0].BuildMenu().Select(a => a.Id)];
        Assert.Contains("deploy.undeploy", menu);
    }

    [Fact]
    public void TheWindow_NeverWaits_ForASlowIis() => HiddenDesktop.Run(async () =>
    {
        _iis.Slow = TimeSpan.FromMilliseconds(400);
        DeployElementViewModel card = await AddAsync(Project("warm"), Project("api"), Project("web"));
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await HiddenDesktop.SettleAsync();
        TimeSpan connecting = await UiPause.LongestAsync(() => RunAsync(card.ConnectCommand));
        TimeSpan deploying = await UiPause.LongestAsync(() => RunAsync(card.Rows[0].DeployCommand));
        TimeSpan iis = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.ShowIisCommand);
            await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 0);
        });
        await RunAsync(card.ShowAppsCommand);
        TimeSpan again = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.ShowIisCommand);
            await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 0);
        });
        for (int i = 0; i < 500; i++)
        {
            _iis.Say(new(DateTimeOffset.Now, DeployLogSource.Project, i % 7 == 0, $"line {i}"));
        }

        TimeSpan log = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.Rows[0].LogCommand);
            await Eventually.TrueAsync(() => card.Log!.Lines.Count >= 500);
        });
        window.Close();
        output.WriteLine($"Longest pause: connecting {connecting.TotalMilliseconds:F0} ms, deploying {deploying.TotalMilliseconds:F0} ms, IIS view {iis.TotalMilliseconds:F0} ms, again {again.TotalMilliseconds:F0} ms, log of 500 lines {log.TotalMilliseconds:F0} ms");
        Assert.All([connecting, deploying, iis, again, log], p => Assert.InRange(p, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>On a real pad, which moves with the right button too. It needs the app's resources, and a process can have one app only.</summary>
    [Fact]
    public async Task ARightClick_OpensTheMenuOfTheLine_AndElsewhereThatOfTheCard()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) == "1")
        {
            HiddenDesktop.Run(RightClickAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(DeployCardTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(ARightClick_OpensTheMenuOfTheLine_AndElsewhereThatOfTheCard) })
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

    private async Task RightClickAsync()
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"));
        card.UpdateSizeFromResize(480, 420, _h.Clock.UtcNow);
        await _h.Items.SaveAsync(card.Model); // the next edit reads it
        await RunAsync(card.Rows[0].DeployCommand);
        var pad = new SpatialCanvasControl { DataContext = _h.Board };
        var window = new Window { Content = pad, Left = 0, Top = 0, Width = 1000, Height = 700, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
        window.Show();
        window.Activate();
        await Task.Delay(500); // the apps find their places
        await Eventually.TrueAsync(() => Lines().Length == 2);
        await HiddenDesktop.SettleAsync();

        Assert.Contains("Remove from This Card…", await MenuAsync(App(0)));
        Assert.Contains("Remove from IIS…", await MenuAsync(SmallCard.In<TextBlock>(App(0)).Single(b => b.Text == "shop")));
        Assert.Contains("Backup", await MenuAsync(SmallCard.In<TextBlock>(App(0)).Single(b => b.Text == "Running" && b.IsVisible)));
        Assert.DoesNotContain("Remove from IIS…", await MenuAsync(App(1)));
        string[] whole = await MenuAsync(SmallCard.In<TextBlock>(pad).First(b => b.Text == "Deploy" && b.IsVisible));
        Assert.DoesNotContain("Remove from This Card…", whole);
        Assert.NotEmpty(whole);

        await RunAsync(card.ShowIisCommand);
        await Eventually.TrueAsync(() => Lines().Any(l => l.DataContext is DeployIisRow { Name: "shop", IsPool: true } && l.ActualHeight > 0));
        await HiddenDesktop.SettleAsync();
        string[] site = await MenuAsync(Line(DeployIisKind.Site)), pool = await MenuAsync(Line(DeployIisKind.Pool));
        Assert.Contains("Addresses…", site);
        Assert.Contains("Account…", pool);
        window.Close();
        await DisposeAsync(); // on the thread of the pad

        DeployRowPanel[] Lines() => [.. SmallCard.In<DeployRowPanel>(pad).Where(l => l.IsVisible)];
        DeployRowPanel App(int app) => Lines().Single(l => l.DataContext == card.Rows[app]); // the one that waits stands first
        DeployRowPanel Line(DeployIisKind kind) => Lines().Single(l => l.DataContext is DeployIisRow row && row.Kind == kind && row.Name == "shop");

        async Task<string[]> MenuAsync(FrameworkElement on)
        {
            await HiddenDesktop.RightClickAsync(on);
            ContextMenu[] open = [.. PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(SmallCard.In<ContextMenu>).Where(m => m.IsOpen)];
            ContextMenu menu = Assert.Single(open);
            string[] items = [.. menu.Items.OfType<MenuItem>().Select(i => i.Header as string ?? SmallCard.In<TextBlock>(i).FirstOrDefault()?.Text ?? string.Empty)];
            output.WriteLine(string.Join(", ", items));
            menu.IsOpen = false;
            await Eventually.TrueAsync(() => PresentationSource.FromVisual(menu) is null);
            return items;
        }
    }

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Fact]
    public void Pictures() => HiddenDesktop.Run(async () =>
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            _iis.Reset();
            _windows.Place = null;
            await PictureAsync(await AddAsync(), "empty", theme);
            DeployElementViewModel card = await AddAsync(Project("Shop", versions: 3), Project("Shop API", source: "x"), Project("Reports"));
            card.Title = "Company server";
            await _runs.RefreshAsync([]);
            await RunAsync(card.RefreshCommand);
            await PictureAsync(card, "not-connected", theme);
            _windows.Place = w => (w.IsDefaultSite, w.Path) = (true, "/" + w.Project.ToLowerInvariant().Replace(" ", "/", StringComparison.Ordinal));
            await RunAsync(card.Rows[0].DeployCommand);
            await RunAsync(card.Rows[1].DeployCommand);
            _iis.Set(card.Rows[1].Project.Id, new(DeployState.FailedToStart, "The app ended at its start: it needs the .NET 10 runtime, and this server has .NET 8. Install Microsoft's Hosting Bundle for .NET 10.", card.Rows[1].Live, new Uri("http://localhost/shop/api")));
            await RunAsync(card.RefreshCommand);
            await PictureAsync(card, "three-projects", theme);
            card.Direction = FlowDirection.RightToLeft;
            card.Title = "خادم الشركة";
            await PictureAsync(card, "arabic", theme);
            (card.Title, card.Direction) = ("Company server", FlowDirection.LeftToRight);

            _iis.Steps.Add("Warning: the rule “Angular” in its web.config leads to /, which is the website above /reports and not this project.");
            await RunAsync(card.Rows[2].DeployCommand);
            _iis.Steps.Clear();
            _iis.DeployFails = new DeployException("Its web.config needs Microsoft's URL Rewrite module, which is not installed on this server. Install it from https://www.iis.net/downloads/microsoft/url-rewrite and deploy again.");
            await RunAsync(card.Rows[0].PlaceCommand);
            _iis.DeployFails = null;
            await PictureAsync(card, "warning", theme);
            await RunAsync(card.Rows[0].DeployCommand);

            card.UpdateSizeFromResize(480, 420, _h.Clock.UtcNow);
            await RunAsync(card.ShowIisCommand);
            await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 0);
            await PictureAsync(card, "iis", theme);
            card.UpdateSizeFromResize(480, 260, _h.Clock.UtcNow);
            DateTimeOffset at = DateTimeOffset.Now;
            _iis.Log.Clear();
            _iis.Say(new(at.AddSeconds(1), DeployLogSource.Project, false, "info: Microsoft.Hosting.Lifetime[14] Now listening on http://localhost:5000"));
            _iis.Say(new(at.AddSeconds(2), DeployLogSource.Project, true, "fail: Shop.Orders[0] The database does not answer"));
            _iis.Say(new(at.AddSeconds(3), DeployLogSource.Windows, true, "IIS AspNetCore Module V2: Application '/LM/W3SVC/1/ROOT/shop' failed to start"));
            await RunAsync(card.Rows[0].LogCommand);
            await Eventually.TrueAsync(() => card.Log!.Lines.Count >= 4);
            await PictureAsync(card, "log", theme);
            await RunAsync(card.Rows[0].BackupCommand);
            await RunAsync(card.ShowAppsCommand);
            await PictureAsync(card, "backup", theme);
            await RemoveCardsAsync();

            // The question, the publish folder, the setup, a narrow card, and what another card deployed.
            _iis.Reset();
            _windows.Place = _ => { };
            DeployElementViewModel shop = await AddAsync();
            shop.Title = "Company server";
            shop.UpdateSizeFromResize(480, 340, _h.Clock.UtcNow);
            await RunAsync(shop.DropCommand, new[] { Source("shop") });
            await PictureAsync(shop, "added", theme);
            await shop.AskAsync(shop.Rows);
            await PictureAsync(shop, "update-one", theme);
            await RunAsync(shop.DropCommand, new[] { Source("store"), Source("reports") });
            await shop.AskAsync(shop.Rows);
            await PictureAsync(shop, "update-several", theme);
            shop.Update!.DeploysAll = false;
            await RunAsync(shop.Update.AcceptCommand);
            _creation.Folder = Out;
            await RunAsync(Choice(shop.PublishFolderChoices, "deploy.folder.choose"));
            await RunAsync(shop.Rows[0].DeployCommand);
            await RunAsync(shop.Rows[1].DeployCommand);
            Assert.Equal("Running", shop.Rows[0].StateText);
            await PictureAsync(shop, "publish-folder", theme);
            foreach (ICommand stop in new[] { shop.Rows[0].SourceStopCommand, shop.Rows[0].PublishedStopCommand, shop.Rows[0].LiveStopCommand })
            {
                await RunAsync(stop);
                shop.UpdateSizeFromResize(480, 480, _h.Clock.UtcNow);
                await PictureAsync(shop, $"sheet-{shop.Rows[0].OpenStop}", theme);
            }

            await RunAsync(shop.Rows[0].LiveStopCommand);
            shop.UpdateSizeFromResize(300, 340, _h.Clock.UtcNow);
            await PictureAsync(shop, "narrow", theme);
            DeployProject same = Project("shop");
            DeployElementViewModel other = await AddAsync(same, Project("reports api"));
            await RunAsync(other.RefreshCommand);
            await PictureAsync(other, "another-card", theme);
            await RemoveCardsAsync();

            await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync();
            await kit.Catalog.AddAppsAsync([.. new[] { "Shop", "Shop API", "Reports" }.Select(n => new LauncherApp { Name = n, Path = Source(n), StartCommand = "npm start" })], null);
            await EnvironmentTestKit.WaitAsync(() => kit.Card.Rows.Count == 3);
            await PictureAsync(kit.Card, "environment", theme);
        }

        async Task PictureAsync(CanvasItemViewModel card, string name, string theme)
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

    /// <summary>The way back in every state that it can have.</summary>
    [Fact]
    public void PicturesOfTheBackup() => HiddenDesktop.Run(async () =>
    {
        foreach ((string theme, double width, FlowDirection direction) in new[] { ("Light", 480.0, FlowDirection.LeftToRight), ("Dark", 480, FlowDirection.LeftToRight), ("Light", 300, FlowDirection.LeftToRight), ("Dark", 300, FlowDirection.RightToLeft), ("Light", 480, FlowDirection.RightToLeft) })
        {
            _iis.Reset();
            _windows.Place = _ => { };
            _iis.Readiness = _iis.Readiness with { Connected = false };
            _iis.WasThere = new DeployVersion("before-1", new DateTimeOffset(2026, 3, 1, 8, 15, 0, TimeSpan.Zero), string.Empty, 31_000_000, 12);
            DeployElementViewModel card = await AddAsync(Project("Shop", source: Source("shop")));
            card.Title = "Company server";
            card.Direction = direction;
            card.UpdateSizeFromResize(width, 420, _h.Clock.UtcNow);
            DeployRow row = card.Rows[0];
            await RunAsync(row.BackupCommand);
            await SaveAsync("1-not-connected");
            await RunAsync(row.DeployCommand);
            await SaveAsync("2-was-there");
            await RunAsync(row.PublishAndDeployCommand);
            await SaveAsync("3-of-ours");
            await RunAsync(row.PublishCommand);
            await SaveAsync("4-newer-publish");
            await RemoveCardsAsync();

            async Task SaveAsync(string name)
            {
                card.Title = "Company server";
                card.UpdateSizeFromResize(width, 420, _h.Clock.UtcNow);
                (Window window, _) = await SmallCard.ShowAsync(card, theme);
                (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
                window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
                await HiddenDesktop.SettleAsync();
                await Task.Delay(300);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"backup-{theme}-{width}-{direction}-{name}", 1.5);
                window.Close();
            }
        }
    });

    // ---------------------------------------------------------------- helpers

    /// <summary>"Deploy All…" and the yes to what it shows.</summary>
    private static async Task DeployAllAsync(DeployElementViewModel card)
    {
        await RunAsync(card.DeployAllCommand);
        if (card.Update is { } update)
        {
            await RunAsync(update.AcceptCommand);
        }
    }

    /// <summary>What Live's sheet says about the backup.</summary>
    private static DeployFact BackupOf(DeployRow row)
    {
        row.BackupCommand.Execute(null);
        return row.Facts!.Single(f => f.Label == "Backup");
    }

    private static CardGraphRewriter Rewriter(PadWorkspaceHarness h) => new(h.Items, h.Connections, h.Vault, h.Clock, h.History, DefaultCardPlainTextProvider.Instance);

    private DeployRuns Runs(PadWorkspaceHarness h, bool connectsByItself = false) => new(h.Items, Rewriter(h), h.History, h.Clock, NullLogger<DeployRuns>.Instance, _iis, _files, _publisher, _windows, connectsByItself, _published);

    private DeployProject Project(string name, int versions = 1, string source = "") => new()
    {
        Name = name, Source = source,
        Versions = [.. Enumerable.Range(1, versions).Select(d => new DateTimeOffset(2026, 11, d, 9, 30, 0, TimeSpan.Zero)).Select(at => new DeployVersion(PretendFiles.IdOf(at), at, "production", 24_000_000, 118)).Reverse()]
    };

    private static InstalledProject Installed(DeployProject project, DeployVersion live, DeployTarget target) => new(project.Id, project.Name, project.Kind, target, live.Id, [live]);

    private async Task<DeployElementViewModel> AddAsync(params DeployProject[] projects)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Deploy, "Deploy", CanvasRect.Create(0, 0, 480, 260), StorageMode.Inline, _h.Clock.UtcNow, new DeployElementCore(new DeployElementData { Projects = projects }).Save());
        foreach ((DeployProject project, DeployVersion version) in projects.SelectMany(p => p.Versions.Select(v => (p, v))))
        {
            string folder = Directory.CreateDirectory(_files.FolderOf(item.Id, project.Id, version.Id)).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "shop.dll"), "program");
            ReadsFile.Copy(project.Source, folder);
        }

        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return Card(item.Id);
    }

    private async Task RemoveCardsAsync()
    {
        _h.Board.SelectByIds([.. _h.Board.Items.Select(i => i.Id)]);
        await RunAsync(_h.Board.DeleteSelectedCommand);
    }

    private DeployElementViewModel Card(Guid id) => _h.Board.Items.OfType<DeployElementViewModel>().Single(c => c.Id == id);

    private async Task<string> StoredAsync(Guid id) => (await _h.Items.GetByIdAsync(id))!.TextContent!;

    private List<string> MenuOf(DeployElementViewModel card)
    {
        var list = new ActionList();
        typeof(DeployElementViewModel).GetMethod("ContributeActions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [list, _h.Board.CreateActionContext()]);
        return [.. list.Build().Select(a => a.Id)];
    }

    private static async Task RunAsync(ICommand command, object? parameter = null)
    {
        if (command is AsyncRelayCommand run)
        {
            await run.ExecuteAsync(parameter);
        }
        else if (command is AsyncRelayCommand<IReadOnlyList<string>> typed)
        {
            await typed.ExecuteAsync((IReadOnlyList<string>)parameter!);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    private sealed class Creation : IElementCreationServices
    {
        public string? Folder { get; set; }

        public string? PickFolder(string title) => Folder;

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") => Task.FromResult<string?>(null);

        public Task<ElementBoardChoice?> PickBoardAsync(string title) => Task.FromResult<ElementBoardChoice?>(null);

        public string? File { get; set; }

        public string? PickFile(string title, string filter) => File;
    }
}
