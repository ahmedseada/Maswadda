using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Environment variables in installed copies, over fakes of IIS and of the computer.</summary>
public sealed class IisVariableTests : IDisposable
{
    private const string Secret = "planted-secret-1";
    private static readonly DeployTarget Place = new("Default Web Site", "/shop", 80, "", "shop");
    private static readonly DateTimeOffset T = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    private static VariableChange Set(string name, string? value, int minute = 0, bool isSecret = false, bool isOfProject = false, bool decides = false) => new(name, value, isSecret, T.AddMinutes(minute), isOfProject, decides);

    private string Live => _b.LiveFolder("Default Web Site", "/shop");

    private Dictionary<string, string> Now() => WebConfig.VariablesOf(Live).ToDictionary();

    [Fact]
    public async Task ADeploySetsThem_ANewVersionASwitchAndARestartKeepThem()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("A", "1"), Set("KEY", Secret, isSecret: true)] });
        Assert.Equal(("1", Secret), (Now()["A"], Now()["KEY"]));

        await _b.Work.SetVariablesAsync(id, [Set("A", "2", 5)], default);
        _b.Restart();

        // The card says again what it said before the change here: the later word stays.
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v2", 2) with { Variables = [Set("A", "1"), Set("B", "new", 6)] });
        Assert.Equal(("2", "new", Secret), (Now()["A"], Now()["B"], Now()["KEY"]));

        await _b.Work.SetVariablesAsync(id, [Set("B", null, 7)], default);
        await _b.Work.SwitchAsync(id, "v1", default);
        Assert.Equal(["A", "KEY"], Now().Keys.Order());
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v3", 3) with { Variables = [Set("B", "new", 6)] });
        Assert.False(Now().ContainsKey("B")); // taken away after that

        // At another place, too.
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place with { Path = "/store" }, id, "v4", 4));
        Assert.Equal("2", WebConfig.VariablesOf(_b.LiveFolder("Default Web Site", "/store")).ToDictionary()["A"]);
    }

    [Fact]
    public async Task AChange_StartsOnlyThatAppAgain_AndNeverItsPool()
    {
        Guid shop = Guid.NewGuid(), admin = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop", "outofprocess"), Place, shop));
        await _b.DeployAsync(_b.Request(_b.Net("Admin", "outofprocess"), Place with { Path = "/admin" }, admin, name: "Admin"));
        string other = File.ReadAllText(Path.Combine(_b.LiveFolder("Default Web Site", "/admin"), "web.config"));
        await _b.Work.StatusAsync([shop, admin], default); // both run in the pool's newest process
        _b.Iis.Calls.Clear();
        int starts = _b.Probe.Starts;

        VariableResult result = await _b.Work.SetVariablesAsync(shop, [Set("A", "1")], default);

        Assert.Null(result.Refused);
        Assert.Equal(DeployState.Running, result.Status.State);
        Assert.Empty(_b.Iis.Calls);
        Assert.Equal(starts + 1, _b.Probe.Starts);
        Assert.Equal(other, File.ReadAllText(Path.Combine(_b.LiveFolder("Default Web Site", "/admin"), "web.config")));
    }

    [Fact]
    public async Task AnAppThatDoesNotStartWithThem_HasItsOldOnesAgain()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("A", "good")] });
        _b.Probe.EndsWith = config => config.Contains("wrong", StringComparison.Ordinal);

        VariableResult result = await _b.Work.SetVariablesAsync(id, [Set("A", "wrong", 1), Set("B", "wrong too", 1)], default);

        Assert.NotNull(result.Refused);
        Assert.DoesNotContain("wrong too", result.Refused, StringComparison.Ordinal);
        Assert.Equal(DeployState.Running, result.Status.State);
        Assert.Equal(("good", false), (Now()["A"], Now().ContainsKey("B")));

        // The refused ones do not come back with the next version.
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v2", 2) with { Variables = [Set("A", "wrong", 1), Set("B", "wrong too", 1)] });
        Assert.Equal(("good", false), (Now()["A"], Now().ContainsKey("B")));
    }

    [Fact]
    public async Task TheProjectsOwnOnes_StayUnlessChanged_AndComeBack()
    {
        Guid id = Guid.NewGuid();
        string folder = _b.Net("Shop");
        string config = Path.Combine(folder, "web.config");
        File.WriteAllText(config, File.ReadAllText(config).Replace("/>\n</system.webServer>", "/></system.webServer>", StringComparison.Ordinal)
            .Replace("hostingModel=\"inprocess\" />", "hostingModel=\"inprocess\"><environmentVariables><environmentVariable name=\"Mode\" value=\"own\" /><environmentVariable name=\"Other\" value=\"stays\" /></environmentVariables></aspNetCore>", StringComparison.Ordinal));
        await _b.DeployAsync(_b.Request(folder, Place, id));
        Assert.Equal([("Mode", false), ("Other", false)], _b.Work.Variables(id).Select(v => (v.Name, v.IsSet)));

        await _b.Work.SetVariablesAsync(id, [Set("MODE", "mine <&\"'> %PATH% é")], default);
        Assert.Equal([("mine <&\"'> %PATH% é", true), ("stays", false)], _b.Work.Variables(id).Select(v => (v.Value!, v.IsSet)));

        await _b.Work.SetVariablesAsync(id, [Set("MODE", null, 1)], default);
        Assert.Equal([("own", false), ("stays", false)], _b.Work.Variables(id).Select(v => (v.Value!, v.IsSet)));
    }

    [Fact]
    public async Task ASecret_IsOnlyInTheWebConfig_ThatOnlyThePoolReads()
    {
        Guid id = Guid.NewGuid();
        List<string> steps = [];
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("KEY", Secret, isSecret: true)] }, steps);
        await _b.Work.SetVariablesAsync(id, [Set("KEY", Secret + "2", 1, isSecret: true)], default);

        IisVariable shown = Assert.Single(_b.Work.Variables(id));
        Assert.Equal((null, true), (shown.Value, shown.IsSecret));
        Assert.Equal(Secret + "2", _b.Work.Variable(id, "key"));

        string[] with = [.. Directory.EnumerateFiles(_b.Root, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains(Secret, StringComparison.Ordinal))];
        Assert.Equal([Path.Combine(Live, "web.config")], with);
        Assert.Equal([WindowsAccounts.PoolSid("shop").Value], _b.Rights.Readers[Live]);
        Assert.DoesNotContain(steps, s => s.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, $"{Set("KEY", Secret)} {shown} {new CardVariable("KEY", Secret, true, T, false)} {new StoredVariable("KEY", VariableState.Set, Secret, null, true, T)}", StringComparison.Ordinal);

        DeployException refused = await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetVariablesAsync(id, [Set("KEY", Secret + "\u0001")], default));
        Assert.DoesNotContain(Secret, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOldVersion_HoldsNoSecretThatWasReplaced_AndAnOldAccountMayNotReadAnyMore()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("KEY", Secret, isSecret: true)] });
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v2", 2));
        await _b.Work.SetVariablesAsync(id, [Set("KEY", "another", 1, isSecret: true)], default);
        Assert.DoesNotContain(Directory.EnumerateFiles(_b.Root, "web.config", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains(Secret, StringComparison.Ordinal));

        await _b.Work.SetPoolAccountAsync("shop", new IisAccount(IisIdentity.ServiceAccount, @"CORP\svc", "pw"), default);
        Assert.All(Directory.EnumerateDirectories(Path.GetDirectoryName(Live)!).Where(f => File.Exists(Path.Combine(f, "web.config"))), f => Assert.Equal([FakeAccounts.ServiceSid], _b.Rights.Readers[f]));
    }

    [Fact]
    public async Task WhatACardSays_NeverReplacesAProjectsOwnValue_UnlessTheProjectGivesItUp()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("A", "own", isOfProject: true)] });
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v2", 2) with { Variables = [Set("A", "card", 5)] });
        Assert.Equal("own", Now()["A"]);
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v3", 3) with { Variables = [Set("A", "card", 5, decides: true)] });
        Assert.Equal("card", Now()["A"]);
    }

    [Fact]
    public async Task ASecretThatIsNotRead_LeavesTheApp_AndComesBackWhenAVersionReadsIt()
    {
        Guid id = Guid.NewGuid();
        VariableChange key = Set("KEY", Secret, isSecret: true), gone = key with { Value = null, Reach = VariableReach.Nowhere }, follows = Set("KEY", "newer", 5, isSecret: true) with { Reach = VariableReach.WhereItIs };
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [key, Set("A", "1")] });
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v2", 2) with { Variables = [follows] });
        Assert.Equal("newer", Now()["KEY"]);
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v3", 3) with { Variables = [gone] });
        Assert.Equal("newer", Now()["KEY"]); // set here after that was said
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v4", 4) with { Variables = [gone with { SetAt = follows.SetAt }] });
        Assert.Equal(["A"], Now().Keys);
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v5", 5) with { Variables = [follows] });
        Assert.Equal(["A"], Now().Keys); // it has none, so it gets none
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id, "v6", 6) with { Variables = [key] });
        Assert.Equal(Secret, Now()["KEY"]);

        // A project's own is not the card's to take.
        await _b.Work.SetVariablesAsync(id, [Set("KEY", "own", 9, isSecret: true, isOfProject: true)], default);
        await _b.Work.SetVariablesAsync(id, [gone, Set("A", "2", 10)], default);
        Assert.Equal(("own", "2"), (Now()["KEY"], Now()["A"]));

        // An app that needs it after all has it again.
        await _b.Work.SetVariablesAsync(id, [Set("KEY", Secret, 11, isSecret: true, decides: true)], default);
        _b.Probe.EndsWith = config => !config.Contains(Secret, StringComparison.Ordinal);
        Assert.NotNull((await _b.Work.SetVariablesAsync(id, [gone], default)).Refused);
        Assert.Equal(Secret, Now()["KEY"]);
    }

    [Fact]
    public async Task ANoteThatCameWithTheFiles_MeansNothing_AndPagesGetNone()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("Shop"), Place, id) with { Variables = [Set("A", "1")] });
        string copy = _b.Net("Shop");
        File.Copy(Path.Combine(Live, "web.config"), Path.Combine(copy, "web.config"), overwrite: true);
        Guid second = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(copy, Place with { Path = "/b" }, second, name: "B"));
        Assert.Equal([("A", false)], _b.Work.Variables(second).Select(v => (v.Name, v.IsSet)));

        Guid pages = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Pages(), Place with { Path = "/p", Pool = "pages" }, pages, name: "P", kind: DeployKind.Static) with { Variables = [Set("A", "1")] });
        Assert.Empty(_b.Work.Variables(pages));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetVariablesAsync(pages, [Set("A", "1")], default));
    }

    [Theory]
    [InlineData("A=B")]
    [InlineData(" A")]
    [InlineData("")]
    [InlineData("A\nB")]
    [InlineData("ASPNETCORE_PORT")]
    [InlineData("ASPNETCORE_IIS_HTTPAUTH")]
    public async Task AWrongName_IsRefusedByTheHelper(string name) =>
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("Shop"), Place) with { Variables = [Set(name, "1")] }));

    [Fact]
    public void SystemVariables_KeepTheirOldValueForAdministrators_AndGetItBack()
    {
        _b.Computer.Variables["MASWADDA_TEST_A"] = new SystemVariable("%SystemRoot%\\x", IsExpanded: true);
        _b.Work.SetComputerVariables([Set("MASWADDA_TEST_A", "1"), Set("MASWADDA_TEST_B", Secret)]);
        _b.Work.SetComputerVariables([Set("MASWADDA_TEST_A", "2")]);
        Assert.Equal([("MASWADDA_TEST_A", true), ("MASWADDA_TEST_B", false)], _b.Work.ComputerVariables().Select(v => (v.Name, v.WasThere)).Order());
        Assert.Equal(0, _b.Computer.Restarts); // never by itself

        string kept = Assert.Single(Directory.EnumerateFiles(_b.Root, "*", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains(Secret, StringComparison.Ordinal));
        Assert.Equal(_b.Places.Installed, Path.GetDirectoryName(kept));
        Assert.Contains(_b.Rights.Readers, r => r.Key.StartsWith(kept, StringComparison.OrdinalIgnoreCase) && r.Value.Length == 0);

        _b.Restart();
        _b.Work.PutComputerVariableBack("maswadda_test_a");
        _b.Work.PutComputerVariableBack("MASWADDA_TEST_B");
        Assert.Equal(new SystemVariable("%SystemRoot%\\x", true), _b.Computer.Read("MASWADDA_TEST_A"));
        Assert.Null(_b.Computer.Read("MASWADDA_TEST_B"));
        Assert.False(File.Exists(kept));

        _b.Work.SetComputerVariables([Set("MASWADDA_TEST_A", "3")]);
        _b.Computer.Variables["MASWADDA_TEST_A"] = new SystemVariable("somebody else");
        Assert.Throws<DeployException>(() => _b.Work.PutComputerVariableBack("MASWADDA_TEST_A"));
        Assert.Equal("somebody else", _b.Computer.Read("MASWADDA_TEST_A")!.Value);
    }

    [Theory]
    [InlineData("Path")]
    [InlineData("SystemRoot")]
    [InlineData("PROCESSOR_ARCHITECTURE")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("COR_PROFILER")]
    public void WhatWindowsNeeds_IsNeverASystemVariableOfOurs(string name)
    {
        Assert.Throws<DeployException>(() => _b.Work.SetComputerVariables([Set("MASWADDA_TEST_A", "1"), Set(name, "x")]));
        Assert.Empty(_b.Computer.Variables);
    }
}
