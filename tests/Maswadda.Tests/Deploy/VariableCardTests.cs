using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Tests.Elements.Conversion;
using Maswadda.Tests.TestDoubles;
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
        (await _b.Setter.ForDeployAsync(_b, project)).Where(c => c.Reach == VariableReach.Given).ToDictionary(c => c.Name, c => c.Value);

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
        Assert.Contains("Shop has its own value, which wins", window.Rows.Single(r => r.Name == "HOSTS").Said, StringComparison.Ordinal);
        Assert.DoesNotContain("restart", _b.Iis.Calls);
        Assert.True(window.NeedsRestart);
        Assert.Contains("Default Web Site, Payroll", window.RestartText, StringComparison.Ordinal);

        await window.RestartCommand.ExecuteAsync();
        Assert.Contains("restart", _b.Iis.Calls);
        Assert.False(window.NeedsRestart);

        await window.Rows.Single(r => r.Name == "HOSTS").Actions().Single(a => a.Id == "variable.put-back").Command!.RunAsync();
        Assert.Equal("old", _b.Windows.OfComputer["HOSTS"]);
        Assert.Equal(VariableTarget.Computer, window.Target);
        Assert.True((await OpenAsync()).IsForApps); // the choice is for this window only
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

    /// <summary>As the first export that ran on a server: one name for the card, and a secret for one project only.</summary>
    [Fact]
    public async Task AnExportedSecretOfOneProject_HasOneRow_AndGoesOnlyToItsProject()
    {
        Guid api = _b.App("Vars API", true, "COLOR", "API_KEY"), report = _b.App("Vars Report", true, "COLOR");
        await _b.Setter.SetAsync(_b, [Wish("COLOR", "blue"), Wish("API_KEY", Secret, api, isSecret: true)]);
        using VariableBench there = _b.Exported("SERVER01", (await _b.Setter.ForExportAsync(_b.Id, _ => string.Empty, _b.Projects))(false));
        var window = new DeployVariablesViewModel(there, there.Setter);
        await window.LoadAsync();
        VariableRowViewModel key = Assert.Single(window.Rows, r => r.Name == "API_KEY");
        Assert.Equal("secret, not exported  ·  only Vars API", key.Note);
        Assert.Equal("read by Vars API, Vars Report", Assert.Single(window.Rows, r => r.Name == "COLOR").Note.Split("  ·  ")[^1]);

        // A pasted value goes into that row.
        Assert.True(window.Fill($"API_KEY={Secret}\nCOLOR=red"));
        Assert.Equal(Secret, key.Value);
        await window.SetAllCommand.ExecuteAsync();
        Assert.Equal(["API_KEY", "ASPNETCORE_ENVIRONMENT", "COLOR"], (await there.Setter.ForDeployAsync(there, api)).Select(v => v.Name).Order());
        Assert.Equal(["ASPNETCORE_ENVIRONMENT", "COLOR"], (await there.Setter.ForDeployAsync(there, report)).Select(v => v.Name).Order());
        Assert.Single(window.Rows, r => r.Name == "API_KEY");
    }

    [Fact]
    public async Task ASecretOfTheCard_GoesOnlyToWhoReadsIt_AndLeavesTheOthers()
    {
        Guid api = _b.App("Vars API", true, "API_KEY"), report = _b.App("Vars Report", true, "COLOR"), late = _b.App("Late", true, "COLOR");
        // From before: everybody got it.
        VariableChange old = new("API_KEY", "old", true, _b.Clock.UtcNow);
        _b.Iis.Installed[report] = new(StringComparer.OrdinalIgnoreCase) { ["API_KEY"] = old };
        await _b.Store.ChangeAsync(_b.Id, v => v.With(string.Empty, null, new StoredVariable("API_KEY", VariableState.Set, null, new TestSecretProtector().Protect("old"), true, _b.Clock.UtcNow)));

        DeployVariablesViewModel window = await OpenAsync();
        VariableRowViewModel row = Assert.Single(window.Rows, r => r.Name == "API_KEY");
        Assert.Equal("set, not yet in Vars API  ·  still in Vars Report, which does not read it: Set takes it away  ·  goes only to Vars API", row.Note);
        Assert.Equal(VariableReach.Nowhere, Assert.Single(await _b.Setter.ForDeployAsync(_b, report)).Reach);
        Assert.Null(Assert.Single(await _b.Setter.ForDeployAsync(_b, report)).Value); // not even the helper hears it
        row.Value = Secret;
        await row.SetCommand.ExecuteAsync();
        Assert.Equal(["set API_KEY", "set API_KEY"], _b.Iis.Calls); // Late has nothing to lose, so it does not start again
        Assert.Equal(Secret, _b.Iis.Installed[api]["API_KEY"].Value);
        Assert.False(_b.Iis.Installed[report].ContainsKey("API_KEY"));
        row = Assert.Single(window.Rows, r => r.Name == "API_KEY");
        Assert.Equal(("Set", "set  ·  goes only to Vars API"), (row.Said, row.Note));

        // One project can still have it, in its own window.
        window = await OpenAsync(report);
        row = Assert.Single(window.Rows, r => r.Name == "API_KEY");
        Assert.Equal("the card's secret is not given to it: this app is not known to read it", row.Note);
        row.Value = "own";
        await row.SetCommand.ExecuteAsync();
        Assert.Equal("own", _b.Iis.Installed[report]["API_KEY"].Value);

        // What is no secret stays for all.
        await _b.Setter.SetAsync(_b, [Wish("COLOR", "blue")]);
        Assert.Equal("blue", (await ForAsync(late))["COLOR"]);
        Assert.Equal("blue", (await ForAsync(api))["COLOR"]);
    }

    [Fact]
    public async Task AProjectThatCantBeLookedInto_IsNamed_AndKeepsTheSecretItHas()
    {
        _b.App("Shop", true, "API_KEY");
        Guid closed = _b.Add(new VariableProject(Guid.NewGuid(), "Closed", DeployKind.AspNetCore, string.Empty, null, "", true));
        await _b.Setter.SetAsync(_b, [Wish("API_KEY", "1", isSecret: true)]);
        Assert.False(_b.Iis.Installed.GetValueOrDefault(closed)?.ContainsKey("API_KEY") == true);
        VariableRowViewModel row = (await OpenAsync()).Rows.Single(r => r.Name == "API_KEY");
        Assert.Equal("set  ·  not given to Closed: its code can't be looked into  ·  goes only to Shop", row.Note);
        Assert.Contains("its code can't be looked into", (await OpenAsync(closed)).Rows.Single(r => r.Name == "API_KEY").Note, StringComparison.Ordinal);

        // It had it from before: it goes on with it, and gets the new one.
        _b.Iis.Installed[closed] = new(StringComparer.OrdinalIgnoreCase) { ["API_KEY"] = new VariableChange("API_KEY", "1", true, _b.Clock.UtcNow) };
        await _b.Setter.SetAsync(_b, [Wish("API_KEY", "2", isSecret: true)]);
        Assert.Equal("2", _b.Iis.Installed[closed]["API_KEY"].Value);
        Assert.Equal("set  ·  goes only to Shop, Closed", (await OpenAsync()).Rows.Single(r => r.Name == "API_KEY").Note);
    }

    [Fact]
    public async Task ASecretThatNobodyIsKnownToRead_IsForTheOnlyProject_AndOtherwiseForNone()
    {
        Guid shop = _b.App("Shop", true, "A");
        DeployVariablesViewModel window = await OpenAsync();
        window.NewName = "HIDDEN_KEY";
        window.AddCommand.Execute(null);
        Assert.Equal(string.Empty, window.NewName);
        window.Rows.Single(r => r.Name == "HIDDEN_KEY").Value = Secret;
        await window.Rows.Single(r => r.Name == "HIDDEN_KEY").SetCommand.ExecuteAsync();
        Assert.Equal(Secret, _b.Iis.Installed[shop]["HIDDEN_KEY"].Value);
        Assert.Equal("Set", Assert.Single(window.Rows, r => r.Name == "HIDDEN_KEY").Said);

        _b.App("Admin", true, "A");
        window = await OpenAsync();
        window.NewName = "OTHER_KEY";
        window.AddCommand.Execute(null);
        window.Rows.Single(r => r.Name == "OTHER_KEY").Value = Secret;
        await window.Rows.Single(r => r.Name == "OTHER_KEY").SetCommand.ExecuteAsync();
        VariableRowViewModel row = window.Rows.Single(r => r.Name == "OTHER_KEY");
        Assert.StartsWith("Kept on the card. No app gets it", row.Said, StringComparison.Ordinal);
        Assert.Equal("set, but no app is known to read it, so none gets it", row.Note);
        Assert.DoesNotContain(_b.Iis.Installed.Values, v => v.ContainsKey("OTHER_KEY"));
    }

    [Fact]
    public async Task WhoSharesThePool_IsNamedBeforeSet()
    {
        Guid report = _b.App("Vars Report", true, "COLOR");
        Assert.Equal("Set restarts Vars Report.", (await OpenAsync(report)).TargetText);
        _b.Change(report, p => p with { PoolMates = ["Vars API", "Default Web Site/old"] });
        Assert.Equal("Set restarts Vars Report. Vars API, Default Web Site/old can restart too: they share the application pool.", (await OpenAsync(report)).TargetText);
        _b.App("Vars API", true, "COLOR");
        Assert.Equal("Set restarts Vars Report, Vars API. Default Web Site/old can restart too: it shares the application pool.", (await OpenAsync()).TargetText);
    }

    [Fact]
    public async Task TheRestartNotice_GoesWithTheChange_UnlessIisHasIt()
    {
        _b.App("Shop", true, "HOSTS");
        _b.Windows.OfComputer["HOSTS"] = "old";
        DeployVariablesViewModel window = await OpenAsync();
        window.IsForComputer = true;
        await ChangeAsync("new");
        Assert.True(window.NeedsRestart);
        await window.Rows.Single(r => r.Name == "HOSTS").PutBackCommand.ExecuteAsync();
        Assert.False(window.NeedsRestart); // IIS never had another one

        // Restarted from here with the changed value: then the old one needs a restart again.
        await ChangeAsync("new");
        await window.RestartCommand.ExecuteAsync();
        Assert.False(window.NeedsRestart);
        await window.Rows.Single(r => r.Name == "HOSTS").PutBackCommand.ExecuteAsync();
        Assert.True(window.NeedsRestart);
        await window.RestartCommand.ExecuteAsync();

        // Restarted by somebody else.
        await ChangeAsync("newer");
        Assert.True(window.NeedsRestart);
        _b.Clock.Advance(TimeSpan.FromMinutes(1));
        _b.Iis.Start = _b.Clock.UtcNow;
        _b.Clock.Advance(TimeSpan.FromMinutes(1));
        await window.Rows.Single(r => r.Name == "HOSTS").PutBackCommand.ExecuteAsync();
        Assert.True(window.NeedsRestart);
        _b.Iis.Start = _b.Clock.UtcNow.AddMinutes(1);
        Assert.False((await OpenAsync()).NeedsRestart);

        async Task ChangeAsync(string value)
        {
            window.Rows.Single(r => r.Name == "HOSTS").Value = value;
            await window.Rows.Single(r => r.Name == "HOSTS").SetCommand.ExecuteAsync();
        }
    }

    [Fact]
    public async Task TheBox_ShowsTheValueOfTheChosenTarget_AndKeepsWhatWasTyped()
    {
        Guid shop = _b.App("Shop", true, "COLOR", "OTHER", "SHOP_KEY");
        _b.Windows.OfComputer["COLOR"] = "of the computer";
        _b.Windows.OfUser["OTHER"] = "of the user";
        await _b.Setter.SetAsync(_b, [Wish("COLOR", "of the app"), Wish("SHOP_KEY", Secret, isSecret: true)]);
        DeployVariablesViewModel window = await OpenAsync();
        VariableRowViewModel color = Row("COLOR");
        Assert.Equal("of the app", color.Value);
        window.IsForComputer = true;
        Assert.Equal(("of the computer", "system variable of DEV-PC  ·  Shop has its own value, which wins"), (color.Value, color.Note));
        Assert.Equal((string.Empty, false, false), (Row("SHOP_KEY").Value, Row("SHOP_KEY").SaysSet, Row("SHOP_KEY").SetCommand.CanExecute(null)));

        color.Value = "another";
        await color.SetCommand.ExecuteAsync();
        Assert.Equal(("another", "another"), (Row("COLOR").Value, _b.Windows.OfComputer["COLOR"]));
        Assert.Equal("of the app", _b.Iis.Installed[shop]["COLOR"].Value);

        // My user, with a value of its own again.
        window.IsForUser = true;
        Assert.Equal(("of the user", string.Empty), (Row("OTHER").Value, Row("COLOR").Value));
        Assert.Equal("user variable of DEV-PC", Row("OTHER").Note);
        Row("COLOR").Value = "mine";
        window.IsForApps = true;
        Assert.Equal("of the app", Row("COLOR").Value); // what is typed for my user is not for the apps
        window.IsForUser = true;
        await Row("COLOR").SetCommand.ExecuteAsync();
        Assert.Equal(("mine", "mine"), (Row("COLOR").Value, _b.Windows.OfUser["COLOR"]));
        Assert.Equal("It has this value already", Row("COLOR").SetTip);
        window.IsForApps = true;
        Assert.Equal(("of the app", true), (Row("COLOR").Value, Row("SHOP_KEY").SaysSet));

        // Only one row for another place: it stays there after Set.
        Row("COLOR").Actions().Single(a => a.Id == "variable.set-for").Children.Single(c => c.Label == "My User").Command!.Execute(null);
        Assert.Equal("mine", Row("COLOR").Value);
        Row("COLOR").Value = "mine too";
        await Row("COLOR").SetCommand.ExecuteAsync();
        Assert.Equal(("mine too", VariableTarget.User), (Row("COLOR").Value, Row("COLOR").Target));
        Assert.StartsWith("for my user", Row("COLOR").Note, StringComparison.Ordinal);

        VariableRowViewModel Row(string name) => window.Rows.Single(r => r.Name == name);
    }

    [Fact]
    public async Task AnAddedName_ShowsWhatWindowsHas()
    {
        _b.App("Shop", true, "A");
        _b.Windows.OfComputer["THERE"] = "already";
        DeployVariablesViewModel window = await OpenAsync();
        window.IsForComputer = true;
        window.NewName = "ASPNETCORE_PORT";
        window.AddCommand.Execute(null);
        Assert.NotNull(window.Problem);
        window.NewName = "THERE";
        window.AddCommand.Execute(null);
        VariableRowViewModel row = window.Rows.Single(r => r.Name == "THERE");
        await Eventually.TrueAsync(() => row.Value == "already");
        Assert.False(row.SetCommand.CanExecute(null));
        window.NewName = "X=1";
        window.AddCommand.Execute(null);
        Assert.Equal("1", window.Rows.Single(r => r.Name == "X").Value);
        Assert.True(window.Rows.Single(r => r.Name == "X").SetCommand.CanExecute(null));
    }

    /// <summary>Every text that a control could be bound to, at every moment.</summary>
    private static List<string> Watch(DeployVariablesViewModel window, string secret)
    {
        List<string> seen = [];
        var known = new HashSet<VariableRowViewModel>();
        window.PropertyChanged += (_, _) => Look(window);
        window.Rows.CollectionChanged += (_, _) => Rows();
        Rows();
        return seen;

        void Rows()
        {
            foreach (VariableRowViewModel row in window.Rows)
            {
                if (known.Add(row))
                {
                    row.PropertyChanged += (_, _) => Look(row);
                }

                Look(row);
            }
        }

        void Look(object source) => seen.AddRange(source.GetType().GetProperties().Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0)
            .Where(p => ((string?)p.GetValue(source))?.Contains(secret, StringComparison.Ordinal) == true).Select(p => p.Name));
    }

    [Theory]
    [InlineData("set")]
    [InlineData("all")]
    [InlineData("refused")]
    [InlineData("deploy")]
    [InlineData("choice")]
    [InlineData("back")]
    public async Task AStoredSecret_IsNeverInAnyText_WhenNobodyClickedTheEye(string how)
    {
        Guid shop = _b.App("Shop", true, "SHOP_KEY", "COLOR");
        await _b.Setter.KeepAsync(_b, [Wish("SHOP_KEY", Secret, isSecret: true)]); // the app is behind, so Set needs it
        _b.Windows.OfComputer["SHOP_KEY"] = "of the computer";
        DeployVariablesViewModel window = how == "deploy" ? new DeployVariablesViewModel(_b, _b.Setter, deploying: [shop]) : new DeployVariablesViewModel(_b, _b.Setter);
        List<string> seen = Watch(window, Secret);
        await window.LoadAsync();
        Assert.True(Key().SaysSet);
        switch (how)
        {
            case "set":
                await Key().SetCommand.ExecuteAsync();
                Assert.Equal((Secret, "Set"), (_b.Iis.Installed[shop]["SHOP_KEY"].Value, Key().Said));
                break;
            case "all":
            case "deploy":
                window.Rows.Single(r => r.Name == "COLOR").Value = "blue";
                await window.SetAllCommand.ExecuteAsync();
                Assert.Equal((Secret, "blue"), ((await ForAsync(shop))["SHOP_KEY"], (await ForAsync(shop))["COLOR"]));
                break;
            case "refused":
                _b.Iis.Refuses[shop] = "It ended.";
                await Key().SetCommand.ExecuteAsync();
                Assert.Contains("It ended.", Key().Problem, StringComparison.Ordinal);
                break;
            case "choice":
                window.IsForComputer = true;
                window.IsForApps = true;
                Key().Actions().Single(a => a.Id == "variable.set-for").Children.Single(c => c.Label == "My User").Command!.Execute(null);
                Key().Actions().Single(a => a.Id == "variable.set-for").Children.Single(c => c.Label == "These Apps").Command!.Execute(null);
                ActionDescriptor mark = Key().Actions().Single(a => a.Id == "variable.secret");
                Assert.Equal((false, "Show the value with the eye first"), (mark.IsEnabled, mark.ToolTip));
                mark.Command!.Execute(null);
                break;
            default:
                window.IsForComputer = true;
                Key().HiddenText = "another";
                await Key().SetCommand.ExecuteAsync();
                await Key().PutBackCommand.ExecuteAsync();
                Assert.Equal(("of the computer", string.Empty), (Key().HiddenText, Key().ShownText));
                window.IsForApps = true;
                break;
        }

        Assert.Empty(seen);
        Assert.False(Key().IsRevealed);

        VariableRowViewModel Key() => window.Rows.Single(r => r.Name == "SHOP_KEY");
    }

    [Fact]
    public async Task TheEye_ShowsIt_AndEverythingElseHidesItAgain()
    {
        Guid shop = _b.App("Shop", true, "SHOP_KEY");
        await _b.Setter.KeepAsync(_b, [Wish("SHOP_KEY", Secret, isSecret: true)]);
        DeployVariablesViewModel window = await OpenAsync();
        await Key().RevealCommand.ExecuteAsync();
        Assert.Equal((Secret, string.Empty), (Key().ShownText, Key().HiddenText));
        await Key().RevealCommand.ExecuteAsync();
        Assert.Equal((string.Empty, string.Empty, true), (Key().ShownText, Key().Value, Key().SaysSet)); // forgotten, not only covered

        await Key().RevealCommand.ExecuteAsync();
        VariableRowViewModel before = Key();
        await before.SetCommand.ExecuteAsync();
        Assert.Equal(Secret, _b.Iis.Installed[shop]["SHOP_KEY"].Value);
        Assert.All(new[] { before, Key() }, r => Assert.Equal((true, string.Empty), (r.IsHidden, r.ShownText)));

        // Another place, and what is typed over it.
        await Key().RevealCommand.ExecuteAsync();
        window.IsForComputer = true;
        window.IsForApps = true;
        Assert.Equal((false, true, string.Empty), (Key().IsRevealed, Key().SaysSet, Key().Value));
        await Key().RevealCommand.ExecuteAsync();
        Key().ShownText = "typed";
        _b.Iis.Refuses[shop] = "It ended.";
        await Key().SetCommand.ExecuteAsync();
        Assert.Equal((true, "typed", string.Empty), (Key().IsHidden, Key().HiddenText, Key().ShownText)); // still there to try again

        window.IsForComputer = true;
        Assert.Equal(string.Empty, Key().Value); // a typed secret does not go along to where everybody can read it
        window.IsForApps = true;
        Assert.Equal("typed", Key().HiddenText);

        // Erased again: it says that one is set.
        window = await OpenAsync();
        Key().Value = "x";
        Key().Value = string.Empty;
        Assert.True(Key().SaysSet);

        // Windows has one that looks like a secret under a harmless name, and one that the user marked.
        _b.App("Other", true, "PLACE", "MARKED");
        _b.Windows.OfComputer["PLACE"] = "Server=x;Password=hunter2hunter2";
        window = await OpenAsync();
        window.IsForComputer = true;
        VariableRowViewModel place = window.Rows.Single(r => r.Name == "PLACE"), marked = window.Rows.Single(r => r.Name == "MARKED");
        Assert.Equal((true, string.Empty), (place.IsHidden, place.ShownText));
        marked.Actions().Single(a => a.Id == "variable.secret").Command!.Execute(null);
        marked.HiddenText = "mine";
        await marked.SetCommand.ExecuteAsync();
        marked = window.Rows.Single(r => r.Name == "MARKED");
        Assert.Equal((true, "mine"), (marked.IsHidden, marked.HiddenText));

        VariableRowViewModel Key() => window.Rows.Single(r => r.Name == "SHOP_KEY");
    }

    [Fact]
    public async Task TheWindow_OpensForTheApps_AlsoWithAFileThatKeptAnotherChoice()
    {
        _b.App("Shop", true, "COLOR");
        await _b.Setter.KeepAsync(_b, [Wish("COLOR", "blue")]);
        string file = Path.Combine(_b.Options.DataDirectory, Maswadda.Infrastructure.Deploy.VariableStore.PlaceOf(_b.Id)), text = await File.ReadAllTextAsync(file);
        Assert.DoesNotContain("SetFor", text, StringComparison.OrdinalIgnoreCase);
        foreach (string name in new[] { "SetFor", "setFor" })
        {
            await File.WriteAllTextAsync(file, "{\"" + name + "\":1," + text.TrimStart()[1..]);
            DeployVariablesViewModel window = await OpenAsync();
            Assert.Equal((VariableTarget.Apps, true, "blue"), (window.Target, window.IsForApps, window.Rows.Single(r => r.Name == "COLOR").Value));
            window.IsForComputer = true;
            Assert.True((await OpenAsync()).IsForApps);
        }
    }

    [Fact]
    public async Task ForTheComputer_ANameHasOneRow_AndWhatWasTypedWaits()
    {
        Guid shop = _b.App("Shop", true, "COLOR"), admin = _b.App("Admin", true, "COLOR"), jobs = _b.App("Jobs", true, "COLOR", "ONLY");
        await _b.Setter.SetAsync(_b, [Wish("COLOR", "card"), Wish("COLOR", "of shop", shop), Wish("COLOR", "of admin", admin), Wish("ONLY", "1", jobs)]);
        DeployVariablesViewModel window = await OpenAsync();
        Assert.Equal(3, Colors().Length);
        Colors()[0].Value = "typed for all";
        Colors()[1].Value = "typed for one";
        string[] texts = [.. Colors().Select(r => r.Value)];

        window.IsForComputer = true;
        VariableRowViewModel only = Assert.Single(Colors());
        Assert.Equal("no system variable yet  ·  Shop, Admin, Jobs have their own value, which wins", only.Note);
        Assert.Single(window.Rows, r => r.Name == "ONLY");
        only.Value = "of the computer";
        window.IsForUser = true;
        Assert.Single(Colors()).Value = "of the user";
        window.IsForApps = true;
        Assert.Equal(texts, Colors().Select(r => r.Value));
        window.IsForComputer = true;
        Assert.Equal("of the computer", Assert.Single(Colors()).Value);

        // Also after it was set, which reads everything again.
        _b.Iis.Calls.Clear();
        await window.SetAllCommand.ExecuteAsync();
        Assert.Equal(["computer COLOR"], _b.Iis.Calls);
        Assert.Equal("of the computer", Assert.Single(Colors()).Value);
        window.IsForApps = true;
        Assert.Equal(texts, Colors().Select(r => r.Value));
        window.IsForUser = true;
        Assert.Equal("of the user", Assert.Single(Colors()).Value);

        // Only projects have it: one row that speaks for none of them.
        await _b.Setter.SetAsync(_b, [Wish("COLOR", null, state: VariableState.LeftOut), Wish("COLOR", "of jobs", jobs)]);
        window = await OpenAsync();
        Assert.Equal(3, Colors().Length);
        window.IsForUser = true;
        Assert.Equal((string.Empty, "no user variable yet  ·  Shop, Admin, Jobs have their own value, which wins"), (Assert.Single(Colors()).Value, Colors()[0].Note));

        VariableRowViewModel[] Colors() => [.. window.Rows.Where(r => r.Name == "COLOR")];
    }

    [Fact]
    public async Task WhatWasTakenForTheDeploy_GoesWhereItWasTakenFor()
    {
        Guid shop = _b.App("Shop", true, "COLOR"), admin = _b.App("Admin", true, "COLOR");
        await _b.Setter.SetAsync(_b, [Wish("COLOR", "a", shop), Wish("COLOR", "b", admin)]);
        var window = new DeployVariablesViewModel(_b, _b.Setter, deploying: [shop, admin]);
        await window.LoadAsync();
        foreach (VariableRowViewModel row in window.Rows.Where(r => r.Name == "COLOR"))
        {
            row.Value = "new " + row.Note[^4..];
            await row.SetCommand.ExecuteAsync();
            Assert.Equal(("Taken, set with the deploy", "It is set with the deploy", false), (row.Said, row.SetTip, row.SetCommand.CanExecute(null)));
        }

        window.IsForComputer = true;
        Assert.Null(window.Rows.Single(r => r.Name == "COLOR").Said);
        await window.WithoutCommand.ExecuteAsync();
        Assert.True(window.IsAccepted);
        Assert.False(_b.Windows.OfComputer.ContainsKey("COLOR"));
        Assert.StartsWith("new ", (await ForAsync(shop))["COLOR"], StringComparison.Ordinal);
        Assert.StartsWith("new ", (await ForAsync(admin))["COLOR"], StringComparison.Ordinal);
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
