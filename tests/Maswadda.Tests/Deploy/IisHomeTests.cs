using System.Diagnostics;
using System.Text.Json.Nodes;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>
/// The one folder that IIS runs an app from: the usual one, the one that was chosen, and those that are refused. IIS is in memory and
/// every folder is below a temporary one, whose <c>wwwroot</c> is that of Default Web Site.
/// </summary>
public sealed class IisHomeTests : IDisposable
{
    private const string Default = "Default Web Site";
    private static readonly DeployTarget Shop = new(Default, "/shop", 0, "", "P");

    private readonly IisWorkbench _b = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly List<string> _links = [];

    private string InWwwRoot => Path.Combine(_b.WwwRoot, "Shop");

    private string Live => _b.LiveFolder(Default, "/shop");

    private string Chosen => Path.Combine(_b.Root, "Apps", "My shop");

    private InstalledProject Installed => _b.Work.Installed().Single(p => p.ProjectId == _id);

    public void Dispose()
    {
        _links.ForEach(Directory.Delete);
        _b.Dispose();
    }

    [Fact]
    public async Task UnderAWebsite_ItIsInTheWebsitesFolder_AndOnlyItsPoolReadsIt()
    {
        // The website above answers at this address until IIS has the application, and again when it is gone.
        List<(string Step, string[] Readers)> seen = [];
        _b.Iis.Before = step => seen.Add((step, _b.Rights.Readers.GetValueOrDefault(InWwwRoot, [])));
        Assert.Equal(new DeployFolderAnswer(InWwwRoot), Find(null));
        await DeployAsync(1);

        Assert.Equal((InWwwRoot, InWwwRoot), (Live, Installed.Folder));
        Assert.True(File.Exists(Path.Combine(Live, "App.dll")));
        Assert.Empty(seen.Single(s => s.Step == "SetApplication").Readers);
        Assert.Equal([WindowsAccounts.PoolSid("P").Value], _b.Rights.Readers[Live]);
        Assert.DoesNotContain(_b.Rights.Writers.Keys, w => w.StartsWith(_b.WwwRoot, StringComparison.OrdinalIgnoreCase));

        _b.Work.Remove(_id);
        Assert.Empty(seen.Single(s => s.Step == "RemoveApplication").Readers);
        Assert.Empty(Directory.GetFileSystemEntries(_b.WwwRoot));
    }

    [Theory]
    [InlineData("Own", "/", 8080)]
    [InlineData(Default, "/", 0)]
    public async Task AWebsiteOfItsOwn_IsBesideWwwroot(string site, string path, int port)
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(site, path, port, "", "P")));

        Assert.Equal(Path.Combine(_b.Root, "Shop"), _b.LiveFolder(site, path));
    }

    [Fact]
    public async Task TheFolderIsThatOfTheAddress_SoNoOtherAddressLeadsIntoIt()
    {
        Assert.Equal(Path.Combine(_b.WwwRoot, "store"), Find(null, Shop with { Path = "/store" }).Folder);
        Assert.Equal(Path.Combine(_b.WwwRoot, "company", "shop"), Find(null, Shop with { Path = "/company/shop" }).Folder);

        // Not in the folder of another app, and not where a second website shows it too.
        await _b.DeployAsync(_b.Request(_b.Net("Company"), Shop with { Path = "/company", Pool = "Q" }, name: "Company"));
        Assert.Equal(new DeployFolderAnswer(Path.Combine(_b.Root, "Shop")), Find(null, Shop with { Path = "/company/shop" }));
        _b.Iis.Sites.Add(new StoredSite("Second", 9, IisRunState.Started, [new("http", "*", 81, "")], [new("/", "DefaultAppPool", _b.WwwRoot)]));
        Assert.Equal(new DeployFolderAnswer(Path.Combine(_b.Root, "Shop")), Find(null));
        Assert.Contains("Second/Shop", Find(InWwwRoot).Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EveryVersion_IsInTheSameFolder_AndTheBackupIsOutsideTheWebsites(bool isOneDisk)
    {
        _b.IsOneDisk = isOneDisk;
        List<string> had = [];
        _b.Iis.Before = _ =>
        {
            // Whatever happens at this moment, IIS has all files of a version.
            if (_b.Iis.Sites[0].At("/shop") is { } now)
            {
                had.Add(now.Folder);
                Assert.True(File.Exists(Path.Combine(now.Folder, "App.dll")) && File.Exists(Path.Combine(now.Folder, "web.config")), now.Folder);
            }
        };
        for (int i = 1; i <= 3; i++)
        {
            Assert.Equal(DeployState.Running, (await DeployAsync(i)).State);
            Assert.Equal(InWwwRoot, Live);
            await File.WriteAllTextAsync(Path.Combine(Live, "changed.txt"), $"{i}");
            _b.Restart();
        }

        Assert.Equal(["v2", "v3"], _b.VersionsOf(_id));
        string backup = Path.Combine(_b.OwnFolder(_id), "v2");
        Assert.Equal((backup, "2"), (_b.FolderOf(_id, "v2"), await File.ReadAllTextAsync(Path.Combine(backup, "changed.txt"))));
        Assert.Empty(_b.Rights.Readers[backup]);
        Assert.Equal(["Shop"], Directory.GetFileSystemEntries(_b.WwwRoot).Select(Path.GetFileName));

        DeployStatus back = await _b.Work.SwitchAsync(_id, "v2", CancellationToken.None);
        Assert.Equal((DeployState.Running, "v2", InWwwRoot, "3"), (back.State, back.LiveVersion, Live, await File.ReadAllTextAsync(Path.Combine(Live, "changed.txt"))));
        ChangedFiles changed = _b.Work.Changed(_id, CancellationToken.None);
        Assert.Equal((true, 0), (changed.IsKnown, changed.Count)); // the dates went along
        Assert.Equal(["v2", "v3"], _b.VersionsOf(_id));
        Assert.Equal(_b.OwnFolder(_id), Path.GetDirectoryName(_b.FolderOf(_id, "v3")));

        // The same version again, and the backup deleted.
        await DeployAsync(2);
        Assert.Equal("3", await File.ReadAllTextAsync(Path.Combine(Live, "changed.txt")));
        _b.Work.DeleteVersion(_id, "v3");
        Assert.Equal((InWwwRoot, 1), (Live, _b.VersionsOf(_id).Length));

        // What did not come from a deploy is not deleted.
        _b.Work.Remove(_id);
        Assert.Equal([Path.Combine(InWwwRoot, "changed.txt")], Directory.EnumerateFiles(_b.WwwRoot, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
        Assert.Contains(_b.Places.Installed, had.Select(f => Path.GetDirectoryName(Path.GetDirectoryName(f))!)); // where a new version runs first
    }

    [Theory]
    [InlineData("SetApplication")]
    [InlineData("RecyclePool")]
    [InlineData("does not start there")]
    [InlineData("off")]
    public async Task WhenTheFilesCannotGoIn_TheNewVersionRunsBesideIt_AndTheNextDeployTriesAgain(string how)
    {
        await DeployAsync(1);
        List<string> steps = [];
        using var stop = new CancellationTokenSource();
        await _b.Work.DeployAsync(_b.Request(_b.Net("App"), Shop, _id, "v2", 2), step =>
        {
            steps.Add(step);
            if (!step.StartsWith("Putting the files into", StringComparison.Ordinal))
            {
            }
            else if (how == "off")
            {
                stop.Cancel();
            }
            else if (how == "does not start there")
            {
                _b.Probe.AnswerOf = folder => folder == InWwwRoot ? new ProbeAnswer(500, "500.30") : null;
            }
            else
            {
                _b.Iis.FailAt = how;
            }
        }, stop.Token);

        _b.Restart();
        string beside = Path.Combine(_b.OwnFolder(_id), "v2");
        Assert.Equal((beside, beside, "v2", "v1"), (Live, Installed.Folder, Installed.LiveVersion, Installed.Backup));
        Assert.StartsWith($"Warning: it runs from {beside}, because ", steps.Single(s => s.StartsWith("Warning", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(DeployState.Running, (await _b.Work.StatusAsync([_id], CancellationToken.None))[_id].State);
        Assert.Equal(new DeployFolderAnswer(InWwwRoot, From: beside), Find(null));

        _b.Probe.AnswerOf = _ => null;
        await DeployAsync(3);
        Assert.Equal((InWwwRoot, "v2"), (Live, Installed.Backup));
        Assert.Equal(["v2", "v3"], _b.VersionsOf(_id));
        Assert.True(File.Exists(Path.Combine(_b.FolderOf(_id, "v2"), "App.dll")));
    }

    [Fact]
    public async Task AFileThatIsOpen_LeavesTheAppRunning_AndTheBackupWhole()
    {
        await DeployAsync(1);
        List<string> steps = [];
        using (new FileStream(Path.Combine(InWwwRoot, "App.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await _b.DeployAsync(_b.Request(_b.Net("App"), Shop, _id, "v2", 2), steps);
        }

        Assert.Contains(steps, s => s.StartsWith("Warning", StringComparison.Ordinal) && s.Contains("another program has files in it open", StringComparison.Ordinal));
        Assert.Equal(Path.Combine(_b.OwnFolder(_id), "v2"), Live);
        Assert.Equal(4, Directory.GetFiles(_b.FolderOf(_id, "v1")).Length + 1);
        await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None);
        Assert.Equal((InWwwRoot, "v1"), (Live, Installed.LiveVersion));
    }

    [Fact]
    public async Task AVersionThatDoesNotStart_LeavesTheOneBeforeInTheFolder()
    {
        await DeployAsync(1);
        _b.Probe.AnswerOf = folder => folder == InWwwRoot ? null : new ProbeAnswer(500, "500.30");
        Assert.Equal(DeployState.FailedToStart, (await DeployAsync(2)).State);
        Assert.Equal(InWwwRoot, _b.FolderOf(_id, "v1"));

        // Back at once, without a copy, and the broken one goes.
        Assert.Equal(DeployState.Running, (await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None)).State);
        Assert.Equal(InWwwRoot, Live);
        Assert.Equal(["v1"], _b.VersionsOf(_id));
    }

    [Fact]
    public async Task AChosenFolder_IsKept_UntilAnotherIsChosen()
    {
        string second = Path.Combine(_b.Root, "Second");
        await DeployAsync(1, Chosen);
        Assert.Equal((Chosen, null), (Live, Find(null).From));
        await DeployAsync(2);
        Assert.Equal(Chosen, Live);

        Assert.Equal(new DeployFolderAnswer(second, From: Chosen), Find(second));
        await DeployAsync(3, second);
        Assert.Equal((second, false), (Live, Directory.Exists(Chosen)));
        Assert.Equal(["v2", "v3"], _b.VersionsOf(_id));

        // The folder above the one before holds only that one.
        await DeployAsync(4, Chosen);
        string withTheSameName = _b.Net("App");
        await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(withTheSameName, Path.GetFileName(Chosen))).FullName, "a.txt"), "x");
        await _b.DeployAsync(_b.Request(withTheSameName, Shop, _id, "v5", 5) with { Folder = Path.GetDirectoryName(Chosen) });
        Assert.True(File.Exists(Path.Combine(Chosen, "a.txt"))); // of the new version
        await DeployAsync(5);
        Assert.Equal((Path.GetDirectoryName(Chosen), false), (Live, Directory.Exists(Chosen)));

        Assert.Equal(InWwwRoot, Find("").Folder);
        await DeployAsync(6, "");
        Assert.Equal(InWwwRoot, Live);
    }

    [Fact]
    public async Task ANewPlace_WithTheSameFolder_TakesItAlong()
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Own", "/", 8080, "", "P"), _id) with { Folder = Chosen });
        await DeployAsync(2, Chosen);
        Assert.Equal((Chosen, "v2"), (Live, Installed.LiveVersion));
        Assert.DoesNotContain(_b.Iis.Sites, s => s.Name == "Own");

        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Own", "/", 8080, "", "P"), _id, "v3", 3));
        Assert.Equal(Path.Combine(_b.Root, "Shop"), _b.LiveFolder("Own", "/"));
        Assert.False(Directory.Exists(Chosen));
    }

    [Fact]
    public async Task WhatSomebodyPutThere_IsNeverTouched()
    {
        string theirs = Directory.CreateDirectory(InWwwRoot).FullName;
        await File.WriteAllTextAsync(Path.Combine(theirs, "mine.txt"), "x");
        Assert.Contains("no Deploy card put there", Find(theirs).Problem, StringComparison.Ordinal);
        await Assert.ThrowsAsync<DeployException>(() => DeployAsync(1, theirs));
        await DeployAsync(1);
        Assert.Equal(Path.Combine(_b.Root, "Shop"), Live);

        // And what came into the app's folder after the deploy stays when the app goes, closed for everybody but administrators.
        await Task.Delay(50);
        Directory.CreateDirectory(Path.Combine(Live, "files"));
        await File.WriteAllTextAsync(Path.Combine(Live, "files", "notes.txt"), "x");
        string folder = Live;
        _b.Work.Remove(_id);
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(theirs).Select(Path.GetFileName));
        Assert.Equal([Path.Combine(folder, "files", "notes.txt")], Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
        Assert.Empty(_b.Rights.Readers[folder]);
    }

    [Fact]
    public async Task AFailedDeploy_LeavesNothingInWwwroot()
    {
        _b.Iis.FailAt = "SetApplication";

        await Assert.ThrowsAsync<DeployException>(() => DeployAsync(1));

        Assert.Empty(Directory.GetFileSystemEntries(_b.WwwRoot));
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(@"C:\", "whole drive")]
    [InlineData(@"C:\Windows\Shop", "folder of Windows")]
    [InlineData(@"C:\Program Files", "folder of Windows")]
    [InlineData(@"C:\PROGRA~1\Shop", "folder of Windows")]
    [InlineData(@"C:\ProgramData\Shop", "folder of Windows")]
    [InlineData(@"C:\$Recycle.Bin\Shop", "folder of Windows")]
    [InlineData(@"\\server\share\Shop", "not on the network")]
    [InlineData(@"\\?\C:\Shop", "not a folder that can be used")]
    [InlineData(@"C:\Apps\..\Windows\Shop", "not a folder that can be used")]
    [InlineData("Shop", "not a folder that can be used")]
    [InlineData("{root}", "")]
    [InlineData(@"{root}\wwwroot", "folder of IIS itself. Choose a new folder in it")]
    [InlineData(@"{root}\logs\Shop", "folder of IIS itself")]
    [InlineData(@"{root}\wwwroot\elsewhere", "could show its files at Default Web Site/elsewhere")]
    [InlineData(@"{root}\Maswadda\Shop", "its own files")]
    [InlineData(@"{root}\Data", "its own files")]
    [InlineData(@"{root}\Other", "“Other”")]
    [InlineData(@"{root}\Other\Shop", "“Other”")]
    [InlineData(@"{root}\Hand", "Default Web Site/hand runs from")]
    [InlineData(@"{root}\Hand\app\Shop", "could show its files")]
    [InlineData(@"{root}\Link\Shop", "is a link")]
    [InlineData(@"{root}\file.txt", "is a file")]
    [InlineData(@"{root}\file.txt\Shop", "is a file")]
    [InlineData(@"{root}\Full", "no Deploy card put there")]
    public async Task AFolderThatIsNotForApps_IsRefused_ByTheDeployToo(string folder, string why)
    {
        await _b.DeployAsync(_b.Request(_b.Net("Other"), new DeployTarget("Other", "/", 8081, "", "Q"), name: "Other"));
        string hand = Directory.CreateDirectory(Path.Combine(_b.Root, "Hand", "app")).FullName;
        _b.Iis.SetApplication(Default, "/hand", "DefaultAppPool", hand);
        Directory.CreateDirectory(Path.Combine(_b.Root, "Real"));
        Junction(Path.Combine(_b.Root, "Link"), Path.Combine(_b.Root, "Real"));
        await File.WriteAllTextAsync(Path.Combine(_b.Root, "file.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_b.Root, "Full", "x"));
        folder = folder.Replace("{root}", _b.Root, StringComparison.Ordinal);
        string before = _b.Iis.Picture();

        Assert.Contains(why, Assert.IsType<string>(Find(folder).Problem), StringComparison.Ordinal);
        Assert.Contains(why, (await Assert.ThrowsAsync<DeployException>(() => DeployAsync(1, folder))).Message, StringComparison.Ordinal);
        Assert.Equal((before, 1), (_b.Iis.Picture(), _b.Work.Installed().Count));
        Assert.False(Directory.Exists(folder) && File.Exists(Path.Combine(folder, "App.dll")) && folder != Path.Combine(_b.Root, "Other"));
    }

    [Fact]
    public async Task WhileOneWaitsForItsApp_NoOtherGetsItsFolder()
    {
        var gate = new TaskCompletionSource();
        _b.Probe.Slow = ("/shop", gate.Task);
        Task<DeployStatus> first = DeployAsync(1, Chosen);
        while (_b.Work.Installed().Count == 0)
        {
            await Task.Delay(10);
        }

        DeployRequest other = _b.Request(_b.Net("Other"), Shop with { Path = "/other", Pool = "Q" }, name: "Other") with { Folder = Chosen.ToUpperInvariant() };
        Assert.Contains("“Shop”", (await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(other))).Message, StringComparison.Ordinal);
        gate.SetResult();
        Assert.Equal(DeployState.Running, (await first).State);
    }

    [Fact]
    public async Task TwoUpdatesAtTheSameTime_BothEndInTheirFolders()
    {
        var other = Guid.NewGuid();
        var turns = new Turns();
        DeployRequest Of(int day, bool isOther) => isOther ? _b.Request(_b.Net("Other"), Shop with { Path = "/other", Pool = "Q" }, other, $"v{day}", day, "Other") : _b.Request(_b.Net("App"), Shop, _id, $"v{day}", day);
        async Task<DeployStatus> RunAsync(DeployRequest request)
        {
            using Turn turn = await turns.EnterAsync(_b.Work.ReachOf(request), CancellationToken.None);
            return await _b.Work.DeployAsync(request, _ => { }, CancellationToken.None, turn);
        }

        for (int day = 1; day <= 3; day++)
        {
            DeployStatus[] both = await Task.WhenAll(Task.Run(() => RunAsync(Of(day, false))), Task.Run(() => RunAsync(Of(day, true))));
            Assert.All(both, s => Assert.Equal(DeployState.Running, s.State));
        }

        Assert.Equal((InWwwRoot, Path.Combine(_b.WwwRoot, "Other")), (Live, _b.LiveFolder(Default, "/other")));
        Assert.Equal((2, 2), (_b.VersionsOf(_id).Length, _b.VersionsOf(other).Length));
    }

    [Fact]
    public void AClosedFolder_StaysClosed_WhenItGoesIntoAWebsite()
    {
        // The real rights of Windows: a folder that is renamed keeps its own, and takes nothing from where it comes to.
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        string from = Directory.CreateDirectory(Path.Combine(_b.Root, "closed")).FullName;
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(from, "inner")).FullName, "a.txt"), "x");
        new WindowsRights().LetRead(from, [me.User!]);
        Directory.Move(from, InWwwRoot);

        string[] who = ["S-1-5-18", "S-1-5-32-544", me.User!.Value];
        Assert.True(new DirectoryInfo(InWwwRoot).GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(who.Order(), Of(new DirectoryInfo(InWwwRoot).GetAccessControl()));
        Assert.Equal(who.Order(), Of(new FileInfo(Path.Combine(InWwwRoot, "inner", "a.txt")).GetAccessControl()));

        var open = new System.Security.AccessControl.DirectorySecurity();
        open.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        new DirectoryInfo(InWwwRoot).SetAccessControl(open); // so that it can be deleted

        static IEnumerable<string> Of(System.Security.AccessControl.FileSystemSecurity rules) =>
            rules.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().Select(r => r.IdentityReference.Value).Distinct().Order();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAppFromBefore_RunsOn_AndMovesWithItsNextDeploy(bool wasInWwwroot)
    {
        // As earlier versions of Maswadda left it: a folder for each version, in its own folder or in one of the website.
        await DeployAsync(1);
        string list = Directory.GetFiles(_b.Places.List, "project-*.json").Single(), home = wasInWwwroot ? InWwwRoot : _b.OwnFolder(_id), old = Path.Combine(home, "v1");
        string aside = Path.Combine(_b.Root, "aside");
        Directory.Move(InWwwRoot, aside);
        Directory.CreateDirectory(home);
        Directory.Move(aside, old);
        JsonNode entry = JsonNode.Parse(await File.ReadAllTextAsync(list))!;
        entry.AsObject().Remove("Place");
        entry.AsObject().Remove("Homes");
        entry["Folders"]!["v1"] = "v1";
        if (wasInWwwroot)
        {
            entry["Homes"] = new JsonObject { ["v1"] = home };
        }

        await File.WriteAllTextAsync(list, entry.ToJsonString());
        _b.Iis.SetApplication(Default, "/shop", "P", old);
        _b.Restart();
        Assert.Equal(DeployState.Running, (await _b.Work.StatusAsync([_id], CancellationToken.None))[_id].State);
        Assert.Equal((old, new DeployFolderAnswer(InWwwRoot, From: old)), (Installed.Folder, Find(null)));

        await DeployAsync(2);
        Assert.Equal((InWwwRoot, Path.Combine(_b.OwnFolder(_id), "v1")), (Live, _b.FolderOf(_id, "v1")));
        Assert.Equal(["v1", "v2"], _b.VersionsOf(_id));
        Assert.False(Directory.Exists(Path.Combine(InWwwRoot, "v1")));
        await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None);
        Assert.Equal(InWwwRoot, Live);
    }

    [Fact]
    public async Task AWebsiteCannotGetAFolderAroundAnApp_WhereItWouldShowItsFiles()
    {
        await DeployAsync(1, Chosen);
        _b.Work.CreateSite("Files", new IisBinding("http", "*", 8090, ""), "Q");
        Assert.Contains("“Shop”", Assert.Throws<DeployException>(() => _b.Work.SetFolder("Files", "/", Path.GetDirectoryName(Chosen)!)).Message, StringComparison.Ordinal);
        Assert.Throws<DeployException>(() => _b.Work.SetFolder("Files", "/", Chosen));
        _b.Work.SetFolder("Files", "/", Directory.CreateDirectory(Path.Combine(_b.Root, "web")).FullName);
    }

    [Theory]
    [InlineData("wwwroot")]
    [InlineData("Maswadda")]
    [InlineData("logs")]
    [InlineData("CON")]
    public async Task ANameThatWindowsOrIisKeeps_GetsItsNumber(string name)
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Own", "/", 8080, "", "P"), _id, name: name));

        Assert.Equal(Path.Combine(_b.Root, $"{name}-{_id.ToString("N")[..12]}"), _b.LiveFolder("Own", "/"));
    }

    private Task<DeployStatus> DeployAsync(int day, string? folder = null) => _b.DeployAsync(_b.Request(_b.Net("App"), Shop, _id, $"v{day}", day) with { Folder = folder });

    private DeployFolderAnswer Find(string? folder, DeployTarget? target = null) => _b.Work.FindFolder(_id, "Shop", target ?? Shop, folder);

    /// <summary>A link that needs no administrator.</summary>
    private void Junction(string link, string to)
    {
        using var made = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, to]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
        _links.Add(link);
    }
}
