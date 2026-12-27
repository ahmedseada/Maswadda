using Maswadda.App.Actions;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>"What Changed…" (C9): reading git, what the model is asked, and the card. Git runs on throwaway repositories.</summary>
[Trait("Category", "Ai")]
public sealed class WhatChangedTests : IDisposable
{
    private readonly TempFolder _repo = new("MswChanged");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task EveryKindOfChange_IsRead_AndKeysPicturesAndHugeFilesAreOnlyNamed()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        Commit(("a.cs", "class A\n{\n    int x = 1;\n}\n"), ("old.cs", "line one\nline two\nline three\nline four\n"), ("gone.txt", "bye\n"), ("مجلد/ملف.txt", "قديم\n"), ("conf.txt", "Server=x;Password=hunter2secret;\n"));
        _repo.Write("a.cs", "class A\n{\n    int x = 2;\n}\n");
        File.Delete(Path.Combine(_repo.Path, "gone.txt"));
        TestGit.Run(_repo.Path, "mv", "old.cs", "renamed.cs");
        _repo.Write("مجلد/ملف.txt", "جديد\n");
        _repo.Write("new file.txt", "fresh\n");
        _repo.Write(".env", "TOKEN=1\n");
        _repo.Write("conf.txt", "nothing\n"); // the removed line holds a password
        File.WriteAllBytes(Path.Combine(_repo.Path, "pic.png"), [1, 0, 2]);
        _repo.Write("huge.txt", new string('x', 500 * 1024));
        string before = State();

        FolderChanges changes = (await ReadAsync(_repo.Path)).Value!;

        Assert.Equal(before, State()); // nothing staged, committed or written
        Assert.Equal(
            [("a.cs", FileChangeKind.Modified), ("gone.txt", FileChangeKind.Deleted), ("new file.txt", FileChangeKind.Added), ("renamed.cs", FileChangeKind.Renamed), ("مجلد/ملف.txt", FileChangeKind.Modified)],
            changes.Files.Select(f => (f.Path, f.Kind)).OrderBy(f => f.Path, StringComparer.Ordinal));
        FileChange edited = changes.Files.Single(f => f.Path == "a.cs");
        Assert.StartsWith("@@", edited.Text, StringComparison.Ordinal);
        Assert.Contains("-    int x = 1;\n+    int x = 2;", edited.Text, StringComparison.Ordinal);
        Assert.Equal("fresh\n", changes.Files.Single(f => f.Kind == FileChangeKind.Added).Text);
        Assert.Equal(("old.cs", string.Empty), (changes.Files.Single(f => f.Kind == FileChangeKind.Renamed).OldPath, changes.Files.Single(f => f.Kind == FileChangeKind.Renamed).Text));
        Assert.Contains("+جديد", changes.Files.Single(f => f.Path == "مجلد/ملف.txt").Text, StringComparison.Ordinal);
        Assert.Equal([".env", "conf.txt", "huge.txt", "pic.png"], changes.NotRead.Select(n => n.Split(": ")[0]).Order(StringComparer.Ordinal));
        Assert.Contains(changes.NotRead, n => n == "pic.png: not a text file");
        Assert.DoesNotContain("hunter2secret", string.Join('\n', changes.NotRead), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASubfolder_ShowsOnlyItsOwnChanges_WithItsOwnPaths()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        Commit(("top.txt", "1\n"), ("sub/in.txt", "1\n"));
        _repo.Write("top.txt", "2\n");
        _repo.Write("sub/in.txt", "2\n");

        FolderChanges changes = (await ReadAsync(Path.Combine(_repo.Path, "sub"))).Value!;

        Assert.Equal("in.txt", Assert.Single(changes.Files).Path);
        Assert.Contains("+2", changes.Files[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BeforeTheFirstCommit_EveryFileIsNew()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        TestGit.InitRepository(_repo.Path);
        _repo.Write("a.txt", "one\n");
        _repo.Write("b.txt", "two\n");
        TestGit.Run(_repo.Path, "add", "b.txt");

        FolderChanges changes = (await ReadAsync(_repo.Path)).Value!;

        Assert.Equal([("a.txt", "one\n"), ("b.txt", "two\n")], changes.Files.OrderBy(f => f.Path).Select(f => (f.Path, f.Text)));
        Assert.All(changes.Files, f => Assert.Equal(FileChangeKind.Added, f.Kind));
    }

    [Fact]
    public async Task NoRepository_NoChanges_AndNoGit_EachSaySo()
    {
        AiResult<FolderChanges> noGit = await new FolderChangesReader(new NoGit()).ReadAsync(_repo.Path);
        Assert.Contains("Install Git", noGit.Message, StringComparison.Ordinal);
        Assert.Contains("not found", (await ReadAsync(Path.Combine(_repo.Path, "nowhere"))).Message, StringComparison.Ordinal);
        if (!TestGit.IsAvailable)
        {
            return;
        }

        Assert.Contains("not in a git repository", (await ReadAsync(_repo.Path)).Message, StringComparison.Ordinal);
        Commit(("a.txt", "one\n"));
        Assert.Contains("no uncommitted changes", (await ReadAsync(_repo.Path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachFileIsAskedOnce_AndTheCommitMessageComesFromTheSummaries()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat("The number is now 2.\nNothing else.", "```\nFix the number\n\n- Use 2\n```");
        var changes = new FolderChanges(
            [new FileChange("a.cs", FileChangeKind.Modified, "@@ -1 +1 @@\n-1\n+2"), new FileChange("gone.txt", FileChangeKind.Deleted, string.Empty)],
            [".env: environment file (.env) usually holds secrets"]);

        ChangeSummary summary = (await new ScriptedCodeHelp(ai.Context, chat).SummarizeChangesAsync(changes)).Value!;

        Assert.Equal(2, chat.Questions.Count);
        Assert.Contains("-1\n+2", chat.Questions[0].User, StringComparison.Ordinal);
        Assert.StartsWith("File a.cs, changed. The number is now 2. Nothing else.\nFile gone.txt, deleted. \n", chat.Questions[1].User, StringComparison.Ordinal);
        string text = ChangeCardText.Write(summary);
        Assert.Equal(
            "- a.cs (changed): The number is now 2. Nothing else.\n- gone.txt (deleted)\n\nNot covered:\n- .env: environment file (.env) usually holds secrets\n\nCommit message:\nFix the number\n\n- Use 2",
            text);
        Assert.Equal("Fix the number\n\n- Use 2", ChangeCardText.CommitMessageOf(text));
        Assert.Null(ChangeCardText.CommitMessageOf("something else"));
    }

    [Fact]
    public async Task ALongChange_IsReadInParts_WithItsLines_AndWhatIsLeftOutIsNamed()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat("One.", "Two.", "Three.", "Four.", "Add lines") { Room = 600 };
        string change = string.Join('\n', Enumerable.Range(1, 900).Select(i => $"+line {i}"));

        ChangeSummary summary = (await new ScriptedCodeHelp(ai.Context, chat).SummarizeChangesAsync(new FolderChanges([new FileChange("a.txt", FileChangeKind.Modified, change)], []))).Value!;

        Assert.All(chat.PrefillChunks, chunk => Assert.Equal(256, chunk)); // Idrak's own choice filled an 8 GB GPU here

        Assert.Equal("One. Two. Three. Four.", summary.Files[0].Text);
        Assert.Contains("+line 1\n+line 2\n", chat.Questions[0].User, StringComparison.Ordinal);
        Assert.Contains("only the first 4 of", Assert.Single(summary.LeftOut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManySummaries_ThatDoNotFitTheCommitQuestion_AreNamed()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        string sentence = string.Join(' ', Enumerable.Repeat("word", 100));
        var chat = new ScriptedCodeHelp.Chat([.. Enumerable.Repeat(sentence, 8), "Change words"]) { Room = 900 };
        var changes = new FolderChanges([.. Enumerable.Range(1, 8).Select(i => new FileChange($"{i}.txt", FileChangeKind.Added, "text"))], []);

        ChangeSummary summary = (await new ScriptedCodeHelp(ai.Context, chat).SummarizeChangesAsync(changes)).Value!;

        Assert.Equal(8, summary.Files.Count);
        Assert.Matches(@"^The commit message was written from the first \d of 8 files$", Assert.Single(summary.LeftOut));
    }

    [Fact]
    public async Task TheCard_IsLinkedToTheFolder_AndItsCommitMessageCanBeCopied()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        Commit(("a.txt", "1\n"));
        _repo.Write("a.txt", "2\n");
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        Board pad = await harness.CreatePadAsync("Pad");
        await harness.Settings.SaveAsync(harness.Settings.Current with { EnableAiFeatures = true });
        await harness.Main.InitializeAsync();
        await harness.Main.OpenPadAsync(pad.Id);
        await harness.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Project", textContent: _repo.Path, filePath: _repo.Path, originalFileName: "Project", enterEditMode: false);
        var folder = (FolderShortcutElementViewModel)harness.Board.Items.Single();
        var feature = new WhatChanged(new FixedCodeHelp(), Reader(), harness.Items, harness.Board, harness.Clock, harness.Clipboard, new RecordingNotificationCenter());
        var opened = new List<FolderShortcutElementViewModel>();
        var provider = new WhatChangedActions(opened.Add, feature.CopyMessageOf, _ => { });

        ActionsOf(provider, folder).Find(WhatChanged.ActionId)!.Command!.Execute(null);
        var window = new CodeHelpViewModel(feature.For(Assert.Single(opened)), harness.Bus);
        Assert.True(window.StartsAtOnce);
        await window.AskAsync();
        Assert.Null(window.ProblemText);
        Assert.Equal("Copy commit message", window.CopyLabel);
        window.CopyCommand.Execute(null);
        Assert.Equal("Change things", harness.Clipboard.LastSetText);
        window.Answer = window.Answer.Replace("Change things", "My message", StringComparison.Ordinal);
        await window.AcceptCommand.ExecuteAsync();

        App.ViewModels.CanvasItemViewModel card = harness.Board.Items.Single(i => i.ItemType == CanvasItemType.Text);
        Assert.Equal("- a.txt (changed): It is different.\n\nCommit message:\nMy message", card.TextContent);
        Assert.Equal((folder.Id, card.Id), (await harness.ReloadConnectionsAsync(pad.Id)).Select(c => (c.SourceItemId, c.TargetItemId)).Single());
        ActionsOf(provider, card).Find(WhatChangedActions.CopyId)!.Command!.Execute(null);
        Assert.Equal("My message", harness.Clipboard.LastSetText);

        await harness.Board.UndoAsync();
        Assert.Same(folder, Assert.Single(harness.Board.Items));
    }

    private static ActionList ActionsOf(WhatChangedActions provider, App.ViewModels.CanvasItemViewModel card)
    {
        var actions = new ActionList();
        provider.ContributeCardActions(card, actions, card.Host!.CreateActionContext());
        return actions;
    }

    private static FolderChangesReader Reader() => new(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false });

    private static Task<AiResult<FolderChanges>> ReadAsync(string folder) => Reader().ReadAsync(folder);

    private void Commit(params (string Path, string Text)[] files)
    {
        TestGit.InitRepository(_repo.Path);
        foreach ((string path, string text) in files)
        {
            _repo.Write(path, text);
        }

        TestGit.CommitAll(_repo.Path);
    }

    private string State() => TestGit.Run(_repo.Path, "status", "--porcelain").Output + TestGit.Run(_repo.Path, "log", "--oneline").Output;

    private sealed class NoGit : ISandboxedCommandRunner
    {
        public Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default) =>
            Task.FromResult(SandboxRunResult.Refused("'git' was not found on PATH."));
    }
}
