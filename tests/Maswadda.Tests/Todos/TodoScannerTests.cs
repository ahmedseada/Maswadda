using System.Text;
using Maswadda.App.Validation;
using Maswadda.Application.Elements;
using Maswadda.Application.Todos;
using Maswadda.Application.Validation;
using Maswadda.Tests.Git;
using Xunit;

namespace Maswadda.Tests.Todos;

/// <summary>What is found and where, what is left out, and that nothing in the folder changes.</summary>
public sealed class TodoScannerTests
{
    private static readonly TodoScanner Scanner = new(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false });

    [Fact]
    public void WholeWords_AreFound_WithTheirLine_AndNothingInsideAWord()
    {
        IReadOnlyList<TodoHit> hits = new TodoWords(TodoWords.Default).Find(
            "int TODOS = 1;\r\n// TODO: first\r// todo small\n/* FIXME second */\nMY_TODO_LIST TODO2 HACKER مTODO\n<!-- HACK -->\n\n#TODO(ann) last TODO FIXME\u2028same line\n  //TODO");
        Assert.Equal(
            [new(2, "TODO", "TODO: first"), new(4, "FIXME", "FIXME second"), new(6, "HACK", "HACK"), new(8, "TODO", "TODO(ann) last TODO FIXME same line"), new TodoHit(9, "TODO", "TODO")],
            hits);
    }

    [Fact]
    public void HiddenCharacters_AndVeryLongLines_AreMadeSafe()
    {
        TodoHit hit = Assert.Single(new TodoWords(["TODO"]).Find("x TODO a\u202Eb\u0007c " + new string('y', 500_000)));
        Assert.StartsWith("TODO abc", hit.Text, StringComparison.Ordinal);
        Assert.True(hit.Text.Length <= TodoWords.MaxText);
    }

    [Fact]
    public void OwnWords_AreTakenAsWritten()
    {
        Assert.Equal(["TODO", "LATER", "@later", "ملاحظة", "a.*"], TodoWords.Parse(" TODO, LATER;@later ,, TODO ملاحظة،a.*"));
        Assert.Empty(TodoWords.Clean(["", "two words", new string('x', 41), "a\u202Eb", null!]));
        Assert.Equal(TodoWords.MaxWords, TodoWords.Clean(Enumerable.Range(0, 99).Select(i => $"w{i}")).Count);
        Assert.Equal([1, 3, 4], new TodoWords(["@later", "ملاحظة", "a.*"]).Find("x@later\nabc\n# ملاحظة: هنا\na.*b\nالملاحظة").Select(h => h.Line));
        Assert.Empty(new TodoWords([]).Find("TODO"));
    }

    [Fact]
    public async Task GitSaysWhatIsIgnored_AlsoInARepositoryInside()
    {
        using var git = new GitSandbox();
        Fill(git);
        git.Write("tracked.log", "TODO tracked although ignored");
        git.Git("add", "-f", "tracked.log");
        git.Write("inner/.gitignore", "secret.txt");
        git.Write("inner/secret.txt", "TODO no");
        git.Write("inner/code.cs", "// TODO inner");
        git.Write("inner/bin/x.cs", "// TODO no");
        Directory.CreateDirectory(Path.Combine(git.Path, "inner", ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(git.Path, "inner", ".git", "refs"));
        git.Write("inner/.git/HEAD", "ref: refs/heads/main\n");
        Dictionary<string, DateTime> before = Files(git.Path);
        (List<TodoFile> found, TodoEnd end) = await ScanAsync(git.Path);
        Assert.Equal(["a file with اسم.txt", "inner/code.cs", "src/a.cs", "src/b.cs", "tracked.log", "utf16.txt"], found.Select(f => f.Path));
        Assert.Equal([1, 3], found.Single(f => f.Path == "src/a.cs").Hits.Select(h => h.Line));
        Assert.Contains("larger than", end.Notice, StringComparison.Ordinal);
        Assert.Equal(before, Files(git.Path));

        // A folder that the repository ignores, chosen by the user.
        (found, _) = await ScanAsync(Path.Combine(git.Path, "logs"));
        Assert.Equal(["deep.txt"], found.Select(f => f.Path));
    }

    [Fact]
    public async Task WithoutARepository_TheGitignoreCounts_AndNothingIsLeftInTheTempFolder()
    {
        using var folder = new GitSandbox(init: false);
        Fill(folder);
        (List<TodoFile> found, _) = await ScanAsync(folder.Path);
        Assert.Equal(["a file with اسم.txt", "src/a.cs", "src/b.cs", "utf16.txt"], found.Select(f => f.Path));
        Assert.False(Directory.Exists(Path.Combine(folder.Path, ".git")));
    }

    [Fact]
    public async Task WithoutGit_TheUsualFoldersAreLeftOut_AndItIsSaid()
    {
        using var folder = new GitSandbox(init: false);
        Fill(folder);
        List<TodoFile> found = [];
        TodoEnd end = await new TodoScanner(new NoGit()).ScanAsync(folder.Path, TodoWords.Default, found.Add);
        Assert.Equal(["a file with اسم.txt", "logs/deep.txt", "src/a.cs", "src/b.cs", "utf16.txt"], found.Select(f => f.Path));
        Assert.Contains(".gitignore was not read", end.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFoldersOwnGitSetup_RunsNothing()
    {
        using var git = new GitSandbox();
        git.Write("a.cs", "// TODO one");
        string proof = Path.Combine(git.Path, "ran.txt").Replace('\\', '/');
        git.Git("config", "core.fsmonitor", $"echo x > '{proof}'; false");
        (List<TodoFile> found, _) = await ScanAsync(git.Path);
        Assert.Equal(["a.cs"], found.Select(f => f.Path));
        Assert.False(File.Exists(proof));
    }

    [Fact]
    public async Task TooManyHits_AreCut_AndACancelledSearchEnds()
    {
        using var folder = new GitSandbox(init: false);
        for (int i = 0; i < 12; i++)
        {
            folder.Write($"f{i:00}.txt", string.Concat(Enumerable.Repeat("TODO x\n", 1_000)));
        }

        (List<TodoFile> found, TodoEnd end) = await ScanAsync(folder.Path);
        Assert.Equal(TodoScanner.MaxHits, found.Sum(f => f.Hits.Count));
        Assert.Contains("Only the first", end.Notice, StringComparison.Ordinal);

        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scanner.ScanAsync(folder.Path, TodoWords.Default, _ => stop.Cancel(), ct: stop.Token));
        Assert.Contains("not there", (await Scanner.ScanAsync(Path.Combine(folder.Path, "gone"), TodoWords.Default, _ => { })).Notice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"folder":"\\\\server\\share"}""")]
    [InlineData("""{"folder":"C:\\a\"b","words":[null,"a b",""]}""")]
    [InlineData("""{"folder":7}""")]
    [InlineData("not json")]
    public void StoredText_FromElsewhere_NamesNoOtherComputer(string stored)
    {
        TodoFinderElementCore core = TodoFinderElementCore.Load(stored);
        Assert.Null(core.Data.Folder);
        Assert.Equal(TodoWords.Default, core.Words);
        Assert.Equal(string.Empty, core.ToPlainText());
    }

    private static void Fill(GitSandbox folder)
    {
        folder.Write(".gitignore", "*.log\nlogs/\n");
        folder.Write("src/a.cs", "// TODO one\nint x;\n// HACK two");
        folder.Write("src/b.cs", "FIXME");
        folder.Write("src/clean.cs", "int todoList; // nothing");
        folder.Write("a file with اسم.txt", "TODO three");
        folder.Write("debug.log", string.Empty);
        folder.Write("logs/deep.txt", "TODO ignored");
        folder.Write("bin/out.cs", "// TODO no");
        folder.Write("web/node_modules/p/i.js", "// TODO no");
        folder.Write("obj/x.cs", "// TODO no");
        folder.Write("picture.bin", "\0\0TODO");
        folder.Write("big.txt", "TODO\n" + new string('x', (int)TodoScanner.MaxFileBytes));
        File.WriteAllText(Path.Combine(folder.Path, "utf16.txt"), "TODO wide", Encoding.Unicode);
    }

    private static Dictionary<string, DateTime> Files(string folder) =>
        Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc);

    private static async Task<(List<TodoFile> Found, TodoEnd End)> ScanAsync(string folder)
    {
        List<TodoFile> found = [];
        TodoEnd end = await Scanner.ScanAsync(folder, TodoWords.Default, found.Add).WaitAsync(TimeSpan.FromSeconds(60));
        return (found, end);
    }

    private sealed class NoGit : ISandboxedCommandRunner
    {
        public Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default) => Task.FromResult(SandboxRunResult.Refused("no git"));
    }
}
