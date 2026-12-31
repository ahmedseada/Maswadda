using Maswadda.Application.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Which folder IIS runs an app from: wwwroot under Default Web Site, a folder beside it for a website of its own.</summary>
public sealed class IisHomeTests : IDisposable
{
    private const string Default = "Default Web Site";

    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task UnderTheDefaultWebSite_ItGoesToWwwroot()
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(Default, "/shop", 0, "", "P")));

        string live = _b.LiveFolder(Default, "/shop");
        Assert.Equal(Path.Combine(_b.WwwRoot, "Shop", "v1"), live);
        Assert.True(File.Exists(Path.Combine(live, "App.dll")));

        // Only its pool reads it, so Default Web Site gives out nothing of it.
        Assert.DoesNotContain("S-1-5-17", _b.Rights.Readers[live]);
        Assert.Single(_b.Rights.Readers[live]);
        Assert.DoesNotContain(_b.Rights.Writers.Keys, w => w.StartsWith(_b.WwwRoot, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Own", "/", 8080)]
    [InlineData(Default, "/", 0)]
    public async Task AWebsiteOfItsOwn_IsBesideWwwroot(string site, string path, int port)
    {
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(site, path, port, "", "P")));

        Assert.Equal(Path.Combine(_b.Root, "Shop", "v1"), _b.LiveFolder(site, path));
    }

    [Fact]
    public async Task TheNextVersions_StayInTheSameFolder_WithOneBackup()
    {
        var id = Guid.NewGuid();
        var target = new DeployTarget(Default, "/shop", 0, "", "P");
        for (int i = 1; i <= 3; i++)
        {
            await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, $"v{i}", i));
            _b.Restart();
        }

        string home = Path.Combine(_b.WwwRoot, "Shop");
        Assert.Equal(Path.Combine(home, "v3"), _b.LiveFolder(Default, "/shop"));
        Assert.Equal(["v2", "v3"], Directory.GetDirectories(home).Select(Path.GetFileName).Order());

        await _b.Work.SwitchAsync(id, "v2", CancellationToken.None);
        Assert.Equal(Path.Combine(home, "v2"), _b.LiveFolder(Default, "/shop"));
        Assert.Equal(DeployState.Running, (await _b.Work.StatusAsync([id], CancellationToken.None))[id].State);

        _b.Work.DeleteVersion(id, "v3");
        Assert.Equal(["v2"], Directory.GetDirectories(home).Select(Path.GetFileName));

        _b.Work.Remove(id);
        Assert.False(Directory.Exists(home));
        Assert.True(Directory.Exists(_b.WwwRoot));
    }

    [Fact]
    public async Task WhatSomebodyPutThere_IsNeverTouched()
    {
        string theirs = Directory.CreateDirectory(Path.Combine(_b.WwwRoot, "Shop")).FullName;
        await File.WriteAllTextAsync(Path.Combine(theirs, "mine.txt"), "x");
        var id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(Default, "/shop", 0, "", "P"), id));

        string home = Path.GetDirectoryName(_b.LiveFolder(Default, "/shop"))!;
        Assert.Equal((_b.WwwRoot, $"Shop-{id.ToString("N")[..12]}"), (Path.GetDirectoryName(home), Path.GetFileName(home)));
        await File.WriteAllTextAsync(Path.Combine(home, "notes.txt"), "x");

        _b.Work.Remove(id);
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(theirs).Select(Path.GetFileName));
        Assert.Equal(["notes.txt"], Directory.GetFileSystemEntries(home).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AFailedDeploy_LeavesNothingInWwwroot()
    {
        _b.Iis.FailAt = "SetApplication";

        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(Default, "/shop", 0, "", "P"))));

        Assert.Empty(Directory.GetFileSystemEntries(_b.WwwRoot));
    }

    [Fact]
    public async Task AnAppFromBefore_MovesWithItsNextDeploy_AndKeepsItsBackup()
    {
        var id = Guid.NewGuid();
        var target = new DeployTarget(Default, "/shop", 0, "", "P");
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id));

        // As an earlier Maswadda left it: in its own folder, and the list says nothing of another one.
        string list = Directory.GetFiles(_b.Places.List, "project-*.json").Single();
        System.Text.Json.Nodes.JsonNode entry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(list))!;
        string old = Path.Combine(_b.Places.Installed, (string)entry["Folder"]!, "v1");
        Directory.Move(_b.LiveFolder(Default, "/shop"), old);
        Directory.Delete(Path.Combine(_b.WwwRoot, "Shop"));
        entry.AsObject().Remove("Homes");
        await File.WriteAllTextAsync(list, entry.ToJsonString());
        _b.Iis.SetApplication(Default, "/shop", "P", old);
        _b.Restart();
        Assert.Equal(DeployState.Running, (await _b.Work.StatusAsync([id], CancellationToken.None))[id].State);

        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v2", 2));
        Assert.Equal(Path.Combine(_b.WwwRoot, "Shop", "v2"), _b.LiveFolder(Default, "/shop"));
        Assert.True(Directory.Exists(old));

        await _b.Work.SwitchAsync(id, "v1", CancellationToken.None);
        Assert.Equal(old, _b.LiveFolder(Default, "/shop"));

        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v3", 3));
        await _b.DeployAsync(_b.Request(_b.Net("App"), target, id, "v4", 4));
        Assert.False(Directory.Exists(old));
        Assert.Equal("v4", Path.GetFileName(_b.LiveFolder(Default, "/shop")));
    }

    [Fact]
    public async Task ANewPlace_TakesItsFolderAlong()
    {
        var id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Own", "/", 8080, "", "P"), id));
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget(Default, "/shop", 0, "", "P"), id, "v2", 2));

        Assert.Equal(Path.Combine(_b.WwwRoot, "Shop", "v2"), _b.LiveFolder(Default, "/shop"));
        Assert.False(Directory.Exists(Path.Combine(_b.Root, "Shop")));
    }

    [Theory]
    [InlineData("wwwroot")]
    [InlineData("Maswadda")]
    [InlineData("logs")]
    [InlineData("CON")]
    public async Task ANameThatWindowsOrIisKeeps_GetsItsNumber(string name)
    {
        var id = Guid.NewGuid();
        await _b.DeployAsync(_b.Request(_b.Net("App"), new DeployTarget("Own", "/", 8080, "", "P"), id, name: name));

        Assert.Equal(Path.Combine(_b.Root, $"{name}-{id.ToString("N")[..12]}", "v1"), _b.LiveFolder("Own", "/"));
    }
}
