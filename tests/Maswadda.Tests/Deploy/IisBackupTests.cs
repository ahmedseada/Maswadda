using System.Text.Json.Nodes;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>What IIS has at a place before a deploy is the one backup of the project, over an IIS in memory and real files in a temporary folder.</summary>
public sealed class IisBackupTests : IDisposable
{
    private static readonly DeployTarget Target = new("Shop", "/", 8080, "", "P");

    private readonly IisWorkbench _b = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly List<string> _links = [];

    private InstalledProject Installed => _b.Work.Installed().Single(p => p.ProjectId == _id);

    /// <summary>What was there before is copied here, and an earlier Maswadda had all versions here.</summary>
    private string Own => _b.OwnFolder(_id);

    private string Home => Path.Combine(_b.Root, "Shop");

    private string[] Folders => [.. Directory.EnumerateDirectories(Own).Concat(Directory.Exists(Home) ? Directory.EnumerateDirectories(Home) : []).Select(f => Path.GetFileName(f)!).Where(n => n != "logs").Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        _links.ForEach(Directory.Delete);
        _b.Dispose();
    }

    [Fact]
    public async Task TheVersionThatRan_IsTheOnlyBackup_WithWhatWasChangedInIt()
    {
        for (int i = 1; i <= 4; i++)
        {
            await DeployAsync(i);
            await File.WriteAllTextAsync(Path.Combine(_b.LiveFolder("Shop", "/"), "changed.txt"), $"{i}");
        }

        Assert.Equal(("v4", "v3", null), (Installed.LiveVersion, Installed.Backup, Installed.WasThere));
        Assert.Equal(["v4", "v3"], Installed.Versions.Select(v => v.Id));
        Assert.Equal(["v3", "v4"], Folders);
        Assert.Equal("3", await File.ReadAllTextAsync(Path.Combine(Home, "v3", "changed.txt")));
    }

    [Fact]
    public async Task WhoAsksForTheLiveFolder_MayReadIt_AndNothingElse()
    {
        await DeployAsync(1);
        await DeployAsync(2);
        string live = _b.LiveFolder("Shop", "/"), me = _b.Caller.User.Value;
        Assert.Equal(live, _b.Work.LetSee("Shop", "/"));
        Assert.DoesNotContain(me, _b.Rights.Readers[live]); // it could read it already

        _b.Caller.MayRead = () => _b.Rights.Readers[live].Contains(me);
        string[] before = _b.Rights.Readers[live];
        Assert.Equal(live, _b.Work.LetSee("Shop", "/"));
        Assert.Equal([.. before, me], _b.Rights.Readers[live]);
        _b.Work.LetSee("Shop", "/");
        Assert.Equal([.. before, me], _b.Rights.Readers[live]); // once
        Assert.Equal([live], _b.Rights.Readers.Where(r => r.Value.Contains(me)).Select(r => r.Key)); // not the backup, and not the others

        // The next version is closed again until the user asks.
        await DeployAsync(3);
        Assert.DoesNotContain(me, _b.Rights.Readers[_b.LiveFolder("Shop", "/")]);
        Assert.Throws<DeployException>(() => _b.Work.LetSee("Shop", "/other"));
    }

    [Fact]
    public async Task TheSameVersionAgain_GetsACleanFolder_AndLeavesTheBackup()
    {
        await DeployAsync(1);
        for (int i = 0; i < 3; i++)
        {
            string ran = _b.LiveFolder("Shop", "/");
            await File.WriteAllTextAsync(Path.Combine(ran, "changed.txt"), "x");
            await DeployAsync(1);
            Assert.NotEqual(ran, _b.LiveFolder("Shop", "/"));
            Assert.False(Directory.Exists(ran));
            Assert.False(File.Exists(Path.Combine(_b.LiveFolder("Shop", "/"), "changed.txt")));
            Assert.Equal(("v1", null, 1), (Installed.LiveVersion, Installed.Backup, Folders.Length));
        }

        await DeployAsync(2);
        List<string> steps = [];
        await DeployAsync(2, steps);
        Assert.Contains("Deleting the files that ran before", steps);
        Assert.Equal(("v2", "v1", 2), (Installed.LiveVersion, Installed.Backup, Folders.Length));
        Assert.Equal((DeployState.Running, "v1"), (await RestoreAsync()) is var back ? (back.State, back.LiveVersion) : default);

        // The one that goes live again is the backup now: what ran takes its place.
        await DeployAsync(2);
        Assert.Equal(("v2", "v1", 2), (Installed.LiveVersion, Installed.Backup, Folders.Length));
    }

    [Theory]
    [InlineData("SetApplication")]
    [InlineData("RecyclePool")]
    [InlineData("StartSite")]
    [InlineData("does not start")]
    public async Task TheSameVersionAgain_ThatFails_LeavesWhatRuns(string how)
    {
        await DeployAsync(1);
        await DeployAsync(2);
        string ran = _b.LiveFolder("Shop", "/"), before = _b.Iis.Picture();
        await File.WriteAllTextAsync(Path.Combine(ran, "changed.txt"), "x");
        if (how == "does not start")
        {
            _b.Probe.AnswerOf = folder => folder == ran ? null : new ProbeAnswer(500, "500.30");
        }
        else
        {
            _b.Iis.FailAt = how;
        }

        DeployException ex = await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("App"), Target with { Pool = "Q" }, _id, "v2", 2)));
        if (how == "does not start")
        {
            Assert.StartsWith("The new files did not start, so the ones from before run again.", ex.Message, StringComparison.Ordinal);
        }

        Assert.Equal((ran, before), (_b.LiveFolder("Shop", "/"), _b.Iis.Picture()));
        Assert.True(File.Exists(Path.Combine(ran, "changed.txt")));
        Assert.Equal(("v2", "v1", "P", 2), (Installed.LiveVersion, Installed.Backup, Installed.Target.Pool, Folders.Length));
        Assert.Contains(WindowsAccounts.PoolSid("P").Value, _b.Rights.Readers[ran]);
        Assert.Equal(DeployState.Running, (await StatusAsync()).State);
    }

    [Fact]
    public async Task WhatWasChangedInTheLiveVersion_IsKnown_ButNotWhatTheHelperWrites()
    {
        await DeployAsync(1);
        Assert.Equal((true, 0), Known(_b.Work.Changed(_id, CancellationToken.None)));
        await _b.Work.SetVariablesAsync(_id, [new VariableChange("COLOR", "blue", false, DateTimeOffset.UtcNow)], CancellationToken.None);
        Assert.Equal((true, 0), Known(_b.Work.Changed(_id, CancellationToken.None)));

        // One is changed, one is new, and one comes with an old date.
        string live = _b.LiveFolder("Shop", "/");
        await Task.Delay(50);
        await File.WriteAllTextAsync(Path.Combine(live, "App.dll"), "patched");
        Directory.CreateDirectory(Path.Combine(live, "files"));
        await File.WriteAllTextAsync(Path.Combine(live, "files", "old.txt"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(live, "files", "old.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await File.AppendAllTextAsync(Path.Combine(live, "web.config"), " ");
        ChangedFiles changed = _b.Work.Changed(_id, CancellationToken.None);
        Assert.Equal((true, 3), Known(changed));
        Assert.Equal(["App.dll", @"files\old.txt", "web.config"], changed.Some.Order(StringComparer.OrdinalIgnoreCase));

        await DeployAsync(2);
        Assert.Equal((true, 0), Known(_b.Work.Changed(_id, CancellationToken.None)));
        await RestoreAsync();
        Assert.Equal((true, 3), Known(_b.Work.Changed(_id, CancellationToken.None))); // the backup is as it was left

        static (bool, int) Known(ChangedFiles changed) => (changed.IsKnown, changed.Count);
    }

    [Fact]
    public async Task Restore_Swaps_AndSwapsAgain()
    {
        await DeployAsync(1);
        await DeployAsync(2);

        Assert.Equal((DeployState.Running, "v1"), (await RestoreAsync()) is var once ? (once.State, once.LiveVersion) : default);
        Assert.Equal(("v1", "v2"), (Installed.LiveVersion, Installed.Backup));
        Assert.EndsWith("v1", _b.LiveFolder("Shop", "/"), StringComparison.Ordinal);
        _b.Restart();
        await RestoreAsync();
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1", "v2"], Folders);

        // What runs is the backup of the next deploy, also when it is the older one.
        await RestoreAsync();
        await DeployAsync(3);
        Assert.Equal(("v3", "v1"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1", "v3"], Folders);
    }

    [Fact]
    public async Task ABrokenVersion_NeverPushesOutTheOneThatWorked()
    {
        await DeployAsync(1);
        _b.Probe.Answer = new ProbeAnswer(500, "500.30");
        Assert.Equal(DeployState.FailedToStart, (await DeployAsync(2)).State);
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));

        List<string> steps = [];
        Assert.Equal(DeployState.FailedToStart, (await DeployAsync(3, steps)).State);
        Assert.Equal(("v3", "v1"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1", "v3"], Folders);
        Assert.Contains("It does not, so the last working version from before stays the backup", steps);

        // Both do not work now, so neither is thrown away.
        await RestoreAsync();
        Assert.Equal(("v1", "v3"), (Installed.LiveVersion, Installed.Backup));
        await RestoreAsync();

        // The broken one goes when the restored one works.
        _b.Probe.Answer = new ProbeAnswer(200);
        _b.Probe.AnswerOf = folder => folder.EndsWith("v3", StringComparison.Ordinal) ? new ProbeAnswer(500, "500.30") : null;
        Assert.Equal(DeployState.Running, (await RestoreAsync()).State);
        Assert.Equal(("v1", null), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1"], Folders);
    }

    [Fact]
    public async Task ABrokenVersion_IsTheBackup_WhenThereIsNoOther_AndAStoppedOneCountsAsWorking()
    {
        _b.Probe.Answer = new ProbeAnswer(500, "500.30");
        await DeployAsync(1);
        await DeployAsync(2);
        Assert.Equal("v1", Installed.Backup);

        _b.Probe.Answer = new ProbeAnswer(200);
        await DeployAsync(3);
        _b.Iis.StopPool("P");
        await DeployAsync(4);
        Assert.Equal("v3", Installed.Backup);
    }

    [Theory]
    [InlineData("SetApplication")]
    [InlineData("RecyclePool")]
    [InlineData("StartSite")]
    public async Task ADeployThatFails_KeepsTheBackupFromBefore(string step)
    {
        await DeployAsync(1);
        await DeployAsync(2);
        _b.Iis.FailAt = step;
        await Assert.ThrowsAsync<DeployException>(() => DeployAsync(3));
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1", "v2"], Folders);

        _b.Iis.FailAt = "RecyclePool";
        await Assert.ThrowsAsync<DeployException>(() => RestoreAsync());
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal("v2", (await StatusAsync()).LiveVersion);
    }

    [Fact]
    public async Task TheBackup_CanBeDeleted_AndTheLiveOneNever()
    {
        await DeployAsync(1);
        await DeployAsync(2);
        Assert.Throws<DeployException>(() => _b.Work.DeleteVersion(_id, "v2"));
        _b.Work.DeleteVersion(_id, "v1");
        Assert.Equal(("v2", null), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v2"], Folders);
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SwitchAsync(_id, "v1", CancellationToken.None));
        _b.Work.DeleteVersion(_id, "v1");
    }

    [Fact]
    public async Task AnAppThatWasThere_IsCopied_AndComesBackInItsOwnPool()
    {
        string theirs = Theirs();
        DateTime old = new(2026, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(theirs, "Old.dll"), old);
        string[] files = FilesOf(theirs);
        string config = await File.ReadAllTextAsync(Path.Combine(theirs, "web.config"));
        List<string> steps = [];
        await DeployAsync(1, steps);

        Assert.NotNull(Installed.Backup);
        Assert.Equal(Installed.Backup, Installed.WasThere);
        DeployVersion backup = Installed.Versions.Single(v => v.Id == Installed.Backup);
        Assert.Equal((files.Length, files.Sum(f => new FileInfo(Path.Combine(theirs, f)).Length)), (backup.Files, backup.Bytes));
        string copy = Path.Combine(Own, Installed.Backup!);
        Assert.Equal(files, FilesOf(copy));
        Assert.Equal(old, File.GetLastWriteTimeUtc(Path.Combine(copy, "Old.dll")));
        Assert.Equal(theirs, _b.Rights.AsThere[copy]);
        Assert.Equal(Path.Combine(theirs, "Old.dll"), _b.Rights.AsThere[Path.Combine(copy, "Old.dll")]);
        Assert.Contains(steps, s => s.StartsWith("Copying what is there now, ", StringComparison.Ordinal));
        Assert.True(steps.IndexOf("Copying what is there now, 100%") < steps.IndexOf("Switching IIS to this version"));

        // It is as it was: its files, its settings and its pool. The original was never needed.
        Directory.Move(theirs, theirs + "-gone");
        DeployStatus back = await RestoreAsync();
        Assert.Equal((DeployState.Running, Installed.WasThere), (back.State, back.LiveVersion));
        Assert.Equal("TheirPool", _b.Iis.Sites.Single(s => s.Name == "Shop").At("/")!.Pool);
        Assert.Equal(config, await File.ReadAllTextAsync(Path.Combine(_b.LiveFolder("Shop", "/"), "web.config")));
        Assert.Equal("v1", Installed.Backup);
        Assert.Equal("P", Installed.Target.Pool);
        Assert.Throws<DeployException>(() => _b.Work.DeleteVersion(_id, Installed.LiveVersion));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetVariablesAsync(_id, [new VariableChange("A", "1", false, DateTimeOffset.UtcNow)], CancellationToken.None));

        // And forth again, in ours.
        Assert.Equal((DeployState.Running, "v1"), (await RestoreAsync()) is var forth ? (forth.State, forth.LiveVersion) : default);
        Assert.Equal("P", _b.Iis.Sites.Single(s => s.Name == "Shop").At("/")!.Pool);
        Directory.Move(theirs + "-gone", theirs);

        // The next deploy keeps v1, and theirs goes. Its own folder never does.
        await DeployAsync(2);
        Assert.Equal(("v1", null), (Installed.Backup, Installed.WasThere));
        Assert.Equal(["v1", "v2"], Folders);
        Assert.Equal(files, FilesOf(theirs));
        _b.Work.Remove(_id);
        Assert.Equal((theirs, "TheirPool"), _b.Iis.Sites.Single(s => s.Name == "Shop").At("/") is { } original ? (original.Folder, original.Pool) : default);
    }

    [Fact]
    public async Task AfterTheirsWasRestored_ADeployGoesOnInOurPool_AndRemovingLeavesNothingOfUs()
    {
        string before = Theirs(out string theirs);
        await DeployAsync(1);
        await RestoreAsync();
        string restored = _b.LiveFolder("Shop", "/");
        await DeployAsync(2);
        Assert.Equal(("v2", Path.GetFileName(restored), Path.GetFileName(restored)), (Installed.LiveVersion, Installed.Backup, Installed.WasThere));
        Assert.Equal("P", _b.Iis.Sites.Single(s => s.Name == "Shop").At("/")!.Pool);

        await RestoreAsync();
        _b.Work.Remove(_id);
        Assert.Equal(before, _b.Iis.Picture());
        Assert.True(File.Exists(Path.Combine(theirs, "Old.dll")));
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task TheirPool_ThatIsGone_IsSaid_AndTheProjectRunsOn()
    {
        _ = Theirs();
        await DeployAsync(1);
        _b.Iis.DeletePool("TheirPool");
        Assert.Contains("TheirPool", (await Assert.ThrowsAsync<DeployException>(() => RestoreAsync())).Message, StringComparison.Ordinal);
        Assert.Equal("v1", (await StatusAsync()).LiveVersion);
    }

    [Fact]
    public async Task ItsPool_WithAnotherAccountOrAnotherPool_StillReadsWhatWasThere()
    {
        _ = Theirs();
        _b.Iis.CreatePool("Third", new IisAccount(IisIdentity.ApplicationPool));
        await DeployAsync(1);
        await RestoreAsync();
        string live = _b.LiveFolder("Shop", "/");
        Assert.Contains(WindowsAccounts.PoolSid("TheirPool").Value, _b.Rights.Readers[live]);
        await _b.Work.SetPoolAccountAsync("TheirPool", new IisAccount(IisIdentity.ServiceAccount, @"D\u", "x"), CancellationToken.None);
        Assert.Contains(FakeAccounts.ServiceSid, _b.Rights.Readers[live]);
        await _b.Work.SetPoolOfAsync("Shop", "/", "Third", CancellationToken.None);
        Assert.Contains(WindowsAccounts.PoolSid("Third").Value, _b.Rights.Readers[live]);
        Assert.Equal("P", Installed.Target.Pool);
        await RestoreAsync();
        await RestoreAsync();
        Assert.Equal("Third", _b.Iis.Sites.Single(s => s.Name == "Shop").At("/")!.Pool);
    }

    [Fact]
    public async Task OtherApplicationsVirtualDirectoriesAndLinks_AreNoPartOfTheBackup()
    {
        string theirs = Theirs();
        string outside = Directory.CreateDirectory(Path.Combine(_b.Root, "outside")).FullName;
        foreach (string folder in (string[])[Path.Combine(theirs, "api"), Path.Combine(theirs, "files", "shown"), Path.Combine(theirs, "files", "own"), outside])
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "x.txt"), "x");
        }

        _b.Iis.SetApplication("Default Web Site", "/api", "DefaultAppPool", Path.Combine(theirs, "api"));
        _b.Iis.Sites[1] = _b.Iis.Sites[1] with { Shown = [Path.Combine(theirs, "files", "shown") + "\\", outside] };
        Junction(Path.Combine(theirs, "link"), outside);
        List<string> steps = [];
        await DeployAsync(1, steps);

        Assert.Equal(["Old.dll", "Old.runtimeconfig.json", @"files\own\x.txt", "web.config"], FilesOf(Path.Combine(Own, Installed.Backup!)));
        Assert.Contains("Warning: 1 link to other places in it is not in the backup.", steps);
        Assert.True(File.Exists(Path.Combine(theirs, "link", "x.txt")));
    }

    [Fact]
    public async Task AFolderThatIsItselfALink_IsFollowed()
    {
        string theirs = Theirs();
        string current = Path.Combine(_b.Root, "current");
        Junction(current, theirs);
        _b.Iis.SetApplication("Shop", "/", "TheirPool", current);
        await DeployAsync(1);
        Assert.Equal(FilesOf(theirs), FilesOf(Path.Combine(Own, Installed.Backup!)));
    }

    [Fact]
    public async Task ABackupThatCannotBeCopied_StopsTheDeploy_AndIisStaysAsItIs()
    {
        string before = Theirs(out string theirs);
        using (new FileStream(Path.Combine(theirs, "Old.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.StartsWith("What is there now could not be kept as the backup, so nothing was changed: ", (await Assert.ThrowsAsync<DeployException>(() => DeployAsync(1))).Message, StringComparison.Ordinal);
        }

        _b.FreeSpace = 20;
        Assert.Contains("not enough space", (await Assert.ThrowsAsync<DeployException>(() => DeployAsync(1))).Message, StringComparison.Ordinal);
        _b.FreeSpace = long.MaxValue;

        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _b.Work.DeployAsync(_b.Request(_b.Net("App"), Target, _id), s =>
        {
            if (s.StartsWith("Copying what is there now", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        }, stop.Token));

        Assert.Equal(before, _b.Iis.Picture());
        Assert.Empty(_b.Work.Installed());
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
        Assert.Equal(["Old.dll", "Old.runtimeconfig.json", "web.config"], FilesOf(theirs));
    }

    [Fact]
    public async Task AnEmptyOrMissingFolder_AndAPlaceholderOfOurs_AreNoBackup()
    {
        _b.Iis.CreatePool("TheirPool", new IisAccount(IisIdentity.ApplicationPool));
        string empty = Directory.CreateDirectory(Path.Combine(_b.Root, "empty")).FullName;
        _b.Iis.CreateSite("Shop", new("http", "*", 8080, ""), "TheirPool", empty);
        await DeployAsync(1);
        Assert.Null(Installed.Backup);
        _b.Work.Remove(_id);

        Directory.Delete(empty);
        await DeployAsync(1);
        Assert.Null(Installed.Backup);

        await _b.DeployAsync(_b.Request(_b.Net("Api"), new DeployTarget("New", "/api", 8090, "", "Q"), name: "Api"));
        Guid root = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("New", "/", 0, "", "Q"), root));
        Assert.Null(_b.Work.Installed().Single(p => p.ProjectId == root).Backup);
    }

    [Fact]
    public async Task WhatSomebodyElsePutInOurPlace_IsTheBackup()
    {
        await DeployAsync(1);
        await DeployAsync(2);
        string other = _b.Net("Hand");
        _b.Iis.SetApplication("Shop", "/", "P", other);
        await Assert.ThrowsAsync<DeployException>(() => RestoreAsync());
        await DeployAsync(3);
        Assert.Equal(("v3", Installed.WasThere), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(FilesOf(other), FilesOf(Path.Combine(Own, Installed.Backup!)));
        Assert.Equal(2, Folders.Length);
    }

    [Fact]
    public async Task AListOfAnOlderHelper_WithThreeVersions_Loads_AndTheNextDeployLeavesOneBackup()
    {
        await DeployAsync(3);
        Directory.Move(Path.Combine(Home, "v3"), Path.Combine(Own, "v3"));
        Directory.Delete(Home);
        _b.Iis.SetApplication("Shop", "/", "P", Path.Combine(Own, "v3"));
        string file = Directory.EnumerateFiles(_b.Places.List, "project-*.json").Single();
        JsonNode entry = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        entry.AsObject().Remove("Homes");
        foreach (int day in (int[])[2, 1])
        {
            Directory.CreateDirectory(Path.Combine(Own, $"v{day}"));
            await File.WriteAllTextAsync(Path.Combine(Own, $"v{day}", "App.dll"), "app");
            entry["Project"]!["Versions"]!.AsArray().Add(new JsonObject { ["Id"] = $"v{day}", ["PublishedAt"] = $"2026-12-0{day}T00:00:00+00:00", ["Environment"] = "Release", ["Bytes"] = 3, ["Files"] = 1 });
            entry["Folders"]![$"v{day}"] = $"v{day}";
        }

        entry["Project"]!.AsObject().Remove("Backup");
        await File.WriteAllTextAsync(file, entry.ToJsonString());
        _b.Restart();

        Assert.Equal(("v3", "v2"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v1", "v2", "v3"], Folders);
        await RestoreAsync();
        Assert.Equal(("v2", "v3"), (Installed.LiveVersion, Installed.Backup));
        await DeployAsync(4);
        Assert.Equal(("v4", "v2"), (Installed.LiveVersion, Installed.Backup));
        Assert.Equal(["v2", "v4"], Folders);
    }

    private Task<DeployStatus> DeployAsync(int day, List<string>? steps = null) => _b.DeployAsync(_b.Request(_b.Net("App"), Target, _id, $"v{day}", day), steps);

    private Task<DeployStatus> RestoreAsync() => _b.Work.SwitchAsync(_id, Installed.Backup!, CancellationToken.None);

    private async Task<DeployStatus> StatusAsync() => (await _b.Work.StatusAsync([_id], CancellationToken.None))[_id];

    private string Theirs()
    {
        _ = Theirs(out string folder);
        return folder;
    }

    /// <summary>An app at the place that no Deploy card made.</summary>
    /// <returns>How IIS is with it.</returns>
    private string Theirs(out string folder)
    {
        folder = _b.Net("Old", "outofprocess");
        _b.Iis.CreatePool("TheirPool", new IisAccount(IisIdentity.ApplicationPool));
        _b.Iis.CreateSite("Shop", new("http", "*", 8080, ""), "TheirPool", folder);
        return _b.Iis.Picture();
    }

    private static string[] FilesOf(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f)).Order(StringComparer.Ordinal)];

    /// <summary>A link that needs no administrator.</summary>
    private void Junction(string link, string to)
    {
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, to]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
        _links.Add(link);
    }
}
