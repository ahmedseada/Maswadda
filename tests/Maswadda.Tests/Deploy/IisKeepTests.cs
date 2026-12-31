using System.Security.AccessControl;
using System.Security.Principal;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>What an app writes into its own folder stays with it: uploads, a database, App_Data. IIS is in memory, the files are below a temporary folder.</summary>
public sealed class IisKeepTests : IDisposable
{
    private const string Site = "Default Web Site";
    private const string Offline = "app_offline.htm";
    private static readonly DeployTarget Shop = new(Site, "/shop", 0, "", "P");

    private readonly IisWorkbench _b = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly List<string> _steps = [];

    private string Live => _b.LiveFolder(Site, "/shop");

    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData(DeployKind.AspNetCore, true)]
    [InlineData(DeployKind.AspNetCore, false)]
    [InlineData(DeployKind.Static, true)]
    [InlineData(DeployKind.Static, false)]
    public async Task WhatCameAfterTheDeploy_GoesAlong_AgainAndAgain(DeployKind kind, bool isOneDisk)
    {
        _b.IsOneDisk = isOneDisk;
        await DeployAsync(1, kind);
        Write(@"wwwroot\uploads\a.png", "a");
        File.SetLastWriteTimeUtc(In(@"wwwroot\uploads\a.png"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.CreateDirectory(In("App_Data"));

        for (int i = 2; i <= 4; i++)
        {
            Write("app.db", $"{i}");
            Assert.Equal(DeployState.Running, (await DeployAsync(i, kind)).State);
            Assert.Equal(("a", $"{i}"), (Read(@"wwwroot\uploads\a.png"), Read("app.db")));
            Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(In(@"wwwroot\uploads\a.png")));
            Assert.True(Directory.Exists(In("App_Data")));
            Assert.Single(_steps, "Kept 2 files that came into the app's folder after its deploy");
            Assert.DoesNotContain(_steps, s => s.StartsWith("Warning", StringComparison.Ordinal));
            Assert.Equal((true, 0), (_b.Work.Changed(_id, CancellationToken.None) is var c ? (c.IsKnown, c.Count) : default));
            AssertNoneOffline();
            _b.Restart();
        }

        // The backup is as the app left it, and the same version again keeps them too.
        Assert.Equal("4", File.ReadAllText(Path.Combine(_b.FolderOf(_id, "v3"), "app.db")));
        await DeployAsync(4, kind);
        Assert.Equal(("a", "4"), (Read(@"wwwroot\uploads\a.png"), Read("app.db")));

        // What the app deletes stays away.
        File.Delete(In("app.db"));
        await DeployAsync(5, kind);
        Assert.False(File.Exists(In("app.db")));
        Assert.Contains("Kept 1 file that came into the app's folder after its deploy", _steps);
    }

    [Fact]
    public async Task APublishedFile_IsAsPublished_AndADatabaseIsNeverMixedWithTheJournalOfAnother()
    {
        await DeployAsync(1);
        await Task.Delay(30);
        Write("App.dll", "patched");
        Write("shop.db", "the app's");
        Write("shop.db-wal", "of it");
        Write("notes.txt", "x");
        Write("web.config", File.ReadAllText(In("web.config")) + " ");

        string next = _b.Net("App");
        File.WriteAllText(Path.Combine(next, "shop.db"), "published");
        await _b.DeployAsync(_b.Request(next, Shop, _id, "v2", 2), _steps);

        Assert.Equal(("app", "published", "x"), (Read("App.dll"), Read("shop.db"), Read("notes.txt")));
        Assert.False(File.Exists(In("shop.db-wal")));
        Assert.Contains("Warning: 4 published files were changed on the server and are not carried over: App.dll, shop.db, shop.db-wal…. The backup has the changes.", _steps);
        Assert.Contains("Kept 1 file that came into the app's folder after its deploy", _steps);
        Assert.Equal("the app's", File.ReadAllText(Path.Combine(_b.FolderOf(_id, "v1"), "shop.db")));

        // A restore of it finds both of its own again.
        await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None);
        Assert.Equal(("patched", "the app's", "of it"), (Read("App.dll"), Read("shop.db"), Read("shop.db-wal")));

        Write("App.dll", "patched again");
        await DeployAsync(1);
        Assert.Contains(_steps, s => s.StartsWith("Warning: 2 published files were changed on the server and are as published again: App.dll, web.config.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnOpenDatabase_IsTakenWhenItsProcessHasEnded_AndTheNewAppDoesNotStartBefore()
    {
        await DeployAsync(1);
        string old = Live;
        Write("shop.db", "1");
        var app = new FileStream(In("shop.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        _b.Iis.OldLives = 5;
        int asked = _b.Probe.Asked.Count;
        List<bool> early = [];
        _b.Iis.Before = step =>
        {
            if (step == "RecyclePool" && app.CanWrite)
            {
                // Both are told to stay away, and the app writes until it ends.
                early.Add(File.Exists(Path.Combine(old, Offline)) && File.Exists(Path.Combine(Live, Offline)) && !File.Exists(Path.Combine(Live, "shop.db")));
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300);
                    early.Add(_b.Probe.Asked.Count == asked);
                    await app.WriteAsync("last"u8.ToArray());
                    await app.DisposeAsync();
                });
            }
        };

        Assert.Equal(DeployState.Running, (await DeployAsync(2)).State);

        Assert.Equal([true, true], early);
        Assert.Equal("last", Read("shop.db"));
        Assert.Equal(0, _b.Iis.AskedTooEarly);
        AssertNoneOffline();
    }

    [Fact]
    public async Task AFileThatStaysOpen_LeavesWhatRan()
    {
        _b.Patience = _b.Patience with { Old = TimeSpan.FromMilliseconds(400) };
        _b.Restart();
        await DeployAsync(1);
        Write("shop.db", "1");
        string before = _b.Iis.Picture();
        await using (new FileStream(In("shop.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            DeployException ex = await Assert.ThrowsAsync<DeployException>(() => DeployAsync(2));
            Assert.Contains("still has shop.db", ex.Message, StringComparison.Ordinal);
        }

        Assert.Equal((before, "v1", "1"), (_b.Iis.Picture(), _b.Work.Installed().Single().LiveVersion, Read("shop.db")));
        Assert.Equal(["v1"], _b.VersionsOf(_id));
        AssertNoneOffline();
        await DeployAsync(2);
        Assert.Equal("1", Read("shop.db"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_TakesWhatWasWrittenMeanwhile(bool isOneDisk)
    {
        _b.IsOneDisk = isOneDisk;
        await DeployAsync(1);
        Write("shop.db", "1");
        Write("shop.db-wal", "1");
        Write("gone.txt", "1");
        await DeployAsync(2);
        Write("shop.db", "22");
        Write(@"uploads\new.png", "n");
        File.Delete(In("shop.db-wal"));
        File.Delete(In("gone.txt"));

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(DeployState.Running, (await _b.Work.SwitchAsync(_id, i == 0 ? "v1" : "v2", CancellationToken.None)).State);
            Assert.Equal(("22", "n"), (Read("shop.db"), Read(@"uploads\new.png")));
            Assert.False(File.Exists(In("shop.db-wal")) || File.Exists(In("gone.txt")));
            Assert.Equal(["v1", "v2"], _b.VersionsOf(_id));
            AssertNoneOffline();
        }
    }

    [Fact]
    public async Task Restore_FromAVersionThatNeverStarted_HasTheDatabaseFromBeforeIt()
    {
        await DeployAsync(1);
        Write("shop.db", "good");
        _b.Probe.AnswerOf = folder => folder.Contains("v2", StringComparison.Ordinal) || File.Exists(Path.Combine(folder, "bad")) ? new ProbeAnswer(500, "500.30") : null;
        Assert.Equal(DeployState.FailedToStart, (await DeployAsync(2)).State);
        Write("shop.db", "half changed");

        Assert.Equal(DeployState.Running, (await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None)).State);

        // The other one stays, because only it has this.
        Assert.Equal(("good", "half changed"), (Read("shop.db"), File.ReadAllText(Path.Combine(_b.FolderOf(_id, "v2"), "shop.db"))));
        AssertNoneOffline();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenItDoesNotStartInTheOneFolder_ItGoesOnWithItsFilesBesideIt(bool isOneDisk)
    {
        _b.IsOneDisk = isOneDisk;
        await DeployAsync(1);
        string place = Live;
        Write("shop.db", "1");
        Write("shop.db-wal", "1");
        _b.Probe.AnswerOf = folder =>
        {
            if (folder != place || !File.Exists(Path.Combine(place, "shop.db")))
            {
                return null;
            }

            // It started, wrote, and ended.
            File.WriteAllText(Path.Combine(place, "shop.db"), "22");
            File.Delete(Path.Combine(place, "shop.db-wal"));
            return new ProbeAnswer(500, "500.30");
        };
        Assert.Equal(DeployState.Running, (await DeployAsync(2)).State);

        Assert.NotEqual(place, Live);
        Assert.Equal("22", Read("shop.db"));
        Assert.False(File.Exists(In("shop.db-wal")));
        AssertNoneOffline();

        _b.Probe.AnswerOf = _ => null;
        await DeployAsync(3);
        Assert.Equal((place, "22"), (Live, Read("shop.db")));
    }

    [Theory]
    [InlineData("SetApplication", 1)]
    [InlineData("SetApplication", 2)]
    [InlineData("RecyclePool", 1)]
    [InlineData("RecyclePool", 2)]
    public async Task WhenAStepFails_TheAppGoesOnWithItsFiles(string failing, int time)
    {
        await DeployAsync(1);
        Write("shop.db", "1");
        int times = 0;
        _b.Iis.Before = step => _b.Iis.FailAt = step == failing && ++times == time ? step : null;
        Assert.Equal(time == 1 ? typeof(DeployException) : null, (await Record.ExceptionAsync(() => DeployAsync(2)))?.GetType());

        _b.Iis.Before = null;
        Assert.Equal((time == 1 ? "v1" : "v2", "1"), (_b.Work.Installed().Single().LiveVersion, Read("shop.db")));
        AssertNoneOffline();
        await DeployAsync(3);
        Assert.Equal("1", Read("shop.db"));
        Assert.EndsWith(@"wwwroot\Shop", Live, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APcThatGoesOffInTheMiddle_CarriesOnAtTheNextStart(bool isNoted)
    {
        await DeployAsync(1);
        Write("shop.db", "1");
        await DeployAsync(2);

        // As it is on the disk in the middle: both apps are closed, and the last of the old one is not there yet.
        string old = _b.FolderOf(_id, "v1");
        var list = new InstalledList(_b.Places, _b.Rights);
        InstalledEntry entry = list.Find(_id)!;
        list.Save(entry with { Keep = isNoted ? new KeepNote(old, entry.Times!["v1"], Replaces: false) : null });
        File.WriteAllText(Path.Combine(old, "shop.db"), "1, and more");
        File.WriteAllText(Path.Combine(old, Offline), IisWork.OfflineMark);
        File.WriteAllText(In(Offline), IisWork.OfflineMark);
        if (isNoted)
        {
            File.Delete(In("shop.db"));
        }

        await _b.RestartPcAsync();

        AssertNoneOffline();
        Assert.Equal(isNoted ? "1, and more" : "1", Read("shop.db"));
        Assert.Null(list.Find(_id)!.Keep);
    }

    [Fact]
    public async Task NotEnoughSpace_ChangesNothing()
    {
        await DeployAsync(1);
        Write("big.bin", new string('x', 3_000_000));
        string before = _b.Iis.Picture();
        _b.FreeSpace = 2_000_000;
        await Assert.ThrowsAsync<DeployException>(() => DeployAsync(2));
        Assert.Equal((before, "v1"), (_b.Iis.Picture(), _b.Work.Installed().Single().LiveVersion));
        AssertNoneOffline();
    }

    [Fact]
    public async Task ToAnotherPlace_TheyGoToo()
    {
        await DeployAsync(1);
        Write("shop.db", "1");
        await _b.DeployAsync(_b.Request(_b.Net("App"), Shop with { Path = "/store" }, _id, "v2", 2), _steps);
        Assert.Equal("1", File.ReadAllText(Path.Combine(_b.LiveFolder(Site, "/store"), "shop.db")));
        AssertNoneOffline();
    }

    [Fact]
    public async Task OfAnAppThatMaswaddaDidNotDeploy_NothingIsKnown_AndTheDeploySaysSo()
    {
        string theirs = Directory.CreateDirectory(Path.Combine(_b.Root, "Theirs")).FullName;
        File.WriteAllText(Path.Combine(theirs, "shop.db"), "1");
        _b.Iis.Sites[0] = _b.Iis.Sites[0] with { Applications = [.. _b.Iis.Sites[0].Applications, new("/shop", "DefaultAppPool", theirs)] };
        await DeployAsync(1);

        Assert.False(File.Exists(In("shop.db")));
        Assert.Contains("Warning: it is not known which files the app that ran here wrote itself, so none is carried over. The backup has them.", _steps);
        Write("own.txt", "x");
        await _b.Work.SwitchAsync(_id, _b.Work.Installed().Single().Backup!, CancellationToken.None);
        Assert.Equal(["shop.db"], Directory.EnumerateFiles(Live).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AFolderThatTheAppMayWriteInto_StaysSo()
    {
        _b.IsOneDisk = false;
        await DeployAsync(1);
        Directory.CreateDirectory(In("App_Data"));
        await DeployAsync(2);
        Assert.Contains(_b.Rights.AsThere, r => r.Key == In("App_Data"));

        // With Windows' own rights, on a folder of the test.
        string original = Directory.CreateDirectory(Path.Combine(_b.Root, "rights", "a", "App_Data")).FullName, copy = Directory.CreateDirectory(Path.Combine(_b.Root, "rights", "b", "App_Data")).FullName;
        var visitors = new SecurityIdentifier("S-1-5-17");
        DirectorySecurity rules = new DirectoryInfo(original).GetAccessControl();
        rules.AddAccessRule(new FileSystemAccessRule(visitors, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(original).SetAccessControl(rules);
        new WindowsRights().LetAsThere(original, copy, isRoot: false);
        Assert.Contains(new DirectoryInfo(copy).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), r => r.IdentityReference == visitors && r.FileSystemRights.HasFlag(FileSystemRights.Modify));
    }

    private string In(string file) => Path.Combine(Live, file);

    private string Read(string file) => File.ReadAllText(In(file));

    private void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(file))!);
        File.WriteAllText(In(file), text);
    }

    private void AssertNoneOffline() => Assert.DoesNotContain(Directory.EnumerateFiles(_b.Root, "*", SearchOption.AllDirectories), f => Path.GetFileName(f) == Offline || f.EndsWith(".maswadda-part", StringComparison.Ordinal));

    private Task<DeployStatus> DeployAsync(int version, DeployKind kind = DeployKind.AspNetCore)
    {
        _steps.Clear();
        return _b.DeployAsync(_b.Request(kind == DeployKind.Static ? _b.Pages() : _b.Net("App"), Shop, _id, $"v{version}", version, kind: kind), _steps);
    }
}
