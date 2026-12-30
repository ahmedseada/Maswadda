using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The variables of a card and its projects: order, leaving out, the window before a deploy, and Windows' own ones.</summary>
public sealed class VariableCardTests : IDisposable
{
    private const string Secret = "planted-secret-3";
    private readonly VariableBench _b = new();

    public void Dispose() => _b.Dispose();

    private static VariableWish Wish(string name, string? value, Guid? project = null, VariableState state = VariableState.Set, bool isSecret = false) => new(name, project, state, value, isSecret);

    private async Task<Dictionary<string, string?>> ForAsync(Guid project) =>
        _b.Setter.ChangesOf(await _b.Store.ReadAsync(_b.Id), string.Empty, project).ToDictionary(c => c.Name, c => c.Value);

    private async Task<DeployVariablesViewModel> OpenAsync(Guid? project = null)
    {
        var model = new DeployVariablesViewModel(_b, _b.Setter, project);
        await model.LoadAsync();
        Assert.Null(model.Problem);
        return model;
    }

    [Fact]
    public async Task TheCardIsForAll_AProjectsValueWins_AndAProjectCanLeaveOneOut()
    {
        Guid shop = _b.App("Shop", true, "A"), admin = _b.App("Admin", true), late = _b.App("Late", false);
        await _b.Setter.SetAsync(_b, [Wish("A", "card"), Wish("B", "card")]);
        await _b.Setter.SetAsync(_b, [Wish("A", "own", shop), Wish("B", null, admin, VariableState.LeftOut)]);

        Assert.Equal(("own", "card"), ((await ForAsync(shop))["A"], (await ForAsync(shop))["B"]));
        Assert.Equal(("card", null), ((await ForAsync(admin))["A"], (await ForAsync(admin))["B"]));
        Assert.Equal(("card", "card"), ((await ForAsync(late))["A"], (await ForAsync(late))["B"])); // it gets them with its first deploy
        Assert.Equal(("own", "card", null), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[admin]["A"].Value, _b.Iis.Installed[admin]["B"].Value));
        Assert.False(_b.Iis.Installed.ContainsKey(late));

        // A change of the card goes past the project with its own value.
        _b.Iis.Calls.Clear();
        await _b.Setter.SetAsync(_b, [Wish("A", "card 2")]);
        Assert.Equal(("own", "card 2"), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[admin]["A"].Value));
        Assert.Equal(["set A"], _b.Iis.Calls);

        await _b.Setter.SetAsync(_b, [Wish("A", null, shop, VariableState.FromCard), Wish("B", null, admin, VariableState.FromCard)]);
        Assert.Equal(("card 2", "card"), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[admin]["B"].Value));
    }

    [Fact]
    public async Task OneAppThatFails_DoesNotStopTheOthers_AndIsNamed()
    {
        Guid shop = _b.App("Shop", true, "A"), admin = _b.App("Admin", true, "A"), jobs = _b.App("Jobs", true, "A");
        _b.Iis.Refuses[admin] = "It ended when it started.";
        DeployVariablesViewModel window = await OpenAsync();
        window.Rows.Single(r => r.Name == "A").Value = "x";
        await window.Rows.Single(r => r.Name == "A").SetCommand.ExecuteAsync();

        VariableRowViewModel row = window.Rows.Single(r => r.Name == "A");
        Assert.Equal("Set", row.Said);
        Assert.StartsWith("Admin did not take it", row.Problem, StringComparison.Ordinal);
        Assert.Equal(("x", "x"), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[jobs]["A"].Value));
        Assert.Contains("not yet in Admin", row.Note, StringComparison.Ordinal);

        // When nobody takes it, the card does not keep it.
        await _b.Setter.SetAsync(_b, [Wish("ONLY", "y", admin)]);
        Assert.DoesNotContain("ONLY", (await ForAsync(admin)).Keys);
    }

    [Fact]
    public async Task ASecret_IsProtectedInTheFile_AndReadOnlyAfterTheEye()
    {
        Guid shop = _b.App("Shop", true, "SHOP_API_KEY");
        DeployVariablesViewModel window = await OpenAsync();
        VariableRowViewModel row = window.Rows.Single(r => r.Name == "SHOP_API_KEY");
        Assert.True(row.IsHidden);
        Assert.Equal("Type a value first", row.SetTip);
        row.Value = Secret;
        await row.SetCommand.ExecuteAsync();
        Assert.Equal(Secret, _b.Iis.Installed[shop]["SHOP_API_KEY"].Value);
        Assert.DoesNotContain(Secret, _b.StoredText, StringComparison.Ordinal);

        row = (await OpenAsync()).Rows.Single(r => r.Name == "SHOP_API_KEY");
        Assert.Equal((string.Empty, true, false), (row.Value, row.SaysSet, row.SetCommand.CanExecute(null)));
        await row.RevealCommand.ExecuteAsync();
        Assert.Equal((Secret, true, false), (row.Value, row.IsShown, row.SetCommand.CanExecute(null)));
        Assert.Equal("It has this value already", row.SetTip);

        // Set in IIS and not known to the card: IIS tells it, after the click.
        await _b.Store.ChangeAsync(_b.Id, _ => DeployVariables.Nothing);
        row = (await OpenAsync()).Rows.Single(r => r.Name == "SHOP_API_KEY");
        Assert.True(row.SaysSet);
        Assert.DoesNotContain("reveal SHOP_API_KEY", _b.Iis.Calls);
        await row.RevealCommand.ExecuteAsync();
        Assert.Equal(Secret, row.Value);
    }

    [Fact]
    public async Task OnlyThatRowIsSet_AndPastedLinesFillMany()
    {
        Guid shop = _b.App("Shop", true, "A", "B");
        DeployVariablesViewModel window = await OpenAsync(shop);
        Assert.True(window.Fill("A=1\nB=2\nNEW=3\nASPNETCORE_PORT=4"));
        Assert.Contains("ASPNETCORE_PORT", window.Problem, StringComparison.Ordinal);
        Assert.Empty(_b.Iis.Calls);
        await window.Rows.Single(r => r.Name == "A").SetCommand.ExecuteAsync();
        Assert.Equal(["set A"], _b.Iis.Calls);
        Assert.Equal(("2", "3"), (window.Rows.Single(r => r.Name == "B").Value, window.Rows.Single(r => r.Name == "NEW").Value)); // still typed in

        await window.SetAllCommand.ExecuteAsync();
        Assert.Equal(2, _b.Iis.Calls.Count); // the rest with one start
        Assert.False(window.SetAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task DefaultsComeFromTheUser_ThenTheSystem_ThenLaunchSettings()
    {
        _b.App("Shop", false, new Dictionary<string, string> { ["C"] = "launch", ["B"] = "launch", ["ASPNETCORE_ENVIRONMENT"] = "Development" }, "A", "B", "D", "PATH");
        _b.Windows.OfUser["A"] = "user";
        _b.Windows.OfComputer["A"] = _b.Windows.OfComputer["B"] = "system";
        _b.Windows.OfUser["NOT_READ"] = "never shown";
        DeployVariablesViewModel window = await OpenAsync();
        Assert.Equal([("D", ""), ("A", "user"), ("ASPNETCORE_ENVIRONMENT", "Production"), ("B", "system"), ("C", "launch")],
            window.Rows.Select(r => (r.Name, r.Value)).OrderBy(r => r.Item1 == "D" ? 0 : 1).ThenBy(r => r.Name, StringComparer.Ordinal));
        Assert.Equal("D", window.Rows[0].Name); // what needs a value stands on top
        Assert.Contains("user variable of DEV-PC", window.Rows.Single(r => r.Name == "A").Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFirstDeployAsks_TheSecondDoesNot_AndANewNameAsksForThatOne()
    {
        Guid shop = _b.App("Shop", false, "A");
        List<string[]> asked = [];
        var windows = new DeployVariableWindows(_b.Setter, async model =>
        {
            await model.LoadAsync();
            asked.Add([.. model.Rows.Where(r => r.NeedsLook).Select(r => r.Name)]);
            foreach (VariableRowViewModel row in model.Rows.Where(r => r.NeedsLook))
            {
                row.Value = "typed";
                await row.SetCommand.ExecuteAsync();
            }

            Assert.Empty(_b.Iis.Calls); // nothing is written before the deploy
            await model.SetAllCommand.ExecuteAsync();
            Assert.True(model.IsAccepted);
        });
        IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>> first = (await windows.BeforeDeployAsync(_b, [shop]))!;
        Assert.Equal([("A", "typed"), ("ASPNETCORE_ENVIRONMENT", "Production")], first[shop].Select(v => (v.Name, v.Value!)).OrderBy(v => v.Name));
        Assert.Empty(_b.Iis.Calls);

        IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>> second = (await windows.BeforeDeployAsync(_b, [shop]))!;
        Assert.Equal(2, second[shop].Count);
        Assert.Single(asked);

        File.AppendAllText(Path.Combine(_b.Projects[0].Source, "Program.cs"), "\n_ = Environment.GetEnvironmentVariable(\"NEW_ONE\");");
        Assert.Equal(3, (await windows.BeforeDeployAsync(_b, [shop]))![shop].Count);
        Assert.Equal([["A"], ["NEW_ONE"]], asked);
    }

    [Fact]
    public async Task DeployWithout_IsNotAskedAgain_AndCancelKeepsNothing()
    {
        Guid shop = _b.App("Shop", false, "A"), admin = _b.App("Admin", false, "A");
        bool goesOn = false;
        int shown = 0;
        var windows = new DeployVariableWindows(_b.Setter, async model =>
        {
            shown++;
            await model.LoadAsync();
            VariableRowViewModel row = model.Rows.Single(r => r.Name == "A");
            row.Value = "typed";
            await row.SetCommand.ExecuteAsync();
            if (goesOn)
            {
                await model.WithoutCommand.ExecuteAsync();
            }
            else
            {
                model.CancelCommand.Execute(null);
            }
        });
        Assert.Null(await windows.BeforeDeployAsync(_b, [shop, admin]));
        Assert.Equal(DeployVariables.Nothing.Card.Count, (await _b.Store.ReadAsync(_b.Id)).Card.Count);

        goesOn = true;
        IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>> with = (await windows.BeforeDeployAsync(_b, [shop, admin]))!;
        Assert.Equal(["typed", "typed"], with.Values.Select(v => Assert.Single(v).Value)); // one window for both
        await _b.Store.ChangeAsync(_b.Id, v => v.Without(string.Empty, null, "A"));
        Assert.NotNull(await windows.BeforeDeployAsync(_b, [shop, admin]));
        Assert.Equal(2, shown);
    }

    [Fact]
    public async Task OnlyTheEnvironmentThatWouldBeProduction_IsNoReasonForAWindow()
    {
        Guid shop = _b.App("Shop", false);
        var windows = new DeployVariableWindows(_b.Setter, _ => throw new InvalidOperationException("No window is needed."));
        Assert.Empty((await windows.BeforeDeployAsync(_b, [shop]))![shop]);
        _b.App("Other", false, "NEEDED");
        _b.Windows.OfComputer["NEEDED"] = "of the server"; // then nothing is missing
        Assert.NotNull(await windows.BeforeDeployAsync(_b, [.. _b.Projects.Select(p => p.Id)]));
    }

    [Fact]
    public async Task SystemVariables_SayWhatTheyChange_AndIisRestartsOnlyAfterAClick()
    {
        _b.App("Shop", true, "HOSTS", "NEW");
        _b.Windows.OfComputer["HOSTS"] = "old";
        await _b.Setter.SetAsync(_b, [Wish("HOSTS", "of the app")]);
        DeployVariablesViewModel window = await OpenAsync();
        window.IsForComputer = true;
        window.Rows.Single(r => r.Name == "HOSTS").Value = "new";
        window.Rows.Single(r => r.Name == "NEW").Value = "1";
        Assert.Contains("every user can read them", window.TargetText, StringComparison.Ordinal);
        Assert.EndsWith("There already and changed: HOSTS.", window.TargetText, StringComparison.Ordinal);

        await window.Rows.Single(r => r.Name == "HOSTS").SetCommand.ExecuteAsync();
        Assert.Equal("new", _b.Windows.OfComputer["HOSTS"]);
        Assert.False(_b.Windows.OfComputer.ContainsKey("NEW"));
        Assert.Contains("Shop has an own value, which wins", window.Rows.Single(r => r.Name == "HOSTS").Said, StringComparison.Ordinal);
        Assert.DoesNotContain("restart", _b.Iis.Calls);
        Assert.True(window.NeedsRestart);
        Assert.Contains("Default Web Site, Payroll", window.RestartText, StringComparison.Ordinal);

        await window.RestartCommand.ExecuteAsync();
        Assert.Contains("restart", _b.Iis.Calls);
        Assert.False(window.NeedsRestart);

        await window.Rows.Single(r => r.Name == "HOSTS").Actions().Single(a => a.Id == "variable.put-back").Command!.RunAsync();
        Assert.Equal("old", _b.Windows.OfComputer["HOSTS"]);
        Assert.Equal(VariableTarget.Computer, (await _b.Store.ReadAsync(_b.Id)).SetFor); // the choice is kept with the card
    }

    [Fact]
    public async Task MyUser_SaysHowManyAppsRunAsThatAccount()
    {
        Guid shop = _b.App("Shop", true, "A");
        _b.App("Admin", true, "A");
        _b.Change(shop, p => p with { Pool = p.Pool! with { Identity = IisIdentity.ServiceAccount, UserName = @"dev-pc\Sara" } });
        DeployVariablesViewModel window = await OpenAsync();
        window.IsForUser = true;
        Assert.Contains(@"DEV-PC\sara", window.TargetText, StringComparison.Ordinal);
        Assert.Contains("1 of 2 here", window.TargetText, StringComparison.Ordinal);
        window.Rows.Single(r => r.Name == "A").Value = "1";
        await window.Rows.Single(r => r.Name == "A").SetCommand.ExecuteAsync();
        Assert.Equal("1", _b.Windows.OfUser["A"]);
        Assert.Empty(_b.Iis.Calls);
    }

    [Fact]
    public async Task TheMenu_LeavesOut_GoesBack_AndSetsOneForAnotherPlace()
    {
        Guid shop = _b.App("Shop", true, "A"), admin = _b.App("Admin", true, "A");
        await _b.Setter.SetAsync(_b, [Wish("A", "1")]);
        DeployVariablesViewModel window = await OpenAsync();
        VariableRowViewModel row = window.Rows.Single(r => r.Name == "A");
        await row.Actions().Single(a => a.Id == "variable.leave").Children.Single(c => c.Label == "Admin").Command!.RunAsync();
        Assert.Equal(("1", null), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[admin]["A"].Value));
        row = window.Rows.Single(r => r.Name == "A");
        Assert.Contains("not for Admin", row.Note, StringComparison.Ordinal);

        row.Actions().Single(a => a.Id == "variable.own").Children.Single(c => c.Label == "Admin").Command!.Execute(null);
        VariableRowViewModel own = window.Rows.Single(r => r.Note.Contains("only Admin", StringComparison.Ordinal));
        own.Value = "2";
        await own.SetCommand.ExecuteAsync();
        Assert.Equal(("1", "2"), (_b.Iis.Installed[shop]["A"].Value, _b.Iis.Installed[admin]["A"].Value));

        row = window.Rows.First(r => r.Name == "A");
        await row.Actions().Single(a => a.Id == "variable.default").Command!.RunAsync();
        Assert.Null(_b.Iis.Installed[shop]["A"].Value);

        row = window.Rows.First(r => r.Name == "A");
        row.Actions().Single(a => a.Id == "variable.set-for").Children.Single(c => c.Label == "My User").Command!.Execute(null);
        row.Value = "3";
        await row.SetCommand.ExecuteAsync();
        Assert.Equal("3", _b.Windows.OfUser["A"]);
        Assert.Equal(VariableTarget.Apps, window.Target);
    }

    [Fact]
    public async Task AnUnconnectedCard_AsksWindows_AndKeepsTheValueWhenTheUserSaysNo()
    {
        _b.App("Shop", true, "A");
        (_b.IsConnected, _b.ConnectFails) = (false, "Windows was not allowed to start the helper.");
        DeployVariablesViewModel window = await OpenAsync();
        window.Rows.Single(r => r.Name == "A").Value = "1";
        await window.Rows.Single(r => r.Name == "A").SetCommand.ExecuteAsync();
        Assert.Equal(_b.ConnectFails, window.Rows.Single(r => r.Name == "A").Problem);
        Assert.Empty(_b.Iis.Calls);
    }

    [Fact]
    public async Task AnExport_GivesDefaults_AndSecretsOnlyWithTheTick()
    {
        Guid shop = _b.App("Shop", true, new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Development" }, "DB", "SHOP_KEY", "FOLDER", "NOWHERE");
        _b.Windows.OfUser["DB"] = "Server=localhost;Database=x";
        _b.Windows.OfUser["FOLDER"] = "blue";
        _b.Windows.OfUser["NOT_READ"] = "private";
        await _b.Setter.SetAsync(_b, [Wish("SHOP_KEY", Secret, isSecret: true)]);

        Func<bool, DeployVariables> of = await _b.Setter.ForExportAsync(_b.Id, _ => string.Empty, _b.Projects);
        using VariableBench without = _b.Exported("SERVER01", of(false));
        Assert.DoesNotContain(Secret, without.StoredText, StringComparison.Ordinal);
        Assert.DoesNotContain("private", without.StoredText, StringComparison.Ordinal);
        Assert.DoesNotContain("Development", without.StoredText, StringComparison.Ordinal);
        without.Windows.OfComputer["FOLDER"] = "of the server";

        var window = new DeployVariablesViewModel(without, without.Setter);
        await window.LoadAsync();
        VariableRowViewModel key = window.Rows.Single(r => r.Name == "SHOP_KEY"), db = window.Rows.Single(r => r.Name == "DB");
        Assert.Equal((string.Empty, "secret, not exported"), (key.Value, key.Note));
        Assert.Equal(("Server=localhost;Database=x", "user variable of DEV-PC, check it", true), (db.Value, db.Note, db.NeedsLook));
        Assert.Equal(("of the server", "Production"), (window.Rows.Single(r => r.Name == "FOLDER").Value, window.Rows.Single(r => r.Name == "ASPNETCORE_ENVIRONMENT").Value));
        Assert.All(window.Rows, r => Assert.False(r.SaysSet)); // only suggestions

        using VariableBench with = _b.Exported("SERVER02", of(true));
        Assert.Contains(Secret, with.StoredText, StringComparison.Ordinal);
        window = new DeployVariablesViewModel(with, with.Setter);
        await window.LoadAsync();
        key = window.Rows.Single(r => r.Name == "SHOP_KEY");
        Assert.Equal((Secret, true), (key.Value, key.IsHidden));
        await key.SetCommand.ExecuteAsync();
        Assert.DoesNotContain(Secret, with.StoredText, StringComparison.Ordinal); // set, so no longer in clear
        _ = shop;
    }

    [Fact]
    public async Task ANameThatOnlyOneProjectReads_AndHasItsOwnValueFor_StandsThereOnce()
    {
        Guid shop = _b.App("Shop", true, "ONE", "BOTH"), admin = _b.App("Admin", true, "BOTH");
        await _b.Setter.SetAsync(_b, [Wish("ONE", "1", shop), Wish("BOTH", "2", shop)]);
        DeployVariablesViewModel window = await OpenAsync();
        Assert.Equal("only Shop", Assert.Single(window.Rows, r => r.Name == "ONE").Note.Split("  ·  ")[1]);
        Assert.Equal(2, window.Rows.Count(r => r.Name == "BOTH")); // Admin still has none
        Assert.Contains("read by Admin", window.Rows.First(r => r.Name == "BOTH" && r.NeedsLook).Note, StringComparison.Ordinal);
        _ = admin;
    }

    [Fact]
    public async Task ABuild_GetsOnlyWhatItReads()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_b.Root, "web", "src")).Parent!.FullName;
        File.WriteAllText(Path.Combine(folder, "package.json"), """{"name":"web","scripts":{"build":"vite build"}}""");
        File.WriteAllText(Path.Combine(folder, "src", "main.ts"), "import.meta.env.VITE_API");
        Guid web = _b.Add(new VariableProject(Guid.NewGuid(), "Web", DeployKind.Static, folder, null, "", true));
        await _b.Setter.SetAsync(_b, [Wish("VITE_API", "/api"), Wish("SHOP_KEY", Secret, isSecret: true), Wish("OWN", "1", web)]);
        Assert.Empty(_b.Iis.Calls);
        Assert.Equal(["OWN", "VITE_API"], (await _b.Setter.ForBuildAsync(_b, web)).Select(v => v.Name).Order());
    }
}

file static class Commands
{
    public static Task RunAsync(this System.Windows.Input.ICommand command) => ((Maswadda.App.ViewModels.AsyncRelayCommand)command).ExecuteAsync();
}
