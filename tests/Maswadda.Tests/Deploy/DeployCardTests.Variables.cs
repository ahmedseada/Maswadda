using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Elements.Conversion;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The environment variables on the card: how their window is opened, what every deploy asks first, and that values follow their projects.</summary>
public sealed partial class DeployCardTests
{
    private readonly PretendComputer _computer = new();
    private readonly List<string[]> _askedFor = [];
    private PretendIisVariables _iisVariables = null!;
    private Maswadda.Infrastructure.Deploy.VariableStore _store = null!;
    private VariableSetter _setter = null!;
    private IDeployVariables _variables = null!;

    /// <summary>What a test does in the window; without it a deploy goes on without values.</summary>
    private Func<DeployVariablesViewModel, Task>? _answer;

    private bool _showsRealWindow;

    private IDeployVariables MakeVariables(PadWorkspaceHarness h)
    {
        _iisVariables = new PretendIisVariables(_computer);
        _store = new Maswadda.Infrastructure.Deploy.VariableStore(new() { DataDirectory = _folder });
        _setter = new VariableSetter(_store, _iisVariables, _computer, new TestSecretProtector(), h.Clock);
        return _variables = new DeployVariableWindows(_setter, async model =>
        {
            if (_showsRealWindow)
            {
                await ShowRealAsync(model);
                return;
            }

            await model.LoadAsync();
            _askedFor.Add([.. model.Projects.Select(p => p.Name)]);
            await (_answer?.Invoke(model) ?? (model.IsBeforeDeploy ? model.WithoutCommand.ExecuteAsync() : Task.CompletedTask));
        });
    }

    /// <summary>As the app shows it.</summary>
    private static Task ShowRealAsync(DeployVariablesViewModel model) =>
        (Task)typeof(DeployVariableWindows).GetMethod("ShowAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [model])!;

    /// <summary>A folder whose program reads these names.</summary>
    private string Reads(string name, params string[] variables)
    {
        string folder = Source(name);
        File.WriteAllText(Path.Combine(folder, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        File.WriteAllText(Path.Combine(folder, "Program.cs"), string.Join('\n', variables.Select(v => $"_ = Environment.GetEnvironmentVariable(\"{v}\");")));
        return folder;
    }

    private Task KeepAsync(Guid card, string list, Guid? project, string name, string value) =>
        _store.ChangeAsync(card, v => v.With(list, project, new StoredVariable(name, VariableState.Set, value, null, false, _h.Clock.UtcNow)));

    /// <summary>What a project would get, in the list that it is in.</summary>
    private async Task<string> ValuesAsync(DeployElementViewModel card, DeployRow row) =>
        string.Join(' ', _setter.ChangesOf(await _store.ReadAsync(card.Id), DeployVariables.KeyOf(row.Project.List), row.Project.Id, null).Select(v => $"{v.Name}={v.Value}").Order());

    [Fact]
    public Task Clicks_OnTheVariables() => InOwnProcessAsync(nameof(Clicks_OnTheVariables), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", source: Reads("shop", "SHOP_DB")), Project("admin", source: Reads("admin", "ADMIN_KEY")));
        await RunAsync(card.Rows[0].DeployCommand);
        _iis.Taken();
        Guid shop = card.Rows[0].Project.Id;
        _showsRealWindow = true;

        // The menu of the line: only this project. Set reaches the installed app, and the line shows that it runs.
        await PickAsync(0, "Environment Variables…");
        DeployVariablesWindow window = await OpenedAsync();
        var model = (DeployVariablesViewModel)window.DataContext;
        Assert.Equal(["shop"], model.Projects.Select(p => p.Name));
        Assert.True(model.Projects[0].IsDeployed);
        Assert.Contains("- Environment Variables…: A window with the variables of this card is open", await MenuAsync(1));
        window.Activate();
        TextBox box = SmallCard.In<TextBox>(window).Single(b => b.IsVisible && b.DataContext is VariableRowViewModel { Name: "SHOP_DB" });
        box.Focus();
        box.Text = "Server=here";
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Eventually.TrueAsync(() => _iisVariables.Installed.GetValueOrDefault(shop)?.GetValueOrDefault("SHOP_DB")?.Value == "Server=here" && !model.IsBusy);
        Assert.Equal("Running", card.Rows[0].StateText);
        await CloseAsync(window);

        // The menu of the card: all projects of the list.
        await HiddenDesktop.RightClickAsync(SmallCard.In<TextBlock>(_padControl).First(b => b.Text == "Deploy" && b.IsVisible));
        await ChooseAsync("Card Options");
        await ChooseInnerAsync("Environment Variables…");
        window = await OpenedAsync();
        Assert.Equal(["shop", "admin"], ((DeployVariablesViewModel)window.DataContext).Projects.Select(p => p.Name));
        await CloseAsync(window);

        // The button in the setup of a line.
        await HiddenDesktop.ClickAsync(NameOf(1));
        await Eventually.TrueAsync(() => card.Rows[1].IsExpanded);
        await HiddenDesktop.SettleAsync();
        InSetup("Environment variables").BringIntoView();
        await HiddenDesktop.SettleAsync();
        CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), "deploy-setup-variables", 1.5);
        await ClickAsync((Button)InSetup("Environment variables"));
        window = await OpenedAsync();
        Assert.Equal(["admin"], ((DeployVariablesViewModel)window.DataContext).Projects.Select(p => p.Name));
        Assert.Equal((false, "A window with the variables of this card is open"), (InSetup("Environment variables").IsEnabled, InSetup("Environment variables").ToolTip));
        await CloseAsync(window);
        Assert.True(InSetup("Environment variables").IsEnabled);

        // Before a deploy: Cancel by a click, and nothing happened.
        await PickAsync(1, "Publish and Deploy");
        window = await OpenedAsync();
        Assert.True(((DeployVariablesViewModel)window.DataContext).IsBeforeDeploy);
        await ClickAsync(SmallCard.In<Button>(window).Single(b => b.IsVisible && Equals(b.Content, "Cancel")));
        await Eventually.TrueAsync(() => card.Rows[1].VariablesCommand.CanExecute(null));
        Assert.Equal((0, 0, 1, false), (_publisher.Requests.Count, _iis.Taken().Length, card.Rows[1].Project.Versions.Count, card.Rows[1].IsBusy));

        async Task<DeployVariablesWindow> OpenedAsync()
        {
            await Eventually.TrueAsync(() => Windows().Any(w => w.IsVisible && w.DataContext is DeployVariablesViewModel { IsLoading: false }));
            await HiddenDesktop.SettleAsync();
            return Windows().Single();
        }

        async Task CloseAsync(Window open)
        {
            open.Close();
            await Eventually.TrueAsync(() => card.Rows[0].VariablesCommand.CanExecute(null));
            _window.Activate();
            await HiddenDesktop.SettleAsync();
        }

        static DeployVariablesWindow[] Windows() => [.. System.Windows.Application.Current.Windows.OfType<DeployVariablesWindow>()];
    });

    [Theory]
    [InlineData("deploy")]
    [InlineData("both")]
    [InlineData("question")]
    [InlineData("question for one")]
    [InlineData("all")]
    [InlineData("move")]
    [InlineData("version")]
    public async Task EveryDeploy_AsksOnceBeforeAnythingIsDone_AndCancelLeavesAllAsItWas(string how)
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 2, source: Reads("shop", "SHOP_DB")), Project("admin", source: Reads("admin", "ADMIN_KEY")), Project("site"));
        DeployRow row = card.Rows[0];
        if (how is "move" or "version")
        {
            await RunAsync(row.DeployCommand);
            await _store.DeleteAsync(card.Id); // as if nobody was asked
            _windows.Place = w => w.Port = "8099";
            _askedFor.Clear();
        }

        _iis.Taken();
        string before = await StoredAsync(card.Id);
        string[] folders = Folders();
        _answer = model =>
        {
            Assert.Equal((0, 0), (_publisher.Requests.Count, _iis.Calls.Count));
            model.CancelCommand.Execute(null);
            return Task.CompletedTask;
        };
        await DoAsync();
        Assert.Single(_askedFor);
        Assert.Equal((0, 0), (_publisher.Requests.Count, _iis.Taken().Length));
        Assert.Equal(folders, Folders());
        Assert.Equal(DeployElementCore.Load(before).Data.Projects.Select(p => (p.Target, string.Join(',', p.Versions.Select(v => v.Id)))), DeployElementCore.Load(await StoredAsync(card.Id)).Data.Projects.Select(p => (p.Target, string.Join(',', p.Versions.Select(v => v.Id)))));
        Assert.Null(card.Notice);

        // The same again with a value: one window for all, before the first publish, and the value is there at the deploy.
        _askedFor.Clear();
        _answer = async model =>
        {
            Assert.Equal((0, 0), (_publisher.Requests.Count, _iis.Calls.Count));
            foreach (VariableRowViewModel variable in model.Rows.Where(r => r.NeedsLook))
            {
                variable.Value = "typed";
            }

            await model.SetAllCommand.ExecuteAsync();
        };
        int done = _iis.Deployed.Count;
        await DoAsync();
        Assert.Equal(how is "question" or "all" ? ["shop", "admin"] : ["shop"], Assert.Single(_askedFor).Where(p => p != "site"));
        Assert.Equal("typed", _iis.Deployed.Skip(done).Single(d => d.Name == "shop").Variables!.Single(v => v.Name == "SHOP_DB").Value);
        Assert.Equal(how is "both" or "question for one" ? 1 : how == "question" ? 2 : 0, _publisher.Requests.Count);
        if (how is "question" or "all")
        {
            Assert.Equal("typed", _iis.Deployed.Single(d => d.Name == "admin").Variables!.Single(v => v.Name == "ADMIN_KEY").Value);
        }

        string[] Folders() => [.. Directory.EnumerateDirectories(_files.Root, "*", SearchOption.AllDirectories).Order()];

        async Task DoAsync()
        {
            switch (how)
            {
                case "deploy":
                    await RunAsync(row.DeployCommand);
                    break;
                case "both":
                    await RunAsync(row.PublishAndDeployCommand);
                    break;
                case "all":
                    await RunAsync(card.DeployAllCommand);
                    break;
                case "move":
                    await RunAsync(row.PlaceCommand);
                    break;
                case "version":
                    await RunAsync(row.VersionsCommand);
                    await RunAsync(card.Versions!.Versions[1].UseCommand);
                    break;
                default:
                    await card.AskAsync(how == "question" ? card.Rows : [row], DeployAct.PublishAndDeploy);
                    await RunAsync(card.Ask!.AcceptCommand);
                    break;
            }
        }
    }

    /// <summary>With real deploys: nobody is asked twice for a name, but for one that only the next version reads.</summary>
    [Fact]
    public async Task AfterDeployWithout_ANewVersionAsksOnlyForNewNames()
    {
        string source = Reads("shop", "SHOP_DB");
        DeployElementViewModel card = await AddAsync(Project("shop", source: source));
        List<string[]> asks = [];
        _answer = async model =>
        {
            Assert.True(model.IsBeforeDeploy);
            IReadOnlyList<string> known = (await _store.ReadAsync(card.Id)).Asked.GetValueOrDefault(card.Rows[0].Project.Id) ?? [];
            asks.Add([.. model.Rows.Where(r => r.NeedsLook).Select(r => r.Name).Except(known)]);
            await model.WithoutCommand.ExecuteAsync();
        };
        await RunAsync(card.Rows[0].PublishAndDeployCommand);
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(card.Rows[0].PublishAndDeployCommand);
        Assert.Equal([["SHOP_DB"]], asks);
        Assert.Equal(2, _iis.Deployed.Select(d => d.Version.Id).Distinct().Count());

        await File.AppendAllTextAsync(Path.Combine(source, "Program.cs"), "\n_ = Environment.GetEnvironmentVariable(\"SHOP_MAIL\");");
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(card.Rows[0].PublishAndDeployCommand);
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(card.Rows[0].PublishAndDeployCommand);
        Assert.Equal([["SHOP_DB"], ["SHOP_MAIL"]], asks);
        Assert.Equal(4, _iis.Deployed.Count);
    }

    [Fact]
    public async Task DeployingWhatIsLive_SaysSo_AndBringsChangedVariables()
    {
        DeployElementViewModel card = await AddAsync(Project("Vars API", source: Reads("api", "COLOR", "API_KEY")), Project("Vars Report", source: Reads("report", "COLOR")), Project("Site"));
        _answer = model => model.WithoutCommand.ExecuteAsync();
        await RunAsync(card.DeployAllCommand);
        Assert.Equal(3, _iis.Deployed.Count);
        Guid api = card.Rows[0].Project.Id, report = card.Rows[1].Project.Id;
        _iis.Taken();
        _askedFor.Clear();

        // Nothing differs.
        await DeployAsync(card.Rows[0]);
        Assert.Equal("Vars API already runs its newest version.", card.Notice);
        await DeployAsync([.. card.Rows]);
        Assert.Equal("Vars API, Vars Report and Site already run their newest versions.", card.Notice);
        Assert.Empty(_iis.Taken());
        Assert.Empty(_iisVariables.Calls);
        Assert.Empty(_askedFor);

        // The card has other values than IIS: they go there, and a secret only to who reads it.
        await _setter.KeepAsync(On(card), [new VariableWish("COLOR", null, VariableState.Set, "blue", false), new VariableWish("API_KEY", null, VariableState.Set, "planted-secret-9", true)]);
        await DeployAsync(card.Rows[0]);
        Assert.Equal("Vars API already runs its newest version. Changed environment variables were set.", card.Notice);
        Assert.Equal(("blue", "planted-secret-9"), (_iisVariables.Installed[api]["COLOR"].Value, _iisVariables.Installed[api]["API_KEY"].Value));
        await DeployAsync([.. card.Rows]);
        Assert.Equal("Vars API already runs its newest version. Vars Report and Site already run their newest versions. Changed environment variables were set.", card.Notice);
        Assert.Equal("COLOR", Assert.Single(_iisVariables.Installed[report].Keys));
        Assert.Equal(3, _iisVariables.Calls.Count(c => c.StartsWith("set", StringComparison.Ordinal)));

        // What IIS got later stays, and a refusal is said.
        _iisVariables.Installed[report]["COLOR"] = new VariableChange("COLOR", "by hand", false, _h.Clock.UtcNow.AddHours(1), IsOfProject: true);
        await DeployAsync(card.Rows[1]);
        Assert.Equal("Vars Report already runs its newest version.", card.Notice);
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await _setter.KeepAsync(On(card), [new VariableWish("COLOR", null, VariableState.Set, "red", false)]);
        _iisVariables.Refuses[api] = "It ended when it started.";
        await DeployAsync(card.Rows[0]);
        Assert.Equal("Vars API did not take its changed environment variables and has its old values: It ended when it started.", card.Notice);
        Assert.DoesNotContain(_iis.Taken(), c => c.StartsWith("deploy", StringComparison.Ordinal));

        async Task DeployAsync(params DeployRow[] rows)
        {
            await card.AskAsync(rows, DeployAct.Deploy);
            foreach (DeployAskItem item in card.Ask!.Items)
            {
                item.IsChecked = true;
            }

            await RunAsync(card.Ask!.AcceptCommand);
        }
    }

    [Fact]
    public async Task WhatIsChangedWhileItIsPublished_IsDeployed()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Reads("shop", "SHOP_DB")));
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task run = RunAsync(card.Rows[0].PublishAndDeployCommand);
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 1);
        await KeepAsync(card.Id, string.Empty, null, "SHOP_DB", "late");
        _publisher.Gate.SetResult();
        await run;
        Assert.Equal("late", Assert.Single(_iis.Deployed[0].Variables!).Value);
        Assert.Single(_askedFor);
    }

    [Fact]
    public async Task EveryBuild_GetsItsVariables_AlsoFromTheEnvironmentCard()
    {
        _publisher.Choices = _publisher.Choices with { Kind = DeployKind.Static };
        string pages = Source("pages");
        Directory.CreateDirectory(Path.Combine(pages, "src"));
        await File.WriteAllTextAsync(Path.Combine(pages, "package.json"), """{"name":"pages","scripts":{"build":"vite build"}}""");
        await File.WriteAllTextAsync(Path.Combine(pages, "src", "main.ts"), "import.meta.env.VITE_API");
        DeployElementViewModel card = await AddAsync(Project("pages", source: pages) with { Kind = DeployKind.Static });
        await KeepAsync(card.Id, string.Empty, null, "VITE_API", "/api");
        await KeepAsync(card.Id, string.Empty, null, "OTHER", "not for pages");

        await RunAsync(card.Rows[0].PublishCommand);
        await RunAsync(card.Rows[0].PublishAndDeployCommand);
        var publishes = new PublishRuns(_publisher, _files, _state, _h.Clock, new DeployCards(_runs, _h.Items, Rewriter(_h), _dialogs, _h.Clock, _variables));
        await FromTheEnvironmentAsync(pages);

        // One that is not on the card yet gets the values of the list it will be in.
        string added = Source("added");
        await File.WriteAllTextAsync(Path.Combine(added, "package.json"), """{"name":"added","scripts":{"build":"vite build"}}""");
        Directory.CreateDirectory(Path.Combine(added, "src"));
        await File.WriteAllTextAsync(Path.Combine(added, "src", "main.ts"), "import.meta.env.VITE_API");
        await FromTheEnvironmentAsync(added);
        Assert.Equal(4, _publisher.Requests.Count);
        Assert.All(_publisher.Requests, r => Assert.Equal(("VITE_API", "/api"), Assert.Single(r.Variables!) is var v ? (v.Name, v.Value) : default));
        Assert.Empty(Assert.Single(_iis.Deployed).Variables!); // pages read them only while they are built
        Assert.Empty(_askedFor);

        async Task FromTheEnvironmentAsync(string source)
        {
            Guid service = Guid.NewGuid();
            await publishes.StartAsync(_pad.Id, card.Id, [new PublishItem(service, Path.GetFileName(source), source, null)]);
            await publishes.Find(service)!.Ended;
            Assert.Equal(PublishState.Done, publishes.Find(service)!.State);
        }
    }

    [Fact]
    public async Task EachListHasItsOwnValues_AndADuplicatedOneStartsWithThem()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Reads("shop", "SHOP_DB")));
        await KeepAsync(card.Id, string.Empty, null, "SHOP_DB", "test");
        await KeepAsync(card.Id, string.Empty, card.Rows[0].Project.Id, "OWN", "1");
        _dialogs.Prompt = "Live";
        await RunAsync(Choice(card.ListChoices, "deploy.list.copy"));
        Assert.Equal("OWN=1 SHOP_DB=test", await ValuesAsync(card, card.Rows[0]));

        // The window keeps to its list, also when the card shows another one meanwhile.
        _answer = async model =>
        {
            await RunAsync(card.ListChoices[0].Command!);
            Assert.Equal("Projects", card.ListName);
            VariableRowViewModel row = model.Rows.Single(r => r.Name == "SHOP_DB");
            row.Value = "live";
            await row.SetCommand.ExecuteAsync();
        };
        await RunAsync(card.VariablesCommand);
        Assert.Equal("OWN=1 SHOP_DB=test", await ValuesAsync(card, card.Rows[0]));
        await RunAsync(card.ListChoices[1].Command!);
        Assert.Equal("OWN=1 SHOP_DB=live", await ValuesAsync(card, card.Rows[0]));

        // An empty list has none.
        _answer = null;
        _dialogs.Prompt = "Empty";
        await RunAsync(Choice(card.ListChoices, "deploy.list.new"));
        await RunAsync(card.DropCommand, new[] { Reads("more", "SHOP_DB") });
        await RunAsync(card.Ask!.OnlyAddCommand);
        Assert.Equal(string.Empty, await ValuesAsync(card, card.Rows[0]));

        // An export takes each list's own values, and the next start those of lists that are gone.
        DeployElementCore core = DeployElementCore.Load(await StoredAsync(card.Id));
        VariableProject[] projects = [.. core.Data.Projects.Select(p => new VariableProject(p.Id, p.Name, p.Kind, p.Source, null, "", false))];
        DeployVariables exported = (await _setter.ForExportAsync(card.Id, id => DeployVariables.KeyOf(core.Find(id)!.List), projects))(false);
        Assert.Equal(["test", "live", null], exported.Suggested.Where(s => s.Name == "SHOP_DB").Select(s => s.Value));
        await RunAsync(card.ListChoices[1].Command!);
        string live = DeployVariables.KeyOf(card.Rows[0].Project.List);
        await RunAsync(Choice(card.ListChoices, "deploy.list.delete"));
        Assert.True((await _store.ReadAsync(card.Id)).Card.ContainsKey(live)); // an undo still finds them
        await StartAgainAsync();
        Assert.Equal([string.Empty], (await _store.ReadAsync(card.Id)).Card.Keys);
    }

    [Fact]
    public async Task ACopiedProject_TakesItsOwnValues_AndTheTwoAreApartThen()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Reads("shop", "SHOP_DB")));
        await KeepAsync(card.Id, string.Empty, null, "ALL", "card");
        await KeepAsync(card.Id, string.Empty, card.Rows[0].Project.Id, "SHOP_DB", "own");
        await RunAsync(card.Rows[0].DuplicateCommand);
        Assert.Equal("ALL=card SHOP_DB=own", await ValuesAsync(card, card.Rows[1]));
        await KeepAsync(card.Id, string.Empty, card.Rows[1].Project.Id, "SHOP_DB", "changed");
        Assert.Equal(("ALL=card SHOP_DB=own", "ALL=card SHOP_DB=changed"), (await ValuesAsync(card, card.Rows[0]), await ValuesAsync(card, card.Rows[1])));

        _dialogs.Prompt = "Live";
        await RunAsync(Choice(card.ListChoices, "deploy.list.new"));
        await RunAsync(card.ListChoices[0].Command!);
        await RunAsync(card.Rows[0].BuildMenu().Single(a => a.Id == "deploy.copyTo").Children[0].Command!);
        await RunAsync(card.ListChoices[1].Command!);
        Assert.Equal("SHOP_DB=own", await ValuesAsync(card, card.Rows[0])); // the values of the card are those of its list
    }

    [Fact]
    public async Task UseThisOne_KeepsTheValues_ThroughUndoAndRedo_AndTheNextStart()
    {
        DeployElementViewModel first = await AddAsync(Project("Hello API"));
        await RunAsync(first.Rows[0].DeployCommand);
        Guid there = first.Rows[0].Project.Id;
        await RemoveCardsAsync();
        DeployElementViewModel card = await AddAsync(Project("Hello API"));
        Guid old = card.Rows[0].Project.Id;
        await KeepAsync(card.Id, string.Empty, old, "SHOP_DB", "own");
        await RunAsync(card.RefreshCommand);
        await RunAsync(card.Rows[0].TakeOverCommand);
        Assert.Equal((there, "SHOP_DB=own"), (card.Rows[0].Project.Id, await ValuesAsync(card, card.Rows[0])));
        await KeepAsync(card.Id, string.Empty, there, "SHOP_DB", "second");

        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal((old, "SHOP_DB=second"), (Card(card.Id).Rows[0].Project.Id, await ValuesAsync(card, Card(card.Id).Rows[0])));
        await KeepAsync(card.Id, string.Empty, old, "SHOP_DB", "third");
        Assert.True(await _h.Board.RedoAsync());
        Assert.Equal((there, "SHOP_DB=third"), (Card(card.Id).Rows[0].Project.Id, await ValuesAsync(card, Card(card.Id).Rows[0])));

        await StartAgainAsync();
        Assert.Equal("SHOP_DB=third", await ValuesAsync(card, Card(card.Id).Rows[0]));
        DeployVariables stored = await _store.ReadAsync(card.Id);
        Assert.Equal((there, 0), (Assert.Single(stored.Projects).Key, stored.SameAs.Count));
    }

    [Fact]
    public async Task Clear_LeavesNoValueForTheNextProjects_AndUndoBringsThemBack()
    {
        string shop = Reads("shop", "SHOP_DB");
        DeployElementViewModel card = await AddAsync(Project("shop", source: shop));
        await KeepAsync(card.Id, string.Empty, null, "SHOP_DB", "before");
        await RunAsync(card.ClearContentCommand);
        Assert.False(card.HasContent);
        await RunAsync(card.DropCommand, new[] { shop });
        await RunAsync(card.Ask!.OnlyAddCommand);
        Assert.Equal(string.Empty, await ValuesAsync(card, card.Rows[0]));
        _answer = model =>
        {
            Assert.DoesNotContain(model.Rows, r => r.Value == "before");
            return Task.CompletedTask;
        };
        await RunAsync(card.VariablesCommand);
        await RunAsync(card.Rows[0].VariablesCommand);
        Assert.Equal(2, _askedFor.Count);

        Assert.True(await _h.Board.UndoAsync());
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal("SHOP_DB=before", await ValuesAsync(card, Card(card.Id).Rows[0]));
        Assert.True(await _h.Board.RedoAsync());
        await StartAgainAsync();
        Assert.False(_store.Has(card.Id)); // cleared, and no undo any more
    }

    [Fact]
    public async Task ASet_ShowsOnTheRow_ConnectsOnlyThen_AndWaitsForNoDeploy()
    {
        DeployProject shop = Project("shop", source: Reads("shop", "SHOP_DB"));
        var target = new DeployTarget("shop", "/", 8080, "", "shop");
        _iis.Install(Installed(shop, shop.Versions[0], target), new(DeployState.Running, null, shop.Versions[0].Id, new Uri("http://localhost:8080")));
        DeployElementViewModel card = await AddAsync(shop with { Target = target }, Project("placed", source: Reads("placed", "SHOP_DB")) with { Target = target with { Site = "placed", Pool = "placed" } });
        _answer = async model =>
        {
            Assert.Equal(0, _iis.Connects); // opening it asks Windows for nothing
            VariableRowViewModel row = model.Rows.Single(r => r.Name == "SHOP_DB");
            row.Value = "1";
            await row.SetCommand.ExecuteAsync();
            Assert.Null(row.Problem);
        };
        await RunAsync(card.VariablesCommand);
        Assert.Equal((1, 1), (_iis.Connects, _iisVariables.Calls.Count)); // the one that is only placed is not in IIS
        Assert.Equal("Running", card.Rows[0].StateText);

        // While it is changed the row says so, and what is being deployed is not changed.
        var bench = new DeployVariableCardOf(_runs, card.Id, shop.Id);
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task change = bench.ChangeAsync(async () => await gate.Task);
        await Eventually.TrueAsync(() => card.Rows[0].ToggleTip == "IIS is still changing it");
        gate.SetResult();
        await change;
        await Eventually.TrueAsync(() => card.Rows[0].ToggleCommand.CanExecute(null));
        _iis.Slow = TimeSpan.FromMilliseconds(400);
        Task deploy = _runs.RunAsync(shop.Id, DeployState.Deploying, (_, ct) => Task.Delay(400, ct));
        DeployException no = await Assert.ThrowsAsync<DeployException>(() => bench.ChangeAsync(() => Task.CompletedTask));
        Assert.Equal("It is being deployed. Try again after that.", no.Message);
        await deploy;
    }

    [Fact]
    public Task Names_KeepTheirUnderscores_AndAddressesTheirEnd() => InOwnProcessAsync(nameof(Names_KeepTheirUnderscores_AndAddressesTheirEnd), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(
            Project("vars_api", source: Reads("vars_api", "VARS_KEY")) with { Target = new DeployTarget(IisPlaces.DefaultSite, "/maswadda-vars/vars-api", 80, "", "vars_pool") },
            Project("vars_report", source: Reads("vars_report", "VARS_KEY")) with { Target = new DeployTarget(IisPlaces.DefaultSite, "/maswadda-vars/a-much-longer-name/vars-report", 80, "", "vars_pool") });
        card.UpdateSizeFromResize(480, 260, _h.Clock.UtcNow); // as it is added
        await RunAsync(card.Rows[0].DeployCommand);
        await RunAsync(card.Rows[1].DeployCommand);
        await HiddenDesktop.SettleAsync();

        Assert.Equal(["/maswadda-vars/vars-api", "/maswadda…ger-name/vars-report"], card.Rows.Select(r => r.Detail));
        TextBlock[] details = [.. SmallCard.In<TextBlock>(_padControl).Where(t => t.Name == "Detail" && t.IsVisible)];
        Assert.Equal(["http://localhost/maswadda-vars/vars-api", "http://localhost/maswadda-vars/a-much-longer-name/vars-report"], details.Select(d => d.ToolTip));
        Assert.All(details, d =>
        {
            var whole = new TextBlock { Text = d.Text, FontSize = d.FontSize, FontFamily = d.FontFamily };
            whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(whole.DesiredSize.Width <= d.ActualWidth + 1, $"{d.Text} is cut: {whole.DesiredSize.Width} of {d.ActualWidth}");
        });
        foreach (string theme in new[] { "Dark", "Light" })
        {
            System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), $"fixed-card-addresses-{theme}", 1.5);
        }

        // Deployed again by clicks: nothing is new, and the card says so.
        _iis.Taken();
        await card.AskAsync([.. card.Rows], DeployAct.Deploy);
        foreach (DeployAskItem item in card.Ask!.Items)
        {
            item.IsChecked = true;
        }

        await HiddenDesktop.SettleAsync();
        await ClickAsync(SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && b.Command == card.Ask!.AcceptCommand));
        await Eventually.TrueAsync(() => card.Notice is not null);
        Assert.Equal("vars_api and vars_report already run their newest versions.", card.Notice);
        Assert.Empty(_iis.Taken());
        foreach (string theme in new[] { "Dark", "Light" })
        {
            System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), $"already-live-{theme}", 1.5);
        }

        // A screen reader hears the names as they are: in the lines, in the setup and in IIS.
        await HiddenDesktop.ClickAsync(NameOf(0));
        await Eventually.TrueAsync(() => card.Rows[0].IsExpanded);
        await HiddenDesktop.SettleAsync();
        Assert.Contains("vars_api", Heard());
        Assert.Contains("vars_report", Heard());
        await RunAsync(card.ShowIisCommand);
        await HiddenDesktop.SettleAsync();
        Assert.Contains("vars_pool", Heard());
        Assert.All(Heard(), n => Assert.False(n.Contains("varsapi", StringComparison.Ordinal) || n.Contains("varsreport", StringComparison.Ordinal) || n.Contains("varspool", StringComparison.Ordinal), n));

        // The menu of a name keeps them, too.
        IReadOnlyList<ActionDescriptor> actions = [new ActionDescriptor("x", "vars_api", new RelayCommand(() => { }))];
        Assert.Equal("vars_api", new System.Windows.Automation.Peers.MenuItemAutomationPeer(ActionMenuBuilder.BuildMenuItem(actions[0])).GetName());

        string[] Heard() => [.. SmallCard.In<FrameworkElement>(_padControl).Where(e => e.IsVisible).Select(e => System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(e)?.GetName()).OfType<string>()];
    });

    [Fact]
    public async Task WhoSharesAPool_IsKnownFromIis()
    {
        DeployElementViewModel card = await AddAsync(Project("Vars API", source: Reads("api", "A")), Project("Vars Report", source: Reads("report", "A")));
        await RunAsync(card.Rows[0].DeployCommand);
        await RunAsync(card.Rows[1].DeployCommand);
        DeployTarget[] targets = [.. (await _iis.GetInstalledAsync()).OrderBy(i => i.Name).Select(i => i.Target)];
        int at = _iis.Pools.FindIndex(p => p.Name == targets[1].Pool);
        _iis.Pools[at] = _iis.Pools[at] with { Uses = [.. targets.Select(t => t.Site + (t.Path == "/" ? "" : t.Path)), "Other/old"] };
        await RunAsync(card.RefreshCommand);
        Assert.Equal(["Vars API", "Other/old"], On(card).Projects[1].PoolMates);
        Assert.StartsWith("Set restarts Vars Report. Vars API, Other/old can restart too", await TextAsync(card.Rows[1].Project.Id), StringComparison.Ordinal);

        async Task<string> TextAsync(Guid project)
        {
            var model = new DeployVariablesViewModel(On(card), _setter, project);
            await model.LoadAsync();
            return model.TargetText;
        }
    }

    /// <summary>The pictures for the owner, with invented projects.</summary>
    [Fact]
    public Task VariablePictures() => InOwnProcessAsync(nameof(VariablePictures), async () =>
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
            _computer.OfUser["SHOP_FILES"] = @"D:\Shop files";
            DeployElementViewModel card = await AddAsync(
                Project("Shop API", source: Reads("Shop", "SHOP_DATABASE", "SHOP_API_KEY", "SHOP_FILES", "SMTP_HOST")), Project("Admin", source: Reads("Admin", "SHOP_DATABASE", "SMTP_HOST", "ADMIN_THEME")));
            foreach (string program in Directory.EnumerateFiles(Path.Combine(_files.Root, card.Id.ToString("N")), "shop.dll", SearchOption.AllDirectories))
            {
                File.Copy(typeof(Xunit.Abstractions.ITestOutputHelper).Assembly.Location, program, overwrite: true); // a program that can be looked into
                File.WriteAllText(Path.ChangeExtension(program, ".runtimeconfig.json"), "{}");
            }

            await RunAsync(card.RefreshCommand);
            await RunAsync(card.Rows[0].DeployCommand);
            await RunAsync(card.Rows[1].DeployCommand);
            Assert.All(card.Rows, r => Assert.Equal("Running", r.StateText));
            await KeepAsync(card.Id, string.Empty, null, "SMTP_HOST", "mail.example.com");
            await KeepAsync(card.Id, string.Empty, null, "SHOP_DATABASE", "Server=SQL01;Database=Shop;Integrated Security=true");
            await _store.ChangeAsync(card.Id, v => v.With(string.Empty, card.Rows[0].Project.Id, new StoredVariable("SHOP_API_KEY", VariableState.Set, null, new TestSecretProtector().Protect("invented-secret"), true, _h.Clock.UtcNow)));
            await PictureAsync(new DeployVariablesViewModel(On(card), _setter), "card");
            await PictureAsync(new DeployVariablesViewModel(On(card), _setter, card.Rows[0].Project.Id), "one-project");
            await PictureAsync(new DeployVariablesViewModel(On(card), _setter, card.Rows[0].Project.Id), "secret", async model => await model.Rows.Single(r => r.Name == "SHOP_API_KEY").RevealCommand.ExecuteAsync());
            await _store.DeleteAsync(card.Id);
            await PictureAsync(new DeployVariablesViewModel(On(card), _setter, deploying: [.. card.Rows.Select(r => r.Project.Id)]), "before-deploy");
            await RemoveCardsAsync();
            _iis.Reset();

            async Task PictureAsync(DeployVariablesViewModel model, string name, Func<DeployVariablesViewModel, Task>? before = null)
            {
                var window = new DeployVariablesWindow(model);
                window.Show();
                await Eventually.TrueAsync(() => !model.IsLoading);
                await (before?.Invoke(model) ?? Task.CompletedTask);
                await HiddenDesktop.SettleAsync();
                await Task.Delay(300);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"wired-{name}-{theme}", 2);
                window.Close();
            }
        }
    });

    /// <summary>What the card gives to its window.</summary>
    private IVariableCard On(DeployElementViewModel card) => new DeployVariableCardOf(_runs, card.Id, Guid.Empty).Card;

    private async Task StartAgainAsync()
    {
        await Task.Delay(50);
        using var files = new DeployVariableFiles(_h.Items, _store, _setter, _h.History, NullLogger<DeployVariableFiles>.Instance);
        await files.CleanUpAsync();
    }

    /// <summary>The card's own side of the window; it is internal to the app.</summary>
    private sealed class DeployVariableCardOf(DeployRuns runs, Guid card, Guid project)
    {
        public IVariableCard Card { get; } = (IVariableCard)Activator.CreateInstance(
            typeof(DeployRuns).Assembly.GetType("Maswadda.App.Elements.DeployVariableCard")!, card, Guid.Empty, (Func<DeployElementCore>)(() => runs.ReadAsync(card).GetAwaiter().GetResult()!), runs)!;

        public Task ChangeAsync(Func<Task> work) => Card.ChangeAsync(project, async _ =>
        {
            await work();
            return new VariableResult(new DeployStatus(DeployState.Running));
        }, CancellationToken.None);
    }
}
