using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.ClaudeCode;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.TestWriting;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.StagedWriting;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.CodeCheck;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Workspaces;
using Maswadda.Tests.CodeCheck;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.ProjectFolders;

/// <summary>The project folder linked to a pad: saving it, showing it, and the order in which every feature picks a folder.</summary>
[Trait("Category", "Presentation")]
public sealed class PadProjectFolderTests : IDisposable
{
    private const string Missing = @"Z:\missing\folder";

    private readonly TempFolder _root = new("MswPadFolder");
    private readonly string _own;
    private readonly string _pad;
    private readonly string _other;
    private readonly string _last;

    public PadProjectFolderTests()
    {
        string Make(string name) => Directory.CreateDirectory(Path.Combine(_root.Path, name)).FullName;
        (_own, _pad, _other, _last) = (Make("own"), Make("pad"), Make("other"), Make("last"));
    }

    public void Dispose() => _root.Dispose();

    // ------------------------------------------------------------------ saving

    [Fact]
    public async Task Link_IsSavedWithThePad_KeepsItsOtherFields_SurvivesARestart_AndUnlinks()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Work");
        await h.Workspace.SetCanvasBackgroundAsync(pad.Id, "GraphPaper");
        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(pad.Id);

        await h.Board.SetProjectFolderAsync(pad.Id, _pad);
        await h.Workspace.RenameBoardAsync(pad.Id, "Renamed"); // other edits keep the link
        Board saved = await h.ReloadAsync(pad.Id);
        Assert.Equal((_pad, "GraphPaper", "Renamed"), (saved.ProjectFolder, saved.CanvasBackgroundStyle, saved.Title));

        MainViewModel restarted = h.CreateAnotherMainViewModel();
        await restarted.InitializeAsync();
        await restarted.ShowPadAsync(pad.Id);
        Assert.Equal(_pad, restarted.Board.ProjectFolder);
        Assert.Equal("pad", restarted.ProjectFolder.Name);

        await ((AsyncRelayCommand)h.Main.ProjectFolder.UnlinkCommand).ExecuteAsync();
        Assert.Null((await h.ReloadAsync(pad.Id)).ProjectFolder);
        Assert.False(h.Main.ProjectFolder.HasFolder);
        Assert.False(h.Main.ProjectFolder.UnlinkCommand.CanExecute(null));
        Assert.True(Directory.Exists(_pad));
    }

    [Fact]
    public async Task Migration_AddsTheColumnToAnEarlierDatabase_AndKeepsItsPads()
    {
        string data = Path.Combine(_root.Path, "Data");
        Board pad = Board.Create("Old pad", "text", DateTimeOffset.UtcNow, canvasBackgroundStyle: "Lined");
        string database;
        await using (ServiceProvider first = Services(data))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            await first.GetRequiredService<Maswadda.Application.Ports.IBoardRepository>().SaveAsync(pad);
        }

        // The database as version 7 left it.
        await ExecuteAsync(database, "ALTER TABLE boards DROP COLUMN project_folder; DELETE FROM schema_migrations WHERE version = 8;");
        Assert.Equal(0L, await ExecuteAsync(database, ColumnCount));

        for (int start = 0; start < 2; start++) // the second start changes nothing
        {
            await using ServiceProvider services = Services(data);
            await services.InitializeMaswaddaStorageAsync();
            var boards = services.GetRequiredService<Maswadda.Application.Ports.IBoardRepository>();
            Board old = (await boards.GetByIdAsync(pad.Id))!;
            Assert.Equal(("Old pad", "text", "Lined"), (old.Title, old.Description, old.CanvasBackgroundStyle));
            Assert.Equal(start == 0 ? null : _pad, old.ProjectFolder);
            await boards.SetProjectFolderAsync(pad.Id, _pad, DateTimeOffset.UtcNow);
        }

        Assert.Equal(1L, await ExecuteAsync(database, ColumnCount));
        Assert.Equal(1L, await ExecuteAsync(database, "SELECT COUNT(*) FROM schema_migrations WHERE version = 8;"));
    }

    // ------------------------------------------------------------------ setting and showing it

    [Fact]
    public async Task TypedPath_LinksAFolder_AndRefusesWebAddressesFilesAndMissingFolders()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        PadProjectFolderViewModel vm = h.Main.ProjectFolder;
        string file = _root.Write("file.txt", "x");
        async Task<string?> Try(string text)
        {
            vm.TypedPath = text;
            await ((AsyncRelayCommand)vm.LinkTypedCommand).ExecuteAsync();
            return vm.Problem;
        }

        foreach (string address in new[] { "https://github.com/owner/repo.git", "git@github.com:owner/repo.git", "ssh://git@host/repo", "github.com/owner/repo" })
        {
            Assert.Equal(ProjectFolderText.WebAddressProblem, await Try(address));
        }

        Assert.Contains("not found", await Try(Missing));
        Assert.Contains("file", await Try(file));
        Assert.Contains("full path", await Try(@"src\app"));
        Assert.Null(h.Board.ProjectFolder);

        Assert.Null(await Try($"\"{_pad}\\\""));
        Assert.Equal(_pad, h.Board.ProjectFolder);
        Assert.Equal(string.Empty, vm.TypedPath);
        Assert.Null(await Try(new Uri(_other).AbsoluteUri));
        Assert.Equal(_other, h.Board.ProjectFolder);
    }

    [Fact]
    public async Task Sign_ShowsTheNameAndBranch_AndAMissingFolderKeepsItsLinkButIsNotUsed()
    {
        Directory.CreateDirectory(Path.Combine(_pad, ".git"));
        File.WriteAllText(Path.Combine(_pad, ".git", "HEAD"), "ref: refs/heads/feature/x\n");
        await using PadWorkspaceHarness h = await OpenPadAsync();
        PadProjectFolderViewModel vm = h.Main.ProjectFolder;
        Assert.False(vm.HasFolder);

        await h.Board.SetProjectFolderAsync(h.Board.ActiveBoard!.Id, _pad);
        await vm.LastRead;
        Assert.Equal(("pad", "feature/x", false), (vm.Name, vm.Branch, vm.IsMissing));
        Assert.Contains(_pad, vm.ToolTip);
        vm.OpenCommand.Execute(null);
        await Eventually.TrueAsync(() => h.Shell.OpenedPaths.Count > 0);
        Assert.Equal([_pad], h.Shell.OpenedPaths);

        Directory.Delete(_pad, recursive: true);
        vm.Refresh();
        await vm.LastRead;
        Assert.True(vm.IsMissing);
        Assert.Null(vm.Branch);
        Assert.Contains("not found", vm.ToolTip);
        Assert.Equal(_pad, (await h.ReloadAsync(h.Board.ActiveBoard!.Id)).ProjectFolder);
        Assert.Null(ProjectFolderOrder.PadFolder(h.Board));
        Assert.False(vm.OpenCommand.CanExecute(null));
        Assert.True(vm.ChooseCommand.CanExecute(null));
    }

    [Fact]
    public async Task SidebarMenuAndPalette_LinkTheRightPad_AndStayShort()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        Board second = await h.CreatePadAsync("Second");
        await h.Main.InitializeAsync();
        Guid open = h.Board.ActiveBoard!.Id;
        Guid other = open == second.Id ? h.Main.Boards.First(b => b.Id != second.Id).Id : second.Id;
        SidebarAction Entry(Guid pad) => Assert.Single(h.Main.GetPadMenu(h.Row(h.Main.UngroupedSection, pad)), a => a.Label.Contains("project folder", StringComparison.Ordinal));
        Assert.True(h.Main.GetPadMenu(h.Row(h.Main.UngroupedSection, open)).Count(a => !ReferenceEquals(a, SidebarAction.Separator)) <= 11);
        Assert.Equal("Link project folder…", Entry(other).Label);

        h.Main.ProjectFolder.PickFolder = (_, _) => _other;
        await ((AsyncRelayCommand)Entry(other).Command!).ExecuteAsync(Entry(other).Parameter);
        Assert.Equal(_other, (await h.ReloadAsync(other)).ProjectFolder);
        Assert.Null(h.Board.ProjectFolder); // the open pad is another one
        Assert.Equal("Change project folder…", Entry(other).Label);

        string[] Palette() => h.Main.BuildCommandActions().Select(a => a.Id).Where(id => id.EndsWith("Folder", StringComparison.Ordinal) && id != "pad.newFolder").ToArray();
        Assert.Equal(["pad.linkFolder"], Palette());
        h.Main.ProjectFolder.PickFolder = (_, _) => _pad;
        await ((AsyncRelayCommand)h.Main.ProjectFolder.ChooseCommand).ExecuteAsync();
        Assert.Equal(["pad.linkFolder", "pad.openFolder", "pad.unlinkFolder"], Palette());
        Assert.Equal("Change project folder…", Entry(open).Label);

        // Each pad has its own folder.
        await h.Main.ShowPadAsync(other);
        Assert.Equal(_other, ProjectFolderOrder.PadFolder(h.Board));
        await h.Main.ShowPadAsync(open);
        Assert.Equal(_pad, ProjectFolderOrder.PadFolder(h.Board));

        h.Main.ProjectFolder.PickFolder = (_, _) => null; // cancelled
        await ((AsyncRelayCommand)h.Main.ProjectFolder.ChooseCommand).ExecuteAsync();
        Assert.Equal(_pad, h.Board.ProjectFolder);
    }

    // ------------------------------------------------------------------ the order, in every feature

    [Fact]
    public async Task ClaudeCode_StartsWithTheCardsFolder_ThenThePads_ThenTheLastUsed()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        (CanvasItemViewModel linked, CanvasItemViewModel plain, CanvasItemViewModel tasks) = await CardsAsync(h.Board);
        IReadOnlyList<string> Folders(params CanvasItemViewModel[] cards) => SendToClaudeCodeHost.KnownFolders(h.Board, cards, _last, [_last, Missing]);

        Assert.Equal([_last, _own, _other], Folders(plain)); // no pad folder: as before
        await LinkAsync(h, _pad);
        Assert.Equal([_pad, _last, _own, _other], Folders(plain));
        Assert.Equal([_own, _pad, _last, _other], Folders(linked));
        Assert.Equal(_own, Folders(plain, linked)[0]);

        // One task uses the folder of its list card.
        CanvasItemViewModel? sentFrom = null;
        var provider = new SendTaskToClaudeCodeActions((_, card, _) => sentFrom = card);
        var list = (TaskListElementViewModel)tasks;
        Assert.Single(provider.GetRowActions(list, list.Rows[0])).TryExecute();
        Assert.Same(tasks, sentFrom);
        Assert.Equal(_pad, Folders(sentFrom!)[0]);
        await h.Board.ConnectCardsAsync(tasks, h.Board.Items.Single(i => i.Title == "Other"));
        Assert.Equal(_other, Folders(sentFrom!)[0]);

        await LinkAsync(h, Missing);
        Assert.Equal(_last, Folders(plain)[0]);
    }

    [Fact]
    public async Task Writers_UseTheSameOrder_AndTheDraftCanStillBeChosen()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        (CanvasItemViewModel linked, CanvasItemViewModel plain, _) = await CardsAsync(h.Board);
        Assert.Null(StagedWriterHost.FoldersFor(h.Board, plain).Default); // two Folder cards, none connected: as before
        await LinkAsync(h, _pad);
        Assert.Equal(_pad, StagedWriterHost.FoldersFor(h.Board, plain).Default);
        Assert.Equal(_own, StagedWriterHost.FoldersFor(h.Board, linked).Default);

        var sandbox = new ProcessSandboxedCommandRunner(Maswadda.Application.Validation.CommandAllowlist.Default) { RunsAtLowPriority = false };
        var workspaces = new IsolatedWorkspaceFactory(sandbox, Path.Combine(_root.Path, "ws"));
        var model = new QueuedCodeModel();
        using var terminals = Terminals();
        using var window = new StagedChangesViewModel(new StagedWriterServices(
            new StagedWriterExecutor(workspaces, model), model, new ClaudeCodeReviewLauncher(terminals, _ => null, ClaudeReviewLauncherTests.Fast), terminals,
            new DialogViewModel(h.Bus), new ClaudeReviewLauncherTests.SilentNotifications(), h.Clipboard, h.Shell, new BoardStagedWriterBridge(h.Board), null, workspaces));
        CodeTaskPacket Packet(CanvasItemViewModel card)
        {
            (IReadOnlyList<string> folders, string? chosen) = StagedWriterHost.FoldersFor(h.Board, card);
            return new CodeTaskPacketBuilder(new LinkedFolderFileReader()).Build(
                new CodeTaskBuildRequest([CheckerCardSources.ToSource(card)!], folders, CodeTaskOrigin.SelectedCards, "Pad", chosen));
        }

        window.LoadRequest(new StagedWriterRequest(Packet(plain)));
        Assert.Equal((_pad, "This pad's folder", false), (window.TargetFolder, window.SelectedFolderChoice?.Title, window.IsUsingDraft));
        window.SelectedFolderChoice = window.FolderChoices.Single(c => ReferenceEquals(c, FolderChoice.Draft));
        await window.DraftReady;
        Assert.True(window.IsUsingDraft);

        window.LoadRequest(new StagedWriterRequest(Packet(linked)));
        Assert.Equal((_own, "Own"), (window.TargetFolder, window.SelectedFolderChoice?.Title));
        await LinkAsync(h, null);
        window.LoadRequest(new StagedWriterRequest(Packet(plain))); // the reused window drops the old pad folder
        Assert.DoesNotContain(window.FolderChoices, c => c.Title == "This pad's folder");
        Assert.Empty(Directory.EnumerateFileSystemEntries(_pad));
    }

    [Fact]
    public async Task Checker_ListsThePadsFolder_AndItsTargetFollowsTheOrderUntilTheUserPicks()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        Guid first = h.Board.ActiveBoard!.Id;
        (CanvasItemViewModel linked, CanvasItemViewModel plain, _) = await CardsAsync(h.Board);
        await LinkAsync(h, _pad);
        var model = new FakeCodeModel(analyzeCanRun: false, reply: string.Empty);
        using var vm = new CheckerViewModel(h.Board, new CodeTaskPacketBuilder(new LinkedFolderFileReader()), new CodeTaskChecker(model), new CodeTaskGoalDrafter(null),
            new SnippetWriter(model, new SnippetSyntaxChecker(new BasicCodeSyntaxVerifier())), h.Clipboard, new RecordingNotificationCenter(), NullLogger<CheckerViewModel>.Instance);
        Task Check(CanvasItemViewModel card) => ((AsyncRelayCommand)card.GetActions(h.Board.CreateActionContext()).Single(a => a.Id == CheckerViewModel.CheckActionId).Command!).ExecuteAsync();

        await Check(plain);
        LinkedFolderItem item = vm.LinkedFolders[0];
        Assert.Equal((_pad, "This pad's folder", false), (item.Path, item.Origin, item.IsRemovable));
        Assert.Equal([_pad, _own, _other], vm.LinkedFolders.Select(f => f.Path));
        Assert.Equal((_pad, _pad), (vm.TargetRepoFolder, vm.Packet!.TargetRepoFolder));
        await Check(linked);
        Assert.Equal((_own, _own), (vm.TargetRepoFolder, vm.Packet!.TargetRepoFolder));

        vm.TargetRepoFolder = _other; // picked by the user
        await Check(plain);
        Assert.Equal(_other, vm.TargetRepoFolder);

        // Another pad with another folder.
        Board second = await h.CreatePadAsync("Second");
        await h.Workspace.SetProjectFolderAsync(second.Id, _last);
        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(second.Id);
        Assert.Equal([_last], vm.LinkedFolders.Select(f => f.Path));
        Assert.Equal(_last, vm.TargetRepoFolder);
        await LinkAsync(h, null);
        Assert.Empty(vm.LinkedFolders);
        Assert.Null(vm.TargetRepoFolder);
        Assert.Equal(_pad, (await h.ReloadAsync(first)).ProjectFolder); // nothing the features did changed the link
    }

    [Fact]
    public async Task Sandbox_UsesThePadsFolderOnlyForOneOfItsFiles_AndTheCardsFolderFirst()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        (CanvasItemViewModel linked, CanvasItemViewModel plain, _) = await CardsAsync(h.Board);
        Directory.CreateDirectory(Path.Combine(_pad, "src"));
        File.WriteAllText(Path.Combine(_pad, "src", "Calc.cs"), "class Calc {}");
        CanvasItemViewModel file = await CardAsync(h.Board, CanvasItemType.Code, "src/Calc.cs", "class Calc { }");

        Assert.Empty(ValidationPanelViewModel.FoldersFor(h.Board, file));
        await LinkAsync(h, _pad);
        Assert.Equal([_pad], ValidationPanelViewModel.FoldersFor(h.Board, file));
        Assert.Empty(ValidationPanelViewModel.FoldersFor(h.Board, plain)); // a snippet still runs on its own
        Assert.Equal([_own], ValidationPanelViewModel.FoldersFor(h.Board, linked));
    }

    [Fact]
    public async Task NewTerminal_StartsInThePadsFolder_UnlessAFolderIsGiven()
    {
        await using PadWorkspaceHarness h = await OpenPadAsync();
        await LinkAsync(h, _pad);
        using TerminalSessionService terminals = Terminals();
        terminals.DefaultFolder = () => ProjectFolderOrder.PadFolder(h.Board);

        terminals.TogglePanel();
        Assert.Equal(_pad, terminals.ActiveSession!.WorkingDirectory);
        terminals.CreateSession(workingDirectory: _other);
        Assert.Equal(_other, terminals.ActiveSession!.WorkingDirectory);
        Assert.Equal(_pad, terminals.NewTabFolder);

        await LinkAsync(h, Missing);
        Assert.Equal(_other, terminals.NewTabFolder); // the active tab's folder, as without a link
    }

    // ------------------------------------------------------------------ helpers

    private const string ColumnCount = "SELECT COUNT(*) FROM pragma_table_info('boards') WHERE name = 'project_folder';";

    private static async Task<PadWorkspaceHarness> OpenPadAsync()
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Work");
        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(pad.Id);
        return h;
    }

    private static Task LinkAsync(PadWorkspaceHarness h, string? folder) => h.Board.SetProjectFolderAsync(h.Board.ActiveBoard!.Id, folder);

    /// <summary>A code card connected to the Folder card "Own", one that is not, a task list, and a second Folder card.</summary>
    private async Task<(CanvasItemViewModel Linked, CanvasItemViewModel Plain, CanvasItemViewModel Tasks)> CardsAsync(BoardViewModel board)
    {
        CanvasItemViewModel own = await CardAsync(board, CanvasItemType.FolderShortcut, "Own", _own);
        await CardAsync(board, CanvasItemType.FolderShortcut, "Other", _other);
        CanvasItemViewModel linked = await CardAsync(board, CanvasItemType.Code, "Linked", "int a = 1;");
        CanvasItemViewModel plain = await CardAsync(board, CanvasItemType.Code, "Plain", "int b = 2;");
        CanvasItemViewModel tasks = await CardAsync(board, CanvasItemType.TaskList, "Tasks", "[ ] one\n[ ] two");
        await board.ConnectCardsAsync(own, linked);
        return (linked, plain, tasks);
    }

    private static async Task<CanvasItemViewModel> CardAsync(BoardViewModel board, CanvasItemType type, string title, string text) =>
        (await board.CreateElementAtAsync(type, board.Items.Count * 400, 0, title: title, textContent: text, codeLanguage: type == CanvasItemType.Code ? "csharp" : null, enterEditMode: false))!;

    private static TerminalSessionService Terminals() =>
        new(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), new ClaudeReviewLauncherTests.ScriptedPtyFactory(), _ => null);

    private static ServiceProvider Services(string data)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data });
        return services.BuildServiceProvider();
    }

    private static async Task<object?> ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
