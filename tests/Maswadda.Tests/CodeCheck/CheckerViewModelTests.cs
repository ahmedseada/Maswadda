using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.CodeCheck;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.CodeCheck;

[Trait("Category", "CodeCheck")]
public sealed class CheckerViewModelTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaCheckerVm_{Guid.NewGuid():N}");
    private readonly SampleRepo _repo = new();
    private readonly FakeDateTimeProvider _clock = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeShellLauncher _shell = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _repo.Dispose();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Panel_SelectedCards_Diagnose_ResultCard_Prompt_And_SnippetPreview()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.AddSingleton<IClipboardPort>(_clipboard);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        var bus = new InlineBus();
        var notifications = new NotificationCenterViewModel(bus, _clipboard, _clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        var workspace = new BoardWorkspaceService(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        var capture = new ItemCaptureService(itemRepo, connRepo, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        var selection = new SpatialSelectionService(itemRepo, connRepo, vault, _clock, ops);
        using var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), _shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        using var board = new BoardViewModel(workspace, capture, selection, vault, _shell, _clock, settings, ops, bus, notifications, preview, NullLogger<BoardViewModel>.Instance);

        Board pad = await workspace.CreateBoardAsync("Shop bugs");
        CanvasItem codeCard = CanvasItem.Create(pad.Id, CanvasItemType.Code, "Submit", CanvasRect.Create(0, 0, 320, 200), StorageMode.Inline, _clock.UtcNow,
            textContent: "public Receipt Submit(Order order)\n{\n    Customer? customer = _customers.Find(order.CustomerId);\n    string name = customer.Name.Trim();\n    return new Receipt(order.Id, name, order.Total);\n}");
        CanvasItem folderCard = CanvasItem.Create(pad.Id, CanvasItemType.FolderShortcut, "Shop repo", CanvasRect.Create(0, 300, 280, 124), StorageMode.ExternalLinked, _clock.UtcNow,
            filePath: _repo.Root);
        await itemRepo.SaveBatchAsync([codeCard, folderCard]);
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        board.SelectItem(board.Items.Single(i => i.Id == codeCard.Id), additive: false);

        var reader = new LinkedFolderFileReader();
        var runner = new FakeValidationRunner();
        // One reply serves both: Diagnose shows it as it is, and Write snippet takes its code.
        var model = new FakeCodeModel(reply: "The customer is null at src/Shop/Orders/OrderService.cs:14.\n```csharp\npublic Receipt Submit(Order order)\n{\n    Customer? customer = _customers.Find(order.CustomerId);\n    string name = customer?.Name.Trim() ?? \"unknown\";\n    return new Receipt(order.Id, name, order.Total);\n}\n```");
        using var vm = new CheckerViewModel(
            board,
            new CodeTaskPacketBuilder(reader),
            new CodeTaskChecker(model),
            new CodeTaskGoalDrafter(null),
            new SnippetWriter(model, new SnippetSyntaxChecker(new BasicCodeSyntaxVerifier())),
            _clipboard,
            notifications,
            NullLogger<CheckerViewModel>.Instance,
            runner);

        vm.Open();
        await ((AsyncRelayCommand)vm.RefreshReadinessCommand).ExecuteAsync(null);
        Assert.True(vm.CanWriteCode);
        Assert.Equal(_repo.Root, Assert.Single(vm.LinkedFolders).Path);
        Assert.Equal("Text + selected cards (1)", vm.SelectionLabel);

        vm.InputText = SampleRepo.Trace;
        vm.IsTextAndSelection = true;
        var live = new List<AnswerPreview>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CheckerViewModel.Live) && vm.Live is { } shown)
            {
                live.Add(shown);
            }
        };
        await ((AsyncRelayCommand)vm.DiagnoseCommand).ExecuteAsync(null);

        Assert.StartsWith("The customer", Assert.Single(live).Text, StringComparison.Ordinal);
        Assert.Null(vm.Live);
        Assert.True(vm.HasPacket);
        Assert.Equal(_repo.Root, vm.TargetRepoFolder);
        Assert.Single(vm.Packet!.Snippets);
        Assert.Equal(string.Empty, vm.GoalText);
        Assert.True(vm.HasResult);
        Assert.Contains("src/Shop/Orders/OrderService.cs:14", vm.ResultText);

        // Results as cards: linked to the source card with a dashed connection.
        int before = board.Items.Count;
        await ((AsyncRelayCommand)vm.AddResultCardCommand).ExecuteAsync(null);
        CanvasItemViewModel resultCard = board.Items.Last();
        Assert.Equal(before + 1, board.Items.Count);
        Assert.StartsWith("Diagnose:", resultCard.Title);
        Assert.Contains(board.Connections, c => c.Source.Id == codeCard.Id && c.Target.Id == resultCard.Id && c.Style == ConnectionStyle.Dashed);

        // Output A: Claude Code prompt on the clipboard.
        await ((AsyncRelayCommand)vm.CopyClaudePromptCommand).ExecuteAsync(null);
        Assert.Contains("## Relevant files", _clipboard.LastSetText);
        Assert.Contains("### Submit (csharp)", _clipboard.LastSetText);

        // User edits survive a rebuild.
        vm.GoalText = "Unknown customers must not crash Submit.";
        await ((AsyncRelayCommand)vm.BuildPacketCommand).ExecuteAsync(null);
        Assert.Equal("Unknown customers must not crash Submit.", vm.GoalText);
        Assert.Equal(PacketFieldSource.EditedByUser, vm.CurrentPacket()!.GoalSource);

        // Output B: preview + diff first; nothing is written until Apply.
        int beforeSnippet = board.Items.Count;
        await ((AsyncRelayCommand)vm.WriteSnippetCommand).ExecuteAsync(null);
        Assert.True(vm.HasProposal);
        Assert.Equal(beforeSnippet, board.Items.Count);
        Assert.Contains(vm.ProposalDiff, d => d.Kind == DiffLineKind.Added && d.Text.Contains("?? \"unknown\"", StringComparison.Ordinal));
        Assert.Equal(codeCard.TextContent, board.Items.Single(i => i.Id == codeCard.Id).TextContent);

        // Sandbox build of the proposal goes through agent L's validation runner.
        Assert.True(vm.CanBuildInSandbox);
        await ((AsyncRelayCommand)vm.BuildProposalInSandboxCommand).ExecuteAsync(null);
        Assert.True(Assert.Single(runner.Requests).IsSnippet);
        Assert.Equal("csharp", runner.Requests[0].SnippetLanguage);
        Assert.StartsWith("✔ Builds", vm.ProposalBuildText);

        await ((AsyncRelayCommand)vm.ApplyProposalCommand).ExecuteAsync(null);
        CanvasItemViewModel fixCard = board.Items.Last();
        Assert.Equal(CanvasItemType.Code, fixCard.ItemType);
        Assert.Contains("?? \"unknown\"", fixCard.TextContent);
        Assert.Contains(board.Connections, c => c.Source.Id == codeCard.Id && c.Target.Id == fixCard.Id && c.Label == "Fix");
        Assert.False(vm.HasProposal);
        Assert.Equal(codeCard.TextContent, board.Items.Single(i => i.Id == codeCard.Id).TextContent);
    }

    [Theory]
    [InlineData(CanvasItemType.Code, "var x = 1;", true)]
    [InlineData(CanvasItemType.Text, "It crashes", true)]
    [InlineData(CanvasItemType.TaskList, "[ ] one", true)]
    [InlineData(CanvasItemType.Code, "", false)]
    [InlineData(CanvasItemType.Text, "", false)]
    [InlineData(CanvasItemType.Image, null, false)]
    [InlineData(CanvasItemType.Secret, null, false)]
    public async Task Check_IsOfferedOnCardsTheCheckerCanRead_AndGoesWithThePanel(CanvasItemType type, string? text, bool offered)
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => Card(pad, type, "Card", text, 0));
        CheckerViewModel vm = CreateChecker(harness.Board);

        ActionDescriptor? action = CheckAction(harness.Board, harness.Board.Items.Single());
        Assert.Equal(offered, action is not null);
        Assert.True(action is null || action.Placement == (ActionPlacement.ContextMenu | ActionPlacement.CommandPalette));

        vm.Dispose();
        Assert.Null(CheckAction(harness.Board, harness.Board.Items.Single()));
    }

    [Fact]
    public async Task Check_OpensThePanelWithTheSelection_OrWithAnUnselectedCardAlone()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Card(pad, CanvasItemType.Code, "A", "int a;", 0),
            pad => Card(pad, CanvasItemType.Code, "B", "int b;", 400),
            pad => Card(pad, CanvasItemType.Code, "C", "int c;", 800));
        BoardViewModel board = harness.Board;
        CanvasItemViewModel Named(string title) => board.Items.Single(i => i.Title == title);
        using CheckerViewModel vm = CreateChecker(board);
        board.SelectItem(Named("A"), additive: false);
        board.SelectItem(Named("B"), additive: true);

        await ((AsyncRelayCommand)CheckAction(board, Named("B"))!.Command!).ExecuteAsync(null);
        Assert.True(vm.IsOpen);
        Assert.True(vm.IsTextAndSelection);
        Assert.Equal(["A", "B"], vm.Packet!.Snippets.Select(s => s.Title));
        Assert.False(vm.HasResult); // it only prepares; the user picks what to run

        await ((AsyncRelayCommand)CheckAction(board, Named("C"))!.Command!).ExecuteAsync(null);
        Assert.Equal(["C"], board.GetSelectedItems().Select(c => c.Title));
        Assert.Equal(["C"], vm.Packet!.Snippets.Select(s => s.Title));
    }

    [Fact]
    public async Task PaletteEntry_OpensThePanel()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        using CheckerViewModel vm = CreateChecker(harness.Board);

        QuickOpenEntry entry = Assert.Single(vm.CommandEntries());
        Assert.Equal("Open the Checker", entry.Title);
        entry.ExecuteAction();

        Assert.True(vm.IsOpen);
    }

    private static ActionDescriptor? CheckAction(BoardViewModel board, CanvasItemViewModel card) =>
        card.GetActions(board.CreateActionContext()).SingleOrDefault(a => a.Id == CheckerViewModel.CheckActionId);

    private static CanvasItem Card(Guid pad, CanvasItemType type, string title, string? text, double x) =>
        CanvasItem.Create(pad, type, title, CanvasRect.Create(x, 0, 320, 200), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);

    private CheckerViewModel CreateChecker(BoardViewModel board)
    {
        var model = new FakeCodeModel(analyzeCanRun: false, reply: string.Empty);
        return new CheckerViewModel(
            board, new CodeTaskPacketBuilder(new LinkedFolderFileReader()), new CodeTaskChecker(model), new CodeTaskGoalDrafter(null),
            new SnippetWriter(model, new SnippetSyntaxChecker(new BasicCodeSyntaxVerifier())), _clipboard, new RecordingNotificationCenter(),
            NullLogger<CheckerViewModel>.Instance);
    }

    private sealed class InlineBus : IUiDeliveryBus
    {
        private readonly TestThread? _window = TestThread.OfThisTest;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _window.DoAsync(uiAction, ct);

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
