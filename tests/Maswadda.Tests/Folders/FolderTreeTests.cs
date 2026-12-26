using Maswadda.App.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Folders.FolderTestKit;

namespace Maswadda.Tests.Folders;

/// <summary>The folder view without its card: what it lists, going around, changes on the disk, search, and disks that hang.</summary>
public sealed class FolderTreeTests(ITestOutputHelper output) : IDisposable
{
    private readonly TestFolder _folder = TestFolder.Project();

    public void Dispose() => _folder.Dispose();

    private async Task<FolderTreeViewModel> OpenAsync(IFolderDisk? disk = null, string? path = null, TimeSpan? patience = null)
    {
        var tree = new FolderTreeViewModel(path ?? _folder.Path, disk ?? FolderDisk.Instance, patience: patience);
        tree.Activate();
        await UntilAsync(() => !tree.IsLoading, "the folder");
        return tree;
    }

    [Fact]
    public void Folders_AreFirst_ByNameAsInExplorer_WithoutTheNoise() => ElementScreen.OnUi(async () =>
    {
        FolderTreeViewModel tree = await OpenAsync();
        Assert.Equal(["docs", "src", "file2.txt", "file10.txt", "readme.md"], tree.Rows.Shown());
        Assert.Equal(3, tree.HiddenCount);

        tree.ShowHidden = true;
        await UntilAsync(() => tree.HiddenCount == 0, "the hidden ones");
        Assert.Equal(["bin", "docs", "node_modules", "src", "file2.txt", "file10.txt", "readme.md", "secret.ini"], tree.Rows.Shown());
        tree.Deactivate();
    });

    [Fact]
    public void AFolder_IsReadOnlyWhenItIsOpened_AndOpensInPlace() => ElementScreen.OnUi(async () =>
    {
        using var disk = new HangingDisk { Hangs = false };
        FolderTreeViewModel tree = await OpenAsync(disk);
        Assert.Equal(1, disk.Calls);
        tree.Toggle(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "App"), "src");
        tree.Toggle(tree.Row("App"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Program.cs"), "App");
        Assert.Equal(["docs", "src >", " App >", "  Greeting.cs", "  Program.cs", " Core", "file2.txt", "file10.txt", "readme.md"], tree.Rows.Shown());
        Assert.Equal(3, disk.Calls);

        // Closing keeps what was open inside, and a selected row in it is not lost out of sight.
        tree.Selected = tree.Row("Program.cs");
        FolderRow src = tree.Row("src");
        tree.Toggle(src);
        Assert.Same(src, tree.Selected);
        Assert.Equal(5, tree.Rows.Count);
        tree.Toggle(src);
        Assert.Equal(9, tree.Rows.Count);
        tree.Deactivate();
    });

    [Fact]
    public void ADoubleClick_BrowsesIntoTheFolder_BackUpAndRoot_NeverAboveIt() => ElementScreen.OnUi(async () =>
    {
        FolderTreeViewModel tree = await OpenAsync();
        Assert.False(tree.UpCommand.CanExecute(null));
        Assert.False(tree.BackCommand.CanExecute(null));
        tree.Up();
        Assert.Same(tree.Root, tree.Current);

        await tree.OpenAsync(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Count == 2, "src");
        Assert.Null(tree.Between);
        await tree.OpenAsync(tree.Row("App"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Program.cs"), "App");
        Assert.Equal(["Greeting.cs", "Program.cs"], tree.Rows.Shown());
        Assert.Equal(_folder.At("src"), tree.Between);

        tree.UpCommand.Execute(null);
        Assert.Equal("src", tree.Current.Name);
        Assert.Equal("App", tree.Selected?.Name);
        tree.BackCommand.Execute(null);
        Assert.Equal("App", tree.Current.Name);
        tree.RootCommand.Execute(null);
        Assert.Same(tree.Root, tree.Current);
        Assert.False(tree.UpCommand.CanExecute(null));
        tree.Deactivate();
    });

    [Fact]
    public void ChangesOnTheDisk_Show_AndTheOpenAndTheSelectedStay() => ElementScreen.OnUi(async () =>
    {
        FolderTreeViewModel tree = await OpenAsync();
        tree.Toggle(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Core"), "src");
        FolderRow readme = tree.Row("readme.md");
        tree.Selected = readme;

        _folder.Write("src/Web/new.txt", "x");
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Web"), "the new folder in an open one");
        File.Delete(_folder.At("file2.txt"));
        await UntilAsync(() => tree.Rows.All(r => r.Name != "file2.txt"), "the deleted file");
        Assert.Equal(["docs", "src >", " App", " Core", " Web", "file10.txt", "readme.md"], tree.Rows.Shown());
        Assert.Same(readme, tree.Selected);
        Assert.Same(readme, tree.Row("readme.md"));

        // The folder itself goes, and comes back.
        tree.Deactivate();
        string away = _folder.Path + "_away";
        Directory.Move(_folder.Path, away);
        tree.Activate();
        await UntilAsync(() => tree.Problem is not null, "the folder being gone");
        Assert.Equal("This folder is not there: it was moved, renamed or deleted.", tree.Problem);
        Assert.Empty(tree.Rows);
        Directory.Move(away, _folder.Path);
        await tree.RefreshAsync();
        Assert.Null(tree.Problem);
        Assert.Equal(7, tree.Rows.Count);
        tree.Deactivate();
    });

    [Fact]
    public void OffTheScreen_NothingIsRead() => ElementScreen.OnUi(async () =>
    {
        using var disk = new HangingDisk { Hangs = false };
        FolderTreeViewModel tree = await OpenAsync(disk);
        await Task.Delay(300);
        tree.Deactivate();
        int calls = disk.Calls;
        _folder.Write("late.txt", "x");
        await Task.Delay(1200);
        await tree.RefreshAsync();
        Assert.Equal(calls, disk.Calls);
        tree.Activate();
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "late.txt"), "the file made meanwhile");
        tree.Deactivate();
    });

    [Fact]
    public void ManyChanges_AreOneRefreshWithAPauseBetween() => ElementScreen.OnUi(async () =>
    {
        using var disk = new HangingDisk { Hangs = false };
        long begin = System.Diagnostics.Stopwatch.GetTimestamp();
        FolderTreeViewModel tree = await OpenAsync(disk);
        for (int i = 0; i < 40; i++)
        {
            _folder.Write($"burst{i}.txt", "x");
            await Task.Delay(50);
        }

        await UntilAsync(() => tree.Rows.Any(r => r.Name == "burst39.txt"), "the last one");
        int pauses = (int)(System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalSeconds / 2);
        Assert.InRange(disk.Calls, 2, 2 + pauses); // the first look, one report, and one more after each pause of two seconds

        // Work inside a folder that is not open is none of the list's business.
        await Task.Delay(700);
        int calls = disk.Calls;
        _folder.Write("docs/more.md", "x");
        await Task.Delay(3000);
        Assert.InRange(disk.Calls, calls, calls + 1);
        tree.Deactivate();
    });

    [Fact]
    public void AFolderThatCannotBeRead_SaysWhyInOneLine() => ElementScreen.OnUi(async () =>
    {
        string denied = _folder.DenyReading("locked");
        _folder.Link("loop", _folder.Path);
        FolderTreeViewModel tree = await OpenAsync();
        foreach (string name in new[] { "locked", "loop" })
        {
            tree.Toggle(tree.Row(name));
            await UntilAsync(() => tree.Rows.All(r => r.Kind != FolderRowKind.Loading), name);
        }

        Assert.Equal(["docs", "locked >", " (You have no access to this folder.)", "loop >", " (A link back to a folder above it.)", "src", "file2.txt", "file10.txt", "readme.md"], tree.Rows.Shown());
        tree.Deactivate();

        foreach ((string path, string problem) in new[]
                 {
                     (denied, "You have no access to this folder."),
                     (_folder.At("gone"), "This folder is not there: it was moved, renamed or deleted."),
                     (_folder.At("readme.md"), "This folder is not there: it was moved, renamed or deleted."),
                     (MissingDrive() + @"\Work", $"{MissingDrive()} is not connected."),
                     ("Work", "This is not the full path of a folder."),
                     ("C:\\a\0b", "Windows can't read this folder now.")
                 })
        {
            FolderTreeViewModel wrong = await OpenAsync(path: path);
            Assert.Equal(problem, wrong.Problem);
            Assert.Empty(wrong.Rows);
            wrong.Deactivate();
        }
    });

    [Fact]
    public void Search_FindsNamesBelow_WithWhereTheyAre_AndClosingItShowsTheTreeAsItWas() => ElementScreen.OnUi(async () =>
    {
        _folder.Link("loop", _folder.Path);
        FolderTreeViewModel tree = await OpenAsync();
        tree.Toggle(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Core"), "src");
        string[] before = tree.Rows.Shown();
        tree.IsSearchOpen = true;
        Assert.False(tree.IsFinding);
        tree.Query = "gre";
        tree.Query = "RE"; // the next letters end the search before
        await UntilAsync(() => tree.SearchState == "3 found", "the results");
        Assert.Equal(["readme.md", @"Greeting.cs|src\App", @"Core|src"], tree.Results.OrderBy(r => r.Text.Length == 0 ? 0 : r.Name[0] == 'G' ? 1 : 2).Select(r => r.Text.Length == 0 ? r.Name : $"{r.Name}|{r.Text}"));
        Assert.Equal(before, tree.Rows.Shown());

        tree.Query = "index";
        await UntilAsync(() => tree.SearchState == "Nothing found", "no result in the noise");
        tree.ShowHidden = true;
        await UntilAsync(() => tree.SearchState == "1 found", "the result in the noise");
        tree.ShowHidden = false;

        // A folder that was found opens at its place.
        tree.Query = "app";
        await UntilAsync(() => tree.Results.Count == 1 && tree.SearchState == "1 found", "App");
        await tree.OpenAsync(tree.Results[0]);
        Assert.False(tree.IsSearchOpen);
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Program.cs"), "App");
        Assert.Equal(_folder.At("src"), tree.Current.Parent?.Path);
        tree.Up();
        tree.Up();
        await UntilAsync(() => tree.Rows.Shown().SequenceEqual(before), "the tree as it was");
        tree.Deactivate();
    });

    [Fact]
    public void Search_StopsAtItsLimit() => ElementScreen.OnUi(async () =>
    {
        for (int i = 0; i < 260; i++)
        {
            _folder.Write($"many/item{i}.txt", "x");
        }

        FolderTreeViewModel tree = await OpenAsync();
        tree.IsSearchOpen = true;
        tree.Query = "item";
        await UntilAsync(() => tree.SearchState == "The first 200", "the limit");
        Assert.Equal(200, tree.Results.Count);
        tree.IsSearchOpen = false;
        Assert.Empty(tree.Results);
        Assert.Equal(string.Empty, tree.Query);
        tree.Deactivate();
    });

    /// <summary>A drive that never answers: the window stays free, the card says so, and it is well again when the drive is.</summary>
    [Fact]
    [RunsAlone]
    public void ADiskThatHangs_NeverHoldsUpTheWindow() => ElementScreen.OnUi(async () =>
    {
        using var disk = new HangingDisk { Hangs = false, Window = Thread.CurrentThread };
        using var pause = new WindowPause();
        TimeSpan patience = TimeSpan.FromMilliseconds(400);
        FolderTreeViewModel tree = await OpenAsync(disk, patience: patience);
        FolderRow src = tree.Row("src");

        disk.Hangs = true;
        await tree.RefreshAsync();
        Assert.StartsWith("The folder does not answer.", tree.Notice?.Text);
        Assert.Equal(5, tree.Rows.Count); // what was known stays

        tree.Toggle(src);
        await UntilAsync(() => tree.Rows.Any(r => r.Text.StartsWith("The folder does not answer.", StringComparison.Ordinal)), "the open folder");
        await tree.OpenAsync(tree.Row("docs"));
        await UntilAsync(() => tree.Problem is not null, "the browsed folder");
        Assert.StartsWith("The folder does not answer.", tree.Problem);
        tree.Up();

        tree.IsSearchOpen = true;
        tree.Query = "read";
        await UntilAsync(() => tree.SearchState.StartsWith("The folder does not answer.", StringComparison.Ordinal), "the search");
        int calls = disk.Calls;
        tree.Query = "readm";
        await Task.Delay(1000);
        Assert.Equal(calls, disk.Calls); // no second search waits for the same disk
        tree.IsSearchOpen = false;
        tree.Deactivate(); // returns at once, too

        output.WriteLine($"Longest pause of the window's thread: {pause.Longest.TotalMilliseconds:N0} ms");
        Assert.True(pause.Longest < TimeSpan.FromMilliseconds(300), pause.Longest.ToString());

        disk.Hangs = false;
        disk.Dispose();
        tree.Activate();
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "App"), "everything again");
        Assert.Null(tree.Problem);
        tree.Deactivate();
    });

    private static string MissingDrive()
    {
        HashSet<char> used = [.. DriveInfo.GetDrives().Select(d => d.Name[0])];
        return "ZYXWVUTSRQPONMLKJIHGFE".First(c => !used.Contains(c)) + ":";
    }
}
