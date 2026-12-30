using System.Xml.Linq;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The rules of publishing to IIS, over an IIS in memory and real files in a temporary folder.</summary>
public sealed class IisDeployTests : IDisposable
{
    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData("Shop", "/", 8080)]
    [InlineData("Shop", "/shop/api", 8080)]
    [InlineData("Default Web Site", "/api", 0)]
    [InlineData("Default Web Site", "/shop/api", 0)]
    [InlineData("Default Web Site", "/", 0)]
    public async Task EveryPlace_GetsTheProject_AndRemovingItLeavesNothing(string site, string path, int port)
    {
        string before = _b.Iis.Picture();
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget(site, path, port, "", "ShopPool"));

        DeployStatus status = await _b.DeployAsync(request);

        Assert.Equal((DeployState.Running, "v1", null), (status.State, status.LiveVersion, status.Reason));
        Assert.Equal($"http://localhost{(port == 0 ? "" : ":8080")}{(path == "/" ? "/" : path + "/")}", status.Address!.ToString());
        string live = _b.LiveFolder(site, path);
        Assert.True(Names.IsIn(live, _b.Places.Installed));
        Assert.True(File.Exists(Path.Combine(live, "App.dll")));
        Assert.Equal([WindowsAccounts.PoolSid("ShopPool").Value], _b.Rights.Readers[live]);
        Assert.Equal([WindowsAccounts.PoolSid("ShopPool").Value], _b.Rights.Writers[Path.Combine(Path.GetDirectoryName(live)!, "logs")]);
        IisPicture picture = _b.Work.Read();
        Assert.True(picture.Sites.Single(s => s.Name == site).Applications.Single(a => a.Path == path).Ours);
        Assert.Equal(site == "Shop", picture.Sites.Single(s => s.Name == site).Ours);
        Assert.False(picture.Pools.Single(p => p.Name == "DefaultAppPool").Ours);
        Assert.True(picture.Pools.Single(p => p.Name == "ShopPool").Ours);

        _b.Work.Remove(request.ProjectId);

        Assert.Equal(before, _b.Iis.Picture());
        Assert.Empty(_b.Work.Installed());
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
        Assert.Equal(DeployState.NotDeployed, (await StatusAsync(request.ProjectId)).State);
    }

    [Fact]
    public async Task AGroup_SharesASiteAndAPool_AndEachGoesAlone()
    {
        DeployRequest api = _b.Request(_b.Net("Api"), new DeployTarget("Shop", "/shop/api", 8080, "shop.test", "ShopPool"), name: "Api");
        DeployRequest app = _b.Request(_b.Pages(), new DeployTarget("Shop", "/shop/app", 0, "", "ShopPool"), name: "App", kind: DeployKind.Static);
        await _b.DeployAsync(api);
        await _b.DeployAsync(app);

        Assert.Equal(["/", "/shop/api", "/shop/app"], _b.Iis.Sites[1].Applications.Select(a => a.Path));
        Assert.Contains("href=\"/shop/app/\"", File.ReadAllText(Path.Combine(_b.LiveFolder("Shop", "/shop/app"), "index.html")), StringComparison.Ordinal);
        Assert.Contains("href=\"/\"", File.ReadAllText(Path.Combine(app.From, "index.html")), StringComparison.Ordinal);

        _b.Work.Remove(api.ProjectId);
        Assert.Equal(["/", "/shop/app"], _b.Iis.Sites[1].Applications.Select(a => a.Path));
        Assert.Contains(_b.Iis.Pools, p => p.Name == "ShopPool");
        _b.Work.Remove(app.ProjectId);
        Assert.Equal(["Default Web Site"], _b.Iis.Sites.Select(s => s.Name));
        Assert.Equal(["DefaultAppPool"], _b.Iis.Pools.Select(p => p.Name));
    }

    [Fact]
    public async Task SeveralNetAppsInOnePool_EachHaveAProcess()
    {
        foreach (string path in (string[])["/one", "/two", "/three"])
        {
            await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Default Web Site", path, 0, "", path == "/three" ? "Q" : "P")));
            Assert.Equal("outofprocess", WebConfig.HostingModelOf(_b.LiveFolder("Default Web Site", path)));
        }

        await _b.Work.SetPoolOfAsync("Default Web Site", "/three", "P", CancellationToken.None);
        Assert.Equal("P", _b.Work.Installed().Single(p => p.Target.Path == "/three").Target.Pool);
        Assert.Contains(WindowsAccounts.PoolSid("P").Value, _b.Rights.Readers[_b.LiveFolder("Default Web Site", "/three")]);
        Assert.Equal(["Default Web Site/one", "Default Web Site/three", "Default Web Site/two"], _b.Work.Read().Pools.Single(p => p.Name == "P").Uses.Order(StringComparer.Ordinal));

        // Somebody else's app that needs IIS' own process does not go to them either.
        _b.Iis.SetApplication("Default Web Site", "/theirs", "DefaultAppPool", _b.Net("Theirs"));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetPoolOfAsync("Default Web Site", "/theirs", "P", CancellationToken.None));
    }

    [Fact]
    public async Task ANetAppOfSomebodyElse_IsNeverChanged()
    {
        string theirs = _b.Net("Theirs");
        _b.Iis.SetApplication("Default Web Site", "/theirs", "DefaultAppPool", theirs);
        string before = _b.Iis.Picture();
        DeployException ex = await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("Mine"), new DeployTarget("Default Web Site", "/mine", 0, "", "DefaultAppPool"))));
        Assert.Contains("/theirs", ex.Message, StringComparison.Ordinal);
        Assert.Equal((before, "inprocess"), (_b.Iis.Picture(), WebConfig.HostingModelOf(theirs)));
    }

    [Theory]
    [InlineData("CreatePool")]
    [InlineData("SetApplication")]
    [InlineData("RecyclePool")]
    [InlineData("StartSite")]
    public async Task AFailureAtAnyStep_LeavesTheVersionBefore(string step)
    {
        Guid id = Guid.NewGuid();
        var target = new DeployTarget("Shop", "/api", 8080, "", "One");
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id));
        await _b.DeployAsync(_b.Request(_b.Net("Other"), target with { Path = "/other" }));
        string before = _b.Iis.Picture(), files = Files();
        string installed = string.Join('\n', _b.Work.Installed().Select(p => $"{p.Name} {p.LiveVersion} {p.Target}"));

        _b.Iis.FailAt = step;
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("App"), target with { Pool = "Two" }, id, "v2", 2)));

        Assert.Equal((before, files), (_b.Iis.Picture(), Files()));
        Assert.Equal(installed, string.Join('\n', _b.Work.Installed().Select(p => $"{p.Name} {p.LiveVersion} {p.Target}")));
        Assert.DoesNotContain(_b.Work.Read().Pools, p => p.Name == "Two");
        Assert.Equal("v1", (await StatusAsync(id)).LiveVersion);
    }

    [Theory]
    [InlineData("CreatePool")]
    [InlineData("CreateSite")]
    [InlineData("SetApplication")]
    [InlineData("StartSite")]
    public async Task AFailureOfTheFirstDeploy_LeavesNothing(string step)
    {
        string before = _b.Iis.Picture();
        _b.Iis.FailAt = step;
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/a", 8080, "", "P"))));
        Assert.Equal(before, _b.Iis.Picture());
        Assert.Empty(Files());
        Assert.Empty(_b.Work.Installed());
        Assert.DoesNotContain(_b.Work.Read().Sites, s => s.Ours);
    }

    [Fact]
    public async Task Versions_TheLiveAndTwoBefore_StayByDate()
    {
        Guid id = Guid.NewGuid();
        var target = new DeployTarget("Shop", "/", 8080, "", "P");
        for (int i = 1; i <= 5; i++)
        {
            await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, $"v{i}", i));
        }

        Assert.Equal(["v5", "v4", "v3"], Versions(id));
        Assert.Equal(3, Directory.EnumerateDirectories(Path.GetDirectoryName(_b.LiveFolder("Shop", "/"))!, "v*").Count());

        DeployStatus back = await _b.Work.SwitchAsync(id, "v3", CancellationToken.None);
        Assert.Equal(("v3", DeployState.Running), (back.LiveVersion, back.State));
        Assert.EndsWith("v3", _b.LiveFolder("Shop", "/"), StringComparison.Ordinal);

        Assert.Throws<DeployException>(() => _b.Work.DeleteVersion(id, "v3"));
        Assert.Throws<DeployException>(() => _b.Work.DeleteVersion(id, "v5"));
        _b.Work.DeleteVersion(id, "v4");
        Assert.Equal(["v5", "v3"], Versions(id));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SwitchAsync(id, "v4", CancellationToken.None));

        // The live one is old, and stays all the same.
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v6", 6));
        await _b.Work.SwitchAsync(id, "v3", CancellationToken.None);
        Assert.Equal(["v6", "v5", "v3"], Versions(id));

        // The same version again never goes over the one that runs.
        string running = _b.LiveFolder("Shop", "/");
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v3", 3));
        Assert.NotEqual(running, _b.LiveFolder("Shop", "/"));
        Assert.False(Directory.Exists(running));
        Assert.Equal("v3", (await StatusAsync(id)).LiveVersion);
    }

    [Fact]
    public async Task WhatARemovedAppStillHeld_GoesWithTheNextDeploy()
    {
        DeployRequest first = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/a", 8080, "", "P"));
        await _b.DeployAsync(first);
        string left = Directory.CreateDirectory(Path.Combine(_b.Places.Installed, "Old-123456789012", "v1")).FullName;
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/b", 0, "", "P")));
        Assert.False(Directory.Exists(left));
        Assert.Equal(DeployState.Running, (await StatusAsync(first.ProjectId)).State);
        Assert.True(Directory.Exists(_b.LiveFolder("Shop", "/a")) && Directory.Exists(_b.LiveFolder("Shop", "/")));
    }

    [Fact]
    public async Task AFailedSwitch_KeepsTheLiveVersion()
    {
        Guid id = Guid.NewGuid();
        var target = new DeployTarget("Shop", "/", 8080, "", "P");
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id));
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v2", 2));
        _b.Iis.FailAt = "RecyclePool";
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SwitchAsync(id, "v1", CancellationToken.None));
        Assert.Equal("v2", (await StatusAsync(id)).LiveVersion);
        Assert.Equal("v2", _b.Work.Installed().Single().LiveVersion);
    }

    [Fact]
    public async Task MovingAProject_TakesItFromItsOldPlace()
    {
        Guid id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"), id));
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Default Web Site", "/app", 0, "", "Q"), id, "v2", 2));
        Assert.Equal(["Default Web Site"], _b.Iis.Sites.Select(s => s.Name));
        Assert.Equal(["DefaultAppPool", "Q"], _b.Iis.Pools.Select(p => p.Name));

        // The one from before was made for another address.
        Assert.Equal(["v2"], Versions(id));
        Assert.Equal([WindowsAccounts.PoolSid("Q").Value], _b.Rights.Readers[_b.LiveFolder("Default Web Site", "/app")]);
    }

    [Fact]
    public async Task WhatIsInTheWay_IsSaidBeforeAnythingChanges()
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/api", 8080, "", "P"), name: "First"));
        string before = _b.Iis.Picture(), files = Files();
        _b.TakenPorts.Add(9000);
        await Refused(new DeployTarget("Shop", "/API", 0, "", "P"), "First");
        await Refused(new DeployTarget("New", "/", 8080, "", "P"), "Shop");
        await Refused(new DeployTarget("New", "/", 9000, "", "P"), "another program");
        await Refused(new DeployTarget("New", "/", 0, "", "P"), "port");
        await Refused(new DeployTarget("New", "/", 8081, "bad name", "P"), "host name");
        _b.Iis.HasAspNetCore = false;
        await Refused(new DeployTarget("New", "/", 8081, "", "P"), "Hosting Bundle");
        Assert.Equal((before, files), (_b.Iis.Picture(), Files()));

        async Task Refused(DeployTarget target, string says) =>
            Assert.Contains(says, (await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("X"), target)))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/../../b")]
    [InlineData("v1\\..\\..")]
    [InlineData("CON")]
    [InlineData("v1:stream")]
    [InlineData("v1\r\nx")]
    [InlineData("")]
    [InlineData("v1.")]
    public async Task AVersionThatTriesToEscape_IsRefused(string version)
    {
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"), version: version)));
        Assert.Empty(_b.Work.Installed());
    }

    [Fact]
    public async Task AProjectsName_CannotEscape_AndTheSourceMayHoldNoLinks()
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"), name: "..\\..\\Windows\r\n\"<x>"));
        Assert.Equal(_b.Places.Installed, Path.GetDirectoryName(Path.GetDirectoryName(_b.LiveFolder("Shop", "/"))));

        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(Path.Combine(_b.Root, "gone"), new DeployTarget("Shop", "/b", 0, "", "P"))));
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(Directory.CreateDirectory(Path.Combine(_b.Root, "empty")).FullName, new DeployTarget("Shop", "/b", 0, "", "P"))));
        string deep = _b.Net("Deep");
        string inner = Directory.CreateDirectory(Path.Combine(deep, new string('a', 100), new string('b', 100))).FullName;
        File.WriteAllText(Path.Combine(inner, new string('c', 60)), "x");
        Assert.Contains("too long", (await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(deep, new DeployTarget("Shop", "/b", 0, "", "P"))))).Message, StringComparison.Ordinal);
        Assert.Single(_b.Work.Installed());
    }

    [Fact]
    public async Task ACancel_LeavesNothing()
    {
        string before = _b.Iis.Picture();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _b.Work.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P")), s =>
        {
            if (s.StartsWith("Copying", StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        }, cancel.Token));
        Assert.Equal(before, _b.Iis.Picture());
        Assert.Empty(Files());
    }

    [Fact]
    public async Task AfterARestart_TheStateComesFromIis()
    {
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/api", 8080, "", "P"));
        await _b.DeployAsync(request);
        _b.Restart();
        _b.Work.Open();
        Assert.Equal(DeployState.Running, (await StatusAsync(request.ProjectId)).State);

        _b.Iis.StopPool("P");
        Assert.Equal(DeployState.Stopped, (await StatusAsync(request.ProjectId)).State);
        _b.Iis.StartPool("P");
        _b.Iis.StopSite("Shop");
        Assert.Equal(DeployState.Stopped, (await StatusAsync(request.ProjectId)).State);
        _b.Iis.StartSite("Shop");
        _b.Iis.SetApplication("Shop", "/api", "P", _b.Root);
        Assert.Equal(DeployState.Missing, (await StatusAsync(request.ProjectId)).State);
        _b.Iis.RemoveApplication("Shop", "/api");
        Assert.Equal(DeployState.Missing, (await StatusAsync(request.ProjectId)).State);
        _b.Iis.DeleteSite("Shop");
        Assert.Equal(DeployState.Missing, (await StatusAsync(request.ProjectId)).State);

        // Deploying again puts it back.
        Assert.Equal(DeployState.Running, (await _b.DeployAsync(request)).State);
    }

    [Fact]
    public async Task AListThatSomebodyElseMade_IsNotBelieved()
    {
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"));
        await _b.DeployAsync(request);
        _b.Rights.IsTrusted = f => !f.EndsWith("Deploy", StringComparison.Ordinal);
        _b.Restart();
        _b.Work.Open();
        Assert.Empty(_b.Work.Installed());
        Assert.Throws<DeployException>(() => _b.Work.Remove(request.ProjectId));
    }

    [Theory]
    [InlineData("500.30", DeployKind.AspNetCore, "The log says why")]
    [InlineData("500.31", DeployKind.AspNetCore, "version of .NET")]
    [InlineData("500.35", DeployKind.AspNetCore, "pool of its own")]
    [InlineData("500.19", DeployKind.AspNetCore, "Hosting Bundle")]
    [InlineData("500.19", DeployKind.Static, "URL Rewrite")]
    [InlineData("503", DeployKind.AspNetCore, "503")]
    public async Task AnErrorOfTheModule_IsSaidInWords(string failure, DeployKind kind, string says)
    {
        _b.Probe.Answer = new ProbeAnswer(500, failure, "0x8007000d");
        DeployStatus status = await _b.DeployAsync(_b.Request(kind == DeployKind.Static ? _b.Pages() : _b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"), kind: kind));
        Assert.Equal(DeployState.FailedToStart, status.State);
        Assert.Contains(says, status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItsOwnWebConfig_IsKept_AndRefusedWithoutUrlRewrite()
    {
        const string Angular = """
            <configuration><system.webServer><rewrite><rules><rule name="Angular Routes" stopProcessing="true"><match url=".*" /><action type="Rewrite" url="/index.html" /></rule></rules></rewrite></system.webServer></configuration>
            """;
        Guid id = Guid.NewGuid();
        var target = new DeployTarget("Shop", "/shop/app", 8080, "", "P");
        await _b.DeployAsync(_b.Request(_b.Pages(), target, id, kind: DeployKind.Static));
        string before = _b.Iis.Picture(), files = Files();
        string pages = _b.Pages();
        File.WriteAllText(Path.Combine(pages, "web.config"), Angular);
        DeployRequest second = _b.Request(pages, target, id, "v2", 2, kind: DeployKind.Static);

        string refused = (await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(second))).Message;
        Assert.StartsWith("Its web.config needs Microsoft's URL Rewrite module, which is not installed on this server", refused, StringComparison.Ordinal);
        Assert.Contains("https://www.iis.net/downloads/microsoft/url-rewrite", refused, StringComparison.Ordinal);
        Assert.Equal((before, files, "v1"), (_b.Iis.Picture(), Files(), (await StatusAsync(id)).LiveVersion));

        _b.Iis.HasRewrite = true;
        List<string> steps = [];
        await _b.DeployAsync(second, steps);
        Assert.Contains(steps, s => s.StartsWith("Warning", StringComparison.Ordinal) && s.Contains("Angular Routes", StringComparison.Ordinal) && s.Contains("/index.html", StringComparison.Ordinal));
        Assert.Equal(Angular, File.ReadAllText(Path.Combine(_b.LiveFolder("Shop", "/shop/app"), "web.config")));

        steps.Clear();
        await _b.DeployAsync(second with { ProjectId = Guid.NewGuid(), Target = new DeployTarget("Own", "/", 8081, "", "P") }, steps);
        Assert.DoesNotContain(steps, s => s.StartsWith("Warning", StringComparison.Ordinal));

        foreach (string bad in (string[])["<configuration>", "<html />", "<!DOCTYPE x [<!ENTITY a 'b'>]><configuration>&a;</configuration>"])
        {
            File.WriteAllText(Path.Combine(pages, "web.config"), bad);
            Assert.Contains("web.config", (await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(second with { Version = second.Version with { Id = "v3" } }))).Message, StringComparison.Ordinal);
        }

        Assert.Equal("v2", (await StatusAsync(id)).LiveVersion);
    }

    [Fact]
    public async Task AFileTypeThatTheServerHas_IsNamed()
    {
        _b.Probe.Answer = new ProbeAnswer(500, "500.19", "0x800700b7 Cannot add duplicate collection entry of type &#39;mimeMap&#39; with unique key attribute &#39;fileExtension&#39; set to &#39;.woff2&#39;");
        DeployStatus status = await _b.DeployAsync(_b.Request(_b.Pages(), new DeployTarget("Shop", "/", 8080, "", "P"), kind: DeployKind.Static));
        Assert.Equal(DeployState.FailedToStart, status.State);
        Assert.Contains("file type .woff2", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PagesBuiltForTheRootOfAWebsite_AreNotCalledRunningUnderAPath()
    {
        const string Page = "<html><head><script type=\"module\" src=\"/assets/a.js\"></script></head></html>";
        DeployRequest request = _b.Request(_b.Pages(Page), new DeployTarget("Shop", "/shop/app", 8080, "", "P"), kind: DeployKind.Static);
        DeployStatus status = await _b.DeployAsync(request);
        Assert.Equal((DeployState.FailedToStart, "v1"), (status.State, status.LiveVersion));
        Assert.Contains("/assets/a.js", status.Reason, StringComparison.Ordinal);
        Assert.Contains("/shop/app", status.Reason, StringComparison.Ordinal);
        Assert.Equal(Page, File.ReadAllText(Path.Combine(_b.LiveFolder("Shop", "/shop/app"), "index.html")));
        _b.Restart();
        Assert.Equal(status, await StatusAsync(request.ProjectId));

        // With a website of its own the same files are right.
        Assert.Equal(DeployState.Running, (await _b.DeployAsync(request with { Target = new DeployTarget("Own", "/", 8081, "", "P") })).State);
    }

    [Fact]
    public async Task APoolThatIisStopped_IsAFailure_AndOneThatTheUserStoppedIsNot()
    {
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"));
        await _b.DeployAsync(request);
        _b.Iis.StopPool("P");
        _b.Events.All.Add(new WindowsEvent(DateTimeOffset.UtcNow.AddMinutes(1), "Microsoft-Windows-WAS", 5002, true, 1, "Application pool 'P' is being automatically disabled."));
        DeployStatus crashed = await StatusAsync(request.ProjectId);
        Assert.Equal(DeployState.FailedToStart, crashed.State);
        Assert.Contains("crashed", crashed.Reason, StringComparison.Ordinal);
        _b.Events.All[0] = _b.Events.All[0] with { Id = 5057 };
        Assert.Contains("account", (await StatusAsync(request.ProjectId)).Reason, StringComparison.Ordinal);

        // Older than the last start or stop from a card, so it says nothing any more.
        _b.Events.All[0] = _b.Events.All[0] with { At = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await _b.Work.ChangePoolAsync("P", PoolAction.Stop, CancellationToken.None);
        Assert.Equal(DeployState.Stopped, (await StatusAsync(request.ProjectId)).State);
    }

    [Fact]
    public async Task Pools_AreMadeChecked_AndDeletedOnlyWhenFree()
    {
        _b.Work.CreatePool("Team", new IisAccount(IisIdentity.ServiceAccount, @" CORP\svc ", "secret"));
        Assert.Equal(@"CORP\svc", _b.Accounts.Checked.Single().UserName);
        IisPool made = _b.Work.Read().Pools.Single(p => p.Name == "Team");
        Assert.Equal((IisIdentity.ServiceAccount, @"CORP\svc", true), (made.Identity, made.UserName, made.Ours));
        Assert.Throws<DeployException>(() => _b.Work.CreatePool("team", new IisAccount(IisIdentity.ApplicationPool)));

        _b.Accounts.Refusal = "The account or its password is wrong.";
        DeployException wrong = Assert.Throws<DeployException>(() => _b.Work.CreatePool("Bad", new IisAccount(IisIdentity.ServiceAccount, @"CORP\svc", "hunter2")));
        Assert.DoesNotContain("hunter2", wrong.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_b.Iis.Pools, p => p.Name == "Bad");
        Assert.DoesNotContain(Directory.EnumerateFiles(_b.Root, "*", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("secret", StringComparison.Ordinal));

        await Assert.ThrowsAsync<DeployException>(() => _b.Work.ChangePoolAsync("DefaultAppPool", PoolAction.Delete, CancellationToken.None));
        await _b.Work.ChangePoolAsync("Team", PoolAction.Delete, CancellationToken.None);
        Assert.DoesNotContain(_b.Iis.Pools, p => p.Name == "Team");
    }

    [Fact]
    public async Task ANewAccount_MayReadBeforeIisUsesIt()
    {
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/api", 8080, "", "P"));
        await _b.DeployAsync(request);
        await _b.Work.SetPoolAccountAsync("P", new IisAccount(IisIdentity.ServiceAccount, @".\svc", "x"), CancellationToken.None);
        Assert.Contains(FakeAccounts.ServiceSid, _b.Rights.Readers[_b.LiveFolder("Shop", "/api")]);
        Assert.Contains(FakeAccounts.ServiceSid, _b.Rights.Readers[_b.LiveFolder("Shop", "/")]);
        Assert.True(_b.Iis.Calls.LastIndexOf("SetAccount") < _b.Iis.Calls.LastIndexOf("RecyclePool"));
    }

    [Fact]
    public async Task APoolThatTheUserMade_StaysWithoutProjects()
    {
        _b.Work.CreatePool("Mine", new IisAccount(IisIdentity.NetworkService));
        _b.Work.CreateSite("Empty", new IisBinding("http", "*", 8090, ""), "Mine");
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Empty", "/", 0, "", "Mine"));
        await _b.DeployAsync(request);
        Assert.Equal(["S-1-5-20"], _b.Rights.Readers[_b.LiveFolder("Empty", "/")]);
        _b.Work.Remove(request.ProjectId);
        Assert.Contains(_b.Iis.Pools, p => p.Name == "Mine");
        Assert.True(Directory.Exists(_b.LiveFolder("Empty", "/")));
        _b.Work.ChangeSite("Empty", SiteAction.Delete);
        Assert.Equal(["Default Web Site"], _b.Iis.Sites.Select(s => s.Name));
    }

    [Fact]
    public async Task Sites_ChangeTheirAddressesAndFolders()
    {
        _b.Work.CreateSite("Shop", new IisBinding("http", "", 8080, "Shop.Test"), "New pool");
        Assert.Equal(new IisBinding("http", "*", 8080, "shop.test"), _b.Iis.Sites[1].Bindings.Single());
        Assert.Throws<DeployException>(() => _b.Work.SetSiteBindings("Shop", [new("http", "*", 80, "")]));
        Assert.Throws<DeployException>(() => _b.Work.SetSiteBindings("Shop", []));
        Assert.Throws<DeployException>(() => _b.Work.SetSiteBindings("Shop", [new("https", "*", 443, "")]));
        _b.Work.SetSiteBindings("Shop", [new("http", "*", 8080, "shop.test"), new("http", "127.0.0.1", 8081, "")]);
        Assert.Equal(2, _b.Iis.Sites[1].Bindings.Count);

        string folder = Directory.CreateDirectory(Path.Combine(_b.Root, "web")).FullName;
        _b.Work.SetFolder("Shop", "/", folder);
        Assert.Equal(folder, _b.LiveFolder("Shop", "/"));
        Assert.Throws<DeployException>(() => _b.Work.SetFolder("Shop", "/", folder + @"\..\Maswadda"));
        Assert.Throws<DeployException>(() => _b.Work.SetFolder("Shop", "/", _b.Places.Installed));
        Assert.Throws<DeployException>(() => _b.Work.SetFolder("Shop", "/", Path.Combine(_b.Root, "none")));
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Shop", "/api", 0, "", "P")));
        Assert.Throws<DeployException>(() => _b.Work.SetFolder("Shop", "/api", folder));
    }

    [Fact]
    public async Task TheLog_HoldsOnlyWhatIsOfTheProject_NewestLast()
    {
        _b.Probe.Output = string.Empty;
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/api", 8080, "", "P"));
        await _b.DeployAsync(request);
        string project = Path.GetDirectoryName(_b.LiveFolder("Shop", "/api"))!;
        string file = Path.Combine(project, "logs", "stdout_20261230131104_4711.log");
        await File.WriteAllTextAsync(file, "info: Start\n      Listening\r\nfail: Broken\n      Because\n\u001b[32mgreen\u001b[0m\n");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Add(-60, ".NET Runtime", 1026, 0, "Application: other.exe, unknown");
        Add(-50, "Microsoft-Windows-WAS", 5002, 7, "Application pool 'P2' is being automatically disabled");
        Add(-40, "IIS AspNetCore Module V2", 1000, 0, $"Application 'MACHINE/WEBROOT/APPHOST/SHOP/API' with physical root '{project}\\v1\\' failed");
        Add(-30, "IIS AspNetCore Module V2", 1000, 0, "Application 'MACHINE/WEBROOT/APPHOST/SHOP/API2' failed");
        Add(20, "Application Error", 1000, 0, "Faulting application name: w3wp.exe\nFaulting process id: 0x1267");
        Add(30, "Microsoft-Windows-WAS", 5011, 7, "A process serving application pool 'P' failed. The process id was '99'.");
        Add(31, ".NET Runtime", 1026, 99, "The process was ended");
        Add(32, "IIS AspNetCore Module V2", 1001, 5, "Application '/LM/W3SVC/2/ROOT/api' started process '4136' successfully");
        Add(33, "IIS AspNetCore Module V2", 1001, 6, "Application '/LM/W3SVC/3/ROOT/api' started process '4137' successfully");
        Add(900, ".NET Runtime", 1026, 4136, "Application: dotnet.exe ended");
        Add(901, ".NET Runtime", 1026, 4137, "Application: dotnet.exe ended, another");

        IReadOnlyList<DeployLogLine> log = _b.Work.Log(request.ProjectId, 100);

        Assert.Equal([1000, 0, 0, 0, 0, 0, 1000, 5011, 1026, 1001, 1026], log.Select(l => l.Source == DeployLogSource.Project ? 0 : _b.Events.All.Single(e => e.Text == l.Text).Id));
        Assert.Equal([false, false, true, true, false], log.Where(l => l.Source == DeployLogSource.Project).Select(l => l.IsError));
        Assert.Contains(log, l => l.Text == "green");
        Assert.Equal(log.TakeLast(2), _b.Work.Log(request.ProjectId, 2));

        void Add(int seconds, string source, int id, int process, string text) => _b.Events.All.Add(new WindowsEvent(now.AddSeconds(seconds), source, id, true, process, text));
    }

    private async Task<DeployStatus> StatusAsync(Guid id) => (await _b.Work.StatusAsync([id], CancellationToken.None))[id];

    private string[] Versions(Guid id) => [.. _b.Work.Installed().Single(p => p.ProjectId == id).Versions.Select(v => v.Id)];

    private string Files() => Directory.Exists(_b.Places.Installed)
        ? string.Join('\n', Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) : string.Empty;
}
