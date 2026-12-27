using System.IO;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Git;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Git;

/// <summary>What the Git window does with the user's clicks, on throwaway repositories and with a model that notes what it was given.</summary>
public sealed class GitPanelViewModelTests
{
    [Fact]
    public Task Generate_IsAboutTheStagedFilesOnly_AndCommitTakesOnlyThem() => OnUi(async (repo, panel, model) =>
    {
        repo.Write("b.txt", "one\n");
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "two\n");
        repo.Write("b.txt", "two\n");
        await panel.OpenAsync(repo.Path);
        Assert.True(panel.OffersStageAll);
        Assert.False(panel.CommitCommand.CanExecute(null));

        await panel.StageCommand.ExecuteAsync(panel.NotStaged[0]);
        Assert.Equal(["a.txt"], panel.Staged.Select(r => r.Name));
        await panel.GenerateCommand.ExecuteAsync(null);

        Assert.Equal(["a.txt"], model.Asked.Single().Files.Select(f => f.Path));
        Assert.Equal("Change 1 file", panel.Message);
        Assert.Contains("Test-Model", panel.MessageNote, StringComparison.Ordinal);
        Assert.Equal("1", repo.Git("rev-list", "--count", "HEAD").Trim()); // nothing is committed without the click

        Assert.True(panel.OffersCommit);
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.False(panel.ResultIsBad, panel.ResultText);
        Assert.Equal("Change 1 file", repo.Git("log", "-1", "--format=%B").Trim());
        Assert.Equal(["b.txt"], panel.NotStaged.Select(r => r.Name));
        Assert.Empty(panel.Staged);
        Assert.Empty(panel.Message);
    });

    [Fact]
    public Task WithNothingStaged_TheMessageIsAboutAllChanges_AndStageAllIsAClick() => OnUi(async (repo, panel, model) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "two\n");
        repo.Write("new.txt", "new\n");
        await panel.OpenAsync(repo.Path);

        await panel.GenerateCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Asked.Single().Files.Count);
        Assert.Empty(panel.Staged);

        await panel.StageAllCommand.ExecuteAsync(null);
        Assert.Equal(2, panel.Staged.Count);
        await panel.UnstageAllCommand.ExecuteAsync(null);
        Assert.Equal(2, panel.NotStaged.Count);
    });

    [Fact]
    public Task WithoutAModel_TheReasonIsShown_AndTheTypedMessageWorks() => OnUi(async (repo, panel, model) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "two\n");
        await panel.OpenAsync(repo.Path);
        await panel.StageAllCommand.ExecuteAsync(null);
        model.Problem = "Choose a model in Settings.";

        await panel.GenerateCommand.ExecuteAsync(null);
        Assert.Equal("Choose a model in Settings.", panel.MessageNote);
        Assert.Empty(panel.Message);

        panel.Message = "by hand";
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Equal("by hand", repo.Git("log", "-1", "--format=%B").Trim());
    });

    [Fact]
    public Task AMessageTheUserWrote_IsReplacedOnlyAfterAYes() => OnUi(async (repo, panel, model) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "two\n");
        await panel.OpenAsync(repo.Path);
        panel.Message = "mine";

        Task asking = panel.GenerateCommand.ExecuteAsync(null);
        Assert.False(panel.StageAllCommand.CanExecute(null));
        panel.Question!.Cancel.Execute(null);
        await asking;
        Assert.Equal("mine", panel.Message);
        Assert.Empty(model.Asked);

        asking = panel.GenerateCommand.ExecuteAsync(null);
        panel.Question!.Yes.Execute(null);
        await asking;
        Assert.Equal("Change 1 file", panel.Message);
        Assert.Null(panel.Question);
    });

    [Fact]
    public Task AKeyFile_IsStagedOnlyAfterAWarning() => OnUi(async (repo, panel, _) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write(".env", "PASSWORD=x\n");
        repo.Write("a.txt", "two\n");
        await panel.OpenAsync(repo.Path);

        Task staging = panel.StageAllCommand.ExecuteAsync(null);
        await Until(() => panel.Question is not null);
        Assert.Contains(".env", panel.Question!.Text, StringComparison.Ordinal);
        panel.Question.No.Execute(null);
        await staging;
        Assert.Equal(["a.txt"], panel.Staged.Select(r => r.Name));

        staging = panel.StageCommand.ExecuteAsync(panel.NotStaged.Single());
        await Until(() => panel.Question is not null);
        Assert.Null(panel.Question!.NoLabel);
        panel.Question.Cancel.Execute(null);
        await staging;
        Assert.Single(panel.Staged);

        staging = panel.StageCommand.ExecuteAsync(panel.NotStaged.Single());
        await Until(() => panel.Question is not null);
        panel.Question!.Yes.Execute(null);
        await staging;
        Assert.Equal(2, panel.Staged.Count);
    });

    [Fact]
    public Task AFailedCommit_KeepsTheMessage_AndShowsWhatGitSaid() => OnUi(async (repo, panel, _) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write(".git/hooks/pre-commit", "#!/bin/sh\necho 'No commits on Friday'\nexit 1\n");
        repo.Write("a.txt", "two\n");
        await panel.OpenAsync(repo.Path);
        await panel.StageAllCommand.ExecuteAsync(null);
        panel.Message = "second";

        await panel.CommitCommand.ExecuteAsync(null);

        Assert.True(panel.ResultIsBad);
        Assert.Contains("No commits on Friday", panel.ResultText, StringComparison.Ordinal);
        Assert.Equal("second", panel.Message);
        Assert.Single(panel.Staged);
    });

    [Fact]
    public Task ChangesFromOutside_AreShown_AndTheOpenFileStaysOpen() => OnUi(async (repo, panel, _) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "two\n");
        await panel.OpenAsync(repo.Path);
        panel.SelectedNotStaged = panel.NotStaged[0];
        await Until(() => panel.Diff is not null);
        GitDiff diff = panel.Diff!;

        repo.Write("b.txt", "new\n");
        await Until(() => panel.NotStaged.Count == 2);
        await Until(() => panel.SelectedNotStaged?.Name == "a.txt");
        await Task.Delay(300);
        Assert.Same(diff, panel.Diff); // unchanged, so the view does not jump

        repo.Git("add", "a.txt");
        await Until(() => panel.SelectedStaged?.Name == "a.txt"); // followed into the other list

        // Minimized, it waits.
        panel.SetHidden(true);
        repo.Write("c.txt", "new\n");
        await Task.Delay(1500);
        Assert.DoesNotContain(panel.NotStaged, r => r.Name == "c.txt");
        panel.SetHidden(false);
        await Until(() => panel.NotStaged.Any(r => r.Name == "c.txt"));
    });

    [Fact]
    public Task TheHistory_IsReadWhenShown_AndFollowsNewCommits() => OnUi(async (repo, panel, _) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        await panel.OpenAsync(repo.Path);
        Assert.False(panel.History.IsLoaded);

        panel.ShowsHistory = true;
        await Until(() => panel.History.Commits.Count == 1);
        panel.History.Selected = panel.History.Commits[0];
        await Until(() => panel.History.Diff?.Lines.Count > 0);
        Assert.Equal("a.txt", panel.History.SelectedFile!.Name);

        repo.Commit("a.txt", "two\n", "second");
        await Until(() => panel.History.Commits.Count == 2);
        Assert.Equal("first", panel.History.Selected!.Commit.Subject);
        Assert.False(panel.History.HasMore);
    });

    [Fact]
    public Task AnotherFolder_HasItsOwnMessage_AndAPlainFolderSaysWhy() => OnUi(async (repo, panel, _) =>
    {
        await panel.OpenAsync(null);
        Assert.NotNull(panel.ProblemText);
        Assert.False(panel.HasRepository);

        repo.Commit("a.txt", "one\n", "first");
        await panel.OpenAsync(repo.Path);
        Assert.Null(panel.ProblemText);
        Assert.True(panel.IsClean);
        panel.Message = "half a mess";

        using var plain = new GitSandbox(init: false);
        await panel.OpenAsync(plain.Path);
        Assert.Contains("not in a git repository", panel.ProblemText, StringComparison.Ordinal);
        Assert.Empty(panel.Message);

        await panel.OpenAsync(repo.Path);
        Assert.Equal("half a mess", panel.Message);
    });

    [Fact]
    public Task AMerge_OffersItsMessage_AndARebaseCannotBeCommittedHere() => OnUi(async (repo, panel, _) =>
    {
        repo.Commit("a.txt", "one\n", "first");
        repo.Git("switch", "-q", "-c", "other");
        repo.Commit("a.txt", "theirs\n", "theirs");
        repo.Git("switch", "-q", "main");
        repo.Commit("a.txt", "ours\n", "ours");
        repo.TryGit("merge", "other");
        await panel.OpenAsync(repo.Path);
        Assert.Equal("Merge branch 'other'", panel.Message);
        Assert.Contains("conflicts", panel.StateText, StringComparison.Ordinal);
        Assert.False(panel.CommitCommand.CanExecute(null));

        // "Ours" stays: nothing is staged, and the merge can still be finished.
        repo.Write("a.txt", "ours\n");
        await panel.StageCommand.ExecuteAsync(panel.NotStaged.Single());
        Assert.Empty(panel.Staged);
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Equal("Merge branch 'other'", repo.Git("log", "-1", "--format=%s").Trim());

        repo.Git("switch", "-q", "other");
        repo.Commit("a.txt", "again\n", "again");
        Assert.NotEqual(0, repo.TryGit("rebase", "main").Code);
        repo.Write("a.txt", "done\n");
        repo.Git("add", "a.txt");
        await panel.RefreshAsync(true);
        panel.Message = "x";
        Assert.Contains("rebase", panel.StateText, StringComparison.Ordinal);
        Assert.False(panel.CommitCommand.CanExecute(null));
    });

    [Fact]
    public Task ThePalette_AndFolderCardsOnly_OpenIt() => OnUi(async () =>
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        var host = new GitPanelHost(harness.Main, new FolderChangesReader(new Maswadda.App.Validation.ProcessSandboxedCommandRunner(Maswadda.Application.Validation.CommandAllowlist.Default)), new NotingModel(), harness.Bus, harness.Settings);
        await harness.Main.InitializeAsync();
        var pad = await harness.CreatePadAsync("Pad");
        await harness.Main.OpenPadAsync(pad.Id);
        await harness.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Project", textContent: Path.GetTempPath(), filePath: Path.GetTempPath(), originalFileName: "Project", enterEditMode: false);
        await harness.Board.CreateElementAtAsync(CanvasItemType.Text, 400, 0, title: "Note", textContent: "x", enterEditMode: false);

        Assert.Equal("Open Git", Assert.Single(host.CommandEntries()).Title);
        foreach (App.ViewModels.CanvasItemViewModel card in harness.Board.Items)
        {
            var actions = new ActionList();
            host.ContributeCardActions(card, actions, card.Host!.CreateActionContext());
            Assert.Equal(card.IsFolderShortcutCard, actions.Find(GitPanelHost.ActionId) is not null);
        }

        host.Dispose();
    });

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    /// <summary>Runs a test on a thread with a dispatcher, as the window does.</summary>
    private static Task OnUi(Func<GitSandbox, GitPanelViewModel, NotingModel, Task> test) => OnUi(async () =>
    {
        using var repo = new GitSandbox();
        var model = new NotingModel();
        using var panel = new GitPanelViewModel(repo.Repository, repo.Reader, model, new DispatcherBus(Dispatcher.CurrentDispatcher), () => true);
        await test(repo, panel, model);
    });

    private static Task OnUi(Func<Task> test)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            _ = RunAsync();
            Dispatcher.Run();

            async Task RunAsync()
            {
                try
                {
                    await test();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    private sealed class DispatcherBus(Dispatcher dispatcher) : IUiDeliveryBus
    {
        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => dispatcher.InvokeAsync(uiAction).Task;

        public void Post<TMessage>(TMessage message) where TMessage : class => throw new NotSupportedException();

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => throw new NotSupportedException();

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => throw new NotSupportedException();
    }

    private sealed class NotingModel : ICodeHelpPort
    {
        public List<FolderChanges> Asked { get; } = [];

        public string? Problem { get; set; }

        public Task<AiResult<ChangeSummary>> SummarizeChangesAsync(FolderChanges changes, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Asked.Add(changes);
            return Task.FromResult(Problem is null
                ? AiResult<ChangeSummary>.Ok(new ChangeSummary([.. changes.Files.Select(f => (f, "It is different."))], $"Change {changes.Files.Count} file{(changes.Files.Count == 1 ? "" : "s")}", changes.NotRead, "Test-Model"))
                : AiResult<ChangeSummary>.Fail(Problem));
        }

        public Task<AiResult<CodeHelpAnswer>> TranslateAsync(string code, string from, string to, IProgress<string>? preview = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<CodeHelpAnswer>> DrawDiagramAsync(string code, string language, IProgress<string>? preview = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<CodeHelpAnswer>> ImproveAsync(string code, string language, bool docComments, IProgress<string>? preview = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<CodeHelpAnswer>> WriteDocsAsync(DocsRequest request, IProgress<string>? preview = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
