using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The user's own folder for published files. Everything is in one temporary folder; links are junctions, which need no administrator.</summary>
public sealed class PublishFolderTests : IDisposable
{
    private readonly string _all = Directory.CreateTempSubdirectory("Maswadda Out مشروع_").FullName;
    private readonly Guid _project = Guid.NewGuid();
    private readonly List<string> _links = [];
    private readonly string _root;
    private readonly string _source;
    private readonly string _data;
    private readonly PublishFolder _folder;

    public PublishFolderTests()
    {
        (_root, _source, _data) = (At("out"), At("source"), At("data"));
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(_data);
        _folder = new PublishFolder(Options);
    }

    private MaswaddaStorageOptions Options => new() { DataDirectory = _data };

    private string Shop => Path.Combine(_root, "shop");

    public void Dispose()
    {
        // By name, never by looking for them: a search would go through the links.
        foreach (string link in _links.Where(l => new DirectoryInfo(l).LinkTarget is not null))
        {
            Directory.Delete(link);
        }

        foreach (FileInfo file in new DirectoryInfo(_all).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => f.IsReadOnly))
        {
            file.IsReadOnly = false;
        }

        Directory.Delete(_all, recursive: true);
    }

    [Fact]
    public async Task AVersionReplacesTheOneBefore_AndOnlyTheHiddenListIsBesideIt()
    {
        string first = Version("one", ("index.html", "1"), ("old.js", "x"), ("assets/a.css", "a"));
        File.SetLastWriteTimeUtc(Path.Combine(first, "index.html"), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var steps = new PublishTestFolder.Lines();
        Assert.Null(Problem());
        await PutAsync(first, steps: steps);
        Assert.Equal($"Copying to {Shop}, 0 of 1 MB", steps.All[0]);
        Assert.Equal($"Copying to {Shop}, 1 of 1 MB", steps.All[^1]);
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(Shop, "index.html")));
        new FileInfo(Path.Combine(Shop, "old.js")).IsReadOnly = true;

        Assert.Null(Problem());
        await PutAsync(Version("two", ("index.html", "2"), ("assets/b.css", "b")));
        Assert.Equal(["assets/b.css=b", "index.html=2"], Files(Shop));
        OnlyTheListIsBeside("shop");

        // Another start of the program knows it from the list.
        await new PublishFolder(Options).PutAsync(Version("three", ("index.html", "3")), _root, "SHOP", _project, _source);
        Assert.Equal(["index.html=3"], Files(Shop));
        Assert.Contains(FileAttributes.Hidden.ToString(), File.GetAttributes(Mark).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilesOfTheOwner_AreNeverReplaced()
    {
        string version = Version("one", ("index.html", "1"));
        Directory.CreateDirectory(Shop);
        await PutAsync(version); // an empty folder is free
        string file = Path.Combine(Shop, "index.html");

        File.WriteAllText(file, "9"); // the same size
        await RefusedAsync(version, "“index.html”", "was changed or added");
        Assert.Equal("9", File.ReadAllText(file));
        Assert.False(await _folder.RenameAsync(_root, "shop", "store", _project));

        File.Delete(file);
        Write(Path.Combine(Shop, "logs", "today.txt"), "mine");
        await RefusedAsync(version, @"“logs\today.txt”");
        File.Delete(Path.Combine(Shop, "logs", "today.txt"));
        await PutAsync(version);

        File.Delete(Mark);
        await RefusedAsync(version, Shop, "Maswadda did not put there");
        Assert.Equal(["index.html=1"], Files(Shop));
        File.WriteAllText(Mark, "{ not a list");
        await RefusedAsync(version, "Maswadda did not put there");
        await RefusedAsync(version, "Maswadda did not put there");
    }

    [Fact]
    public async Task AnotherProjectsFolder_IsRefused_AlsoWhenBothStartTogether()
    {
        await PutAsync(Version("one", ("a", "1")));
        DeployException refused = await Assert.ThrowsAsync<DeployException>(() => _folder.PutAsync(Version("two", ("a", "2")), _root, "Shop", Guid.NewGuid(), _source));
        Assert.Contains("another project", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["a=1"], Files(Shop));

        Task[] both = [.. Enumerable.Range(0, 2).Select(i => _folder.PutAsync(Version($"v{i}", ("a", "1")), _root, "race", Guid.NewGuid(), _source))];
        await Task.WhenAll(both.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
        _ = Assert.Single(both, t => t.IsCompletedSuccessfully);
        Assert.Contains("another project", Assert.IsType<DeployException>(both.Single(t => t.IsFaulted).Exception!.InnerException).Message, StringComparison.Ordinal);
        OnlyTheListIsBeside("race", "shop");
    }

    [Fact]
    public async Task ManyProjects_ShareARoot_AtTheSameTime()
    {
        Guid[] ids = [.. Enumerable.Range(0, 6).Select(_ => Guid.NewGuid())];
        for (int round = 0; round < 3; round++)
        {
            int now = round;
            // Each with its own object, as two programs would be.
            await Task.WhenAll(ids.Select((id, i) => new PublishFolder(Options).PutAsync(Version($"{now}-{i}", ("a", $"{now}"), ("b", $"{i}")), _root, $"p{i}", id, _source)));
        }

        Assert.All(Enumerable.Range(0, 6), i => Assert.Equal(["a=2", $"b={i}"], Files(Path.Combine(_root, $"p{i}"))));
        OnlyTheListIsBeside("p0", "p1", "p2", "p3", "p4", "p5");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AFailureHalfWay_KeepsTheOldFiles(int failing)
    {
        await PutAsync(Version("one", ("a", "1")));
        int moves = 0;
        var broken = new PublishFolder(Options) { MoveTries = 1, Move = (from, to) => { if (++moves == failing) { throw new IOException("broken"); } Directory.Move(from, to); } };
        string next = Version("two", ("a", "2"));
        DeployException failed = await Assert.ThrowsAsync<DeployException>(() => broken.PutAsync(next, _root, "shop", _project, _source));
        Assert.Contains("The old files are still there, and the new version is on the card.", failed.Message, StringComparison.Ordinal);
        Assert.Equal(["a=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
        await PutAsync(next); // and the list still fits them
        Assert.Equal(["a=2"], Files(Shop));
    }

    [Fact]
    public async Task OldFilesThatCouldNotGoBack_ComeBackAfterwards()
    {
        await PutAsync(Version("one", ("a", "1")));
        int moves = 0;
        var broken = new PublishFolder(Options) { MoveTries = 1, Move = (from, to) => { if (++moves > 1) { throw new IOException("broken"); } Directory.Move(from, to); } };
        await Assert.ThrowsAsync<DeployException>(() => broken.PutAsync(Version("two", ("a", "2")), _root, "shop", _project, _source));
        Assert.Equal(["a=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
    }

    [Fact]
    public async Task ACancel_KeepsTheOldFiles_AndLeavesNoCopy()
    {
        await PutAsync(Version("one", ("a", "1")));
        string big = Version("two", ("a", "2"), ("b", new string('x', 3_000_000)));
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PutAsync(big, steps: new Doing(text => { if (!text.Contains(" 0 of", StringComparison.Ordinal)) { cancel.Cancel(); } }), ct: cancel.Token));
        Assert.Equal(["a=1"], Files(Shop));
        OnlyTheListIsBeside("shop");

        // Between the two renames.
        using var late = new CancellationTokenSource();
        var folder = new PublishFolder(Options) { Move = (from, to) => { Directory.Move(from, to); late.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => folder.PutAsync(big, _root, "shop", _project, _source, null, late.Token));
        Assert.Equal(["a=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
        await PutAsync(big);
    }

    [Fact]
    public async Task ALockedFile_IsNamed()
    {
        await PutAsync(Version("one", ("a", "1"), ("bin/shop.dll", "1")));
        string next = Version("two", ("a", "2"));
        var folder = new PublishFolder(Options) { MoveTries = 2 };
        using (File.Open(Path.Combine(Shop, "bin", "shop.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DeployException failed = await Assert.ThrowsAsync<DeployException>(() => folder.PutAsync(next, _root, "shop", _project, _source));
            Assert.Contains(@"“bin\shop.dll”", failed.Message, StringComparison.Ordinal);
            Assert.Contains("The old files are still there, and the new version is on the card.", failed.Message, StringComparison.Ordinal);
            failed = await Assert.ThrowsAsync<DeployException>(() => folder.RenameAsync(_root, "shop", "store", _project));
            Assert.Contains(@"“bin\shop.dll”", failed.Message, StringComparison.Ordinal);
        }

        Assert.Equal(["a=1", "bin/shop.dll=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
        await PutAsync(next);
    }

    [Fact]
    public async Task WhatAnEndedProgramLeft_IsCleanedUp_AndNothingElse()
    {
        await PutAsync(Version("one", ("a", "1")));
        string ended = new('a', 32), swapped = new('b', 32), running = new('c', 32), elsewhere = new('d', 32), unknown = new('e', 32);
        Directory.Move(Shop, Beside(ended, "old")); // it stopped between the two renames
        Write(Path.Combine(Beside(ended, "new"), "half"), "x");
        Write(Path.Combine(Beside(swapped, "old"), "a"), "x");
        Write(Path.Combine(Beside(running, "new"), "a"), "x");
        Write(Path.Combine(Beside(elsewhere, "new"), "a"), "x");
        Write(Path.Combine(Beside(unknown, "new"), "a"), "x");
        Write(At("precious", "a"), "x");
        using Process me = Process.GetCurrentProcess();
        using Process other = Process.GetProcesses().First(p => p.Id != me.Id && Started(p) is not null);
        JsonNode mark = JsonNode.Parse(File.ReadAllText(Mark))!;
        mark["Works"] = new JsonArray(
            Work(ended, "shop", 1, Environment.MachineName), Work(swapped, "gone", 1, Environment.MachineName, done: true),
            Work(running, "x", Started(other)!.Value, Environment.MachineName, other.Id), Work(elsewhere, "x", 1, "another-pc"),
            Work(@"x\..\..\precious", "x", 1, Environment.MachineName), Work(new string('f', 32), @"..\precious", 1, Environment.MachineName));
        File.SetAttributes(Mark, FileAttributes.Normal);
        File.WriteAllText(Mark, mark.ToJsonString());

        await _folder.PutAsync(Version("two", ("b", "2")), _root, "other", Guid.NewGuid(), _source);
        Assert.Equal(["a=1"], Files(Shop));
        Assert.Null(Problem());
        OnlyTheListIsBeside([.. new[] { running, elsewhere, unknown }.Select(id => Path.GetFileName(Beside(id, "new"))), "other", "shop"]);
        Assert.True(File.Exists(At("precious", "a")));

        static JsonObject Work(string id, string name, long started, string computer, int process = 4_000_000, bool done = false) =>
            new() { ["Id"] = id, ["Name"] = name, ["Computer"] = computer, ["Process"] = process, ["Started"] = started, ["Done"] = done };

        static long? Started(Process process)
        {
            try
            {
                return process.StartTime.ToUniversalTime().Ticks;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
    }

    [Theory]
    [InlineData("published", "not a full path")]
    [InlineData(@"C:published", "not a full path")]
    [InlineData(@"\published", "not a full path")]
    [InlineData("", "Choose a folder")]
    [InlineData(@"\\?\C:\published", "device path")]
    [InlineData(@"\\server", "only a computer")]
    [InlineData(@"C:\out:stream", "not allowed")]
    public void ARootThatIsNoFolder_IsRefused(string root, string why) => Assert.Contains(why, _folder.ProblemOf(root, "shop", _project, _source), StringComparison.Ordinal);

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\x")]
    [InlineData("a/b")]
    [InlineData(@"C:\x")]
    [InlineData("a:b")]
    [InlineData("shop.")]
    [InlineData(" shop")]
    [InlineData("nul")]
    [InlineData("COM1.txt")]
    [InlineData("a\tb")]
    [InlineData(".maswadda-publish.json")]
    public async Task ANameWindowsDoesNotTake_IsRefused(string name)
    {
        Assert.NotNull(_folder.ProblemOf(_root, name, _project, _source));
        await Assert.ThrowsAsync<DeployException>(() => _folder.PutAsync(Version("one", ("a", "1")), _root, name, _project, _source));
        await Assert.ThrowsAsync<DeployException>(() => _folder.RenameAsync(_root, "shop", name, _project));
        Assert.False(Directory.Exists(_root));
    }

    /// <summary>Only asked, never written.</summary>
    [Fact]
    public void PlacesOfWindowsMaswaddaAndTheProject_AreRefused()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows), profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Refused(Path.GetPathRoot(windows)!, "shop", "whole drive");
        Refused(Path.GetPathRoot(windows)!, Path.GetFileName(windows), "whole drive");
        Refused(windows, "shop", "Windows");
        Refused(Path.Combine(windows, "Temp", "..", "System32"), "shop", "Windows");
        Refused(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "shop", "installed programs");
        Refused(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "shop", "installed programs");
        Refused(profile, "shop", "user folder");
        Refused(Path.GetDirectoryName(profile)!, Path.GetFileName(profile), "user folder");
        Refused(_data, "shop", "data folder");
        Refused(_all, "data", "data folder");
        Refused(_all, "source", "source folder");
        Refused(Path.Combine(_source, "bin"), "shop", "source folder");
        Refused(Path.GetDirectoryName(_all)!, Path.GetFileName(_all), "folder");
        Write(Path.Combine(_source, "Shop.csproj"), "x");
        Assert.Contains("source folder", _folder.ProblemOf(_source, "out", _project, Path.Combine(_source, "Shop.csproj")), StringComparison.Ordinal);
        Assert.Null(_folder.ProblemOf(_all, "beside", _project, _source));
        Write(At("file"), "x");
        Refused(_all, "file", "is a file");
        Refused(At("file"), "shop", "is a file");
    }

    [Fact]
    public async Task Links_AreLookedThrough_AndNeverFollowedWhenDeleting()
    {
        Link(At("to-source"), _source);
        Link(At("to-data"), _data);
        Link(At("to-windows"), Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Refused(At("to-source"), "shop", "source folder");
        Refused(Path.Combine(At("to-data"), "deep"), "shop", "data folder");
        Refused(At("to-windows"), "shop", "Windows");
        Refused(_all, "to-source", "is a link");

        // A link to a place that is fine is no problem.
        Directory.CreateDirectory(At("real"));
        Link(At("to-real"), At("real"));
        await _folder.PutAsync(Version("one", ("a", "1")), At("to-real"), "shop", _project, _source);
        Assert.Equal(["a=1"], Files(At("real", "shop")));

        // A link that somebody put into the folder.
        await PutAsync(Version("one", ("a", "1")));
        Write(At("precious", "a"), "x");
        Link(Path.Combine(Shop, "link"), At("precious"));
        await RefusedAsync(Version("two", ("a", "2")), "“link”");

        // And one in what an ended program left.
        string left = Beside(new string('a', 32), "new");
        Directory.CreateDirectory(left);
        Link(Path.Combine(left, "link"), At("precious"));
        Link(Beside(new string('a', 32), "old"), At("precious"));
        JsonNode mark = JsonNode.Parse(File.ReadAllText(Mark))!;
        mark["Works"] = JsonSerializer.SerializeToNode(new[] { new { Id = new string('a', 32), Name = "gone", Computer = Environment.MachineName, Process = 4_000_000, Started = 1L, Done = false } });
        File.SetAttributes(Mark, FileAttributes.Normal);
        File.WriteAllText(Mark, mark.ToJsonString());
        await _folder.PutAsync(Version("three", ("a", "3")), _root, "other", Guid.NewGuid(), _source);
        OnlyTheListIsBeside("other", "shop");
        Assert.Equal(["a=x"], Files(At("precious")));

        // A version may not bring one either.
        string bad = Version("bad", ("a", "1"));
        Link(Path.Combine(bad, "link"), At("precious"));
        await Assert.ThrowsAsync<DeployException>(() => _folder.PutAsync(bad, _root, "bad", Guid.NewGuid(), _source));
        Assert.False(Directory.Exists(Path.Combine(_root, "bad")));
    }

    [Fact]
    public async Task ANetworkFolder_ThatDoesNotAnswer_IsSaidInTime()
    {
        using var never = new ManualResetEventSlim();
        string? asked = null;
        var folder = new PublishFolder(Options) { ReachLimit = TimeSpan.FromMilliseconds(100), IsThere = start => { asked = start; never.Wait(); return true; } };
        Assert.Contains("can't be reached", folder.ProblemOf(@"\\server\share\out", "shop", _project, _source), StringComparison.Ordinal);
        Assert.Equal(@"\\server\share", asked);
        await Assert.ThrowsAsync<DeployException>(() => folder.PutAsync(Version("one", ("a", "1")), @"\\server\share\out", "shop", _project, _source));
        never.Set();
        Assert.Contains("can't be reached", new PublishFolder(Options) { IsThere = _ => false }.ProblemOf(_root, "shop", _project, _source), StringComparison.Ordinal);
    }

    /// <summary>This computer's own share of the drive, which only an administrator's account can open; without it there is nothing to test.</summary>
    [Fact]
    public async Task ANetworkFolder_Works_AndTheProjectIsRecognizedThroughIt()
    {
        string share = $@"\\localhost\{_all[0]}$" + _all[2..];
        if (!Directory.Exists(share))
        {
            return;
        }

        string root = Path.Combine(share, "out");
        await _folder.PutAsync(Version("one", ("a", "1")), root, "shop", _project, _source);
        await _folder.PutAsync(Version("two", ("a", "2")), root, "shop", _project, _source);
        Assert.Equal(["a=2"], Files(Shop));
        Assert.Null(Problem());
        Assert.True(await _folder.RenameAsync(root, "shop", "store", _project));
        OnlyTheListIsBeside("store");
        Assert.True(PublishPlaces.FreeAt(root) > 0);
        Refused(Path.Combine(share, "source"), "shop", "source folder");
        Refused(share, "source", "source folder");
        Refused(share, "data", "data folder");
    }

    [Fact]
    public async Task TooLittleSpace_IsSaidBeforeAnythingIsCopied()
    {
        await PutAsync(Version("one", ("a", "1")));
        var steps = new PublishTestFolder.Lines();
        DeployException failed = await Assert.ThrowsAsync<DeployException>(() => new PublishFolder(Options) { FreeAt = _ => 5 * 1024 * 1024 }.PutAsync(Version("two", ("a", "2")), _root, "shop", _project, _source, steps));
        Assert.Contains("5 MB are free", failed.Message, StringComparison.Ordinal);
        Assert.Empty(steps.All);
        Assert.Equal(["a=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
        Assert.True(PublishPlaces.FreeAt(_root) > 0);
    }

    [Fact]
    public async Task ARename_MovesOnlyWhatMaswaddaFilled()
    {
        Assert.False(await _folder.RenameAsync(_root, "shop", "store", _project));
        Assert.False(Directory.Exists(_root));
        await PutAsync(Version("one", ("a", "1")));
        Directory.CreateDirectory(Path.Combine(_root, "taken"));
        Directory.CreateDirectory(Path.Combine(_root, "mine"));
        Assert.False(await _folder.RenameAsync(_root, "shop", "store", Guid.NewGuid()));
        Assert.False(await _folder.RenameAsync(_root, "shop", "taken", _project));
        Assert.False(await _folder.RenameAsync(_root, "mine", "store", _project));
        Assert.False(await _folder.RenameAsync(_root, @"..\source", "store", _project));

        Assert.True(await _folder.RenameAsync(_root, "shop", "Shop", _project));
        Assert.Contains("Shop", Directory.GetDirectories(_root).Select(Path.GetFileName));
        Assert.True(await _folder.RenameAsync(_root, "Shop", "store", _project));
        Assert.False(Directory.Exists(Shop));
        await _folder.PutAsync(Version("two", ("a", "2")), _root, "store", _project, _source);
        Assert.Equal(["a=2"], Files(Path.Combine(_root, "store")));
        OnlyTheListIsBeside("mine", "store", "taken");
    }

    [Fact]
    public async Task Clearing_DeletesWhatMaswaddaFilled_AndOnlyThat()
    {
        Assert.Null(Look());
        Assert.False(await RemoveAsync());
        await PutAsync(Version("one", ("a", "1"), ("bin/shop.dll", "22")));
        await _folder.PutAsync(Version("api", ("a", "1")), _root, "api", Guid.NewGuid(), _source);
        new FileInfo(Path.Combine(Shop, "a")).IsReadOnly = true;
        Assert.Equal(new ClearableFolder(Shop, 2, 3), Look());

        // Another project's, a file that was changed, one that was added, and a link.
        await StaysAsync("another project", _root, "api");
        string file = Path.Combine(Shop, "bin", "shop.dll");
        DateTime written = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "33");
        await StaysAsync(@"“bin\shop.dll”", _root, "shop");
        File.WriteAllText(file, "22");
        File.SetLastWriteTimeUtc(file, written);
        Write(Path.Combine(Shop, "mine.txt"), "mine");
        await StaysAsync("“mine.txt”", _root, "shop");
        File.Delete(Path.Combine(Shop, "mine.txt"));
        Write(At("precious", "a"), "x");
        Link(Path.Combine(Shop, "assets"), At("precious"));
        await StaysAsync("“assets”", _root, "shop");
        Directory.Delete(Path.Combine(Shop, "assets"));

        Assert.True(await RemoveAsync());
        Assert.Null(Look());
        OnlyTheListIsBeside("api");
        Assert.True(File.Exists(At("precious", "a")));
        await PutAsync(Version("two", ("a", "2"))); // and it can be filled again
        Assert.Equal(["a=2"], Files(Shop));
    }

    [Fact]
    public async Task Clearing_NeverTakesAFolderOfTheUser_TheRoot_OrThroughALink()
    {
        Write(Path.Combine(_root, "mine", "a"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "empty"));
        Write(At("precious", "a"), "x");
        Link(Path.Combine(_root, "link"), At("precious"));
        await PutAsync(Version("one", ("a", "1")));
        await StaysAsync("did not put there", _root, "mine");
        await StaysAsync("link", _root, "link");
        Assert.Null(_folder.Look(_root, "empty", _project, _source));
        await Assert.ThrowsAsync<DeployException>(() => _folder.RemoveAsync(_root, "empty", _project, _source));
        foreach (string name in new[] { "", ".", "..", @"..\precious", @"shop\.", ".maswadda-publish.json" })
        {
            await StaysAsync("", _root, name);
        }

        await StaysAsync("", "shop", "shop");
        File.Delete(Mark); // without the list nothing is known to be Maswadda's
        await StaysAsync("did not put there", _root, "shop");
        Assert.True(File.Exists(At("precious", "a")) && File.Exists(Path.Combine(_root, "mine", "a")) && Directory.Exists(Path.Combine(_root, "empty")) && File.Exists(Path.Combine(Shop, "a")));
    }

    [Fact]
    public async Task Clearing_AFolderInUse_AFailure_ACancelOrARootThatIsAway_LeavesItWhole()
    {
        await PutAsync(Version("one", ("a", "1"), ("bin/shop.dll", "1")));
        var folder = new PublishFolder(Options) { MoveTries = 2 };
        using (File.Open(Path.Combine(Shop, "bin", "shop.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DeployException failed = await Assert.ThrowsAsync<DeployException>(() => folder.RemoveAsync(_root, "shop", _project, _source));
            Assert.Contains(@"Another program uses “bin\shop.dll”. Stop the app or website", failed.Message, StringComparison.Ordinal);
        }

        using var cancel = new CancellationTokenSource();
        var slow = new PublishFolder(Options) { Move = (_, _) => { cancel.Cancel(); throw new IOException("busy"); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.RemoveAsync(_root, "shop", _project, _source, cancel.Token));
        var away = new PublishFolder(Options) { IsThere = _ => false };
        Assert.Contains("can't be reached", away.Look(_root, "shop", _project, _source)!.WhyStays, StringComparison.Ordinal);
        Assert.Contains("can't be reached", (await Assert.ThrowsAsync<DeployException>(() => away.RemoveAsync(_root, "shop", _project, _source))).Message, StringComparison.Ordinal);

        Assert.Equal(["a=1", "bin/shop.dll=1"], Files(Shop));
        OnlyTheListIsBeside("shop");
        Assert.True(await RemoveAsync()); // the list still knows it
        OnlyTheListIsBeside();
    }

    private ClearableFolder? Look() => _folder.Look(_root, "shop", _project, _source);

    private Task<bool> RemoveAsync() => _folder.RemoveAsync(_root, "shop", _project, _source);

    private async Task StaysAsync(string why, string root, string name)
    {
        string? said = _folder.Look(root, name, _project, _source)?.WhyStays;
        Assert.NotNull(said);
        Assert.Contains(why, said, StringComparison.Ordinal);
        Assert.Equal(said, (await Assert.ThrowsAsync<DeployException>(() => _folder.RemoveAsync(root, name, _project, _source))).Message);
    }

    private string Mark => Path.Combine(_root, ".maswadda-publish.json");

    private string At(params string[] parts) => Path.Combine([_all, .. parts]);

    private string Beside(string id, string end) => Path.Combine(_root, $".maswadda-publish-{id}.{end}");

    private string? Problem() => _folder.ProblemOf(_root, "shop", _project, _source);

    private void Refused(string root, string name, string why) => Assert.Contains(why, _folder.ProblemOf(root, name, _project, _source), StringComparison.Ordinal);

    private Task PutAsync(string from, IProgress<string>? steps = null, CancellationToken ct = default) => _folder.PutAsync(from, _root, "shop", _project, _source, steps, ct);

    private async Task RefusedAsync(string from, params string[] why)
    {
        List<string> before = Files(Shop);
        DeployException refused = await Assert.ThrowsAsync<DeployException>(() => PutAsync(from));
        Assert.Equal(Problem(), refused.Message);
        Assert.All(why, w => Assert.Contains(w, refused.Message, StringComparison.Ordinal));
        Assert.Equal(before, Files(Shop));
    }

    private void OnlyTheListIsBeside(params string[] folders) =>
        Assert.Equal([.. folders.Append(".maswadda-publish.json").Order(StringComparer.Ordinal)], Directory.EnumerateFileSystemEntries(_root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));

    private string Version(string name, params (string Path, string Text)[] files)
    {
        string folder = At("versions", name + Guid.NewGuid().ToString("N"));
        foreach ((string path, string text) in files)
        {
            Write(Path.Combine(folder, path), text);
        }

        return folder;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static List<string> Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => $"{Path.GetRelativePath(folder, f).Replace('\\', '/')}={File.ReadAllText(f)}").Order(StringComparer.Ordinal)];

    private void Link(string path, string target)
    {
        _links.Add(path);
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.NotNull(new DirectoryInfo(path).LinkTarget);
    }

    private sealed class Doing(Action<string> what) : IProgress<string>
    {
        public void Report(string value) => what(value);
    }
}
