using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>The Frame element on a real SQLite board: drag moves members, fold hides them (also after reload), framing a selection.</summary>
[Trait("Category", "Infrastructure")]
public sealed class FrameElementBoardTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaFrameTests_{Guid.NewGuid():N}");
    private readonly MaswaddaStorageOptions _options;
    private readonly FakeDateTimeProvider _clock = new();

    public FrameElementBoardTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _options = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 5 && Directory.Exists(_tempRoot); attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task DraggingAFrame_MovesItsMembers_ButResizingDoesNot()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Frames");
        CanvasItem frameItem = Item(pad.Id, CanvasItemType.Frame, "Sprint", null, 0, 0, 600, 400, z: 1);
        CanvasItem inside = Item(pad.Id, CanvasItemType.Text, "A", "a", 50, 80, 200, 100, z: 2);
        CanvasItem alsoInside = Item(pad.Id, CanvasItemType.Text, "B", "b", 300, 200, 200, 100, z: 3);
        CanvasItem outside = Item(pad.Id, CanvasItemType.Text, "C", "c", 900, 0, 200, 100, z: 4);
        foreach (CanvasItem item in new[] { frameItem, inside, alsoInside, outside })
        {
            await items.SaveAsync(item);
        }

        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        FrameElementViewModel frame = Assert.IsType<FrameElementViewModel>(board.Items.Single(i => i.Id == frameItem.Id));
        Assert.Equal([inside.Id, alsoInside.Id], frame.GetMembers().Select(m => m.Id).OrderBy(id => id == alsoInside.Id));

        // What the canvas does during a drag of the selected frame.
        board.SelectItem(frame, additive: false);
        frame.UpdatePositionFromDrag(40, 20, _clock.UtcNow);
        CanvasItemViewModel a = board.Items.Single(i => i.Id == inside.Id);
        CanvasItemViewModel c = board.Items.Single(i => i.Id == outside.Id);
        Assert.Equal((90d, 100d), (a.X, a.Y));
        Assert.Equal((900d, 0d), (c.X, c.Y));
        await frame.FlushMemberMovesAsync();
        CanvasItem? savedA = await items.GetByIdAsync(inside.Id);
        Assert.Equal((90d, 100d), (savedA!.Bounds.X, savedA.Bounds.Y));

        // Resizing from the left edge moves the frame's X but not its members.
        frame.UpdateBoundsFromResize(10, 20, 630, 400, _clock.UtcNow);
        Assert.Equal((90d, 100d), (a.X, a.Y));
    }

    [Fact]
    public async Task FoldingAFrame_HidesItsMembers_KeepsThemHiddenAfterReload_AndUnfoldShowsThem()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Frames");
        CanvasItem frameItem = Item(pad.Id, CanvasItemType.Frame, "Sprint", "Old banner", 0, 0, 600, 400, z: 1);
        CanvasItem inside = Item(pad.Id, CanvasItemType.Text, "A", "a", 50, 80, 200, 100, z: 2);
        CanvasItem outside = Item(pad.Id, CanvasItemType.Text, "C", "c", 900, 0, 200, 100, z: 4);
        foreach (CanvasItem item in new[] { frameItem, inside, outside })
        {
            await items.SaveAsync(item);
        }

        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        FrameElementViewModel frame = Assert.IsType<FrameElementViewModel>(board.Items.Single(i => i.Id == frameItem.Id));
        Assert.Equal("Old banner", frame.FrameDescription);
        IElementHost host = board;

        await host.ToggleElementFoldAsync(frame);
        Assert.True(FrameMembership.IsHidden(inside.Id));
        Assert.False(FrameMembership.IsHidden(outside.Id));
        Assert.Equal("1 card hidden", frame.MemberSummary);
        CanvasItem? stored = await items.GetByIdAsync(frameItem.Id);
        Assert.True(stored!.IsCollapsed);
        Assert.Equal([inside.Id], FrameElementCore.Load(stored.TextContent).Data.CollapsedChildIds);
        Assert.Equal("Old banner", FrameElementCore.Load(stored.TextContent).Description);

        // Select All cannot pick hidden members.
        board.SelectAll();
        Assert.False(board.Items.Single(i => i.Id == inside.Id).IsSelected);
        Assert.True(board.Items.Single(i => i.Id == outside.Id).IsSelected);

        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        frame = Assert.IsType<FrameElementViewModel>(board.Items.Single(i => i.Id == frameItem.Id));
        Assert.True(FrameMembership.IsHidden(inside.Id));

        await ((IElementHost)board).ToggleElementFoldAsync(frame);
        Assert.False(FrameMembership.IsHidden(inside.Id));
        Assert.Empty(FrameElementCore.Load((await items.GetByIdAsync(frameItem.Id))!.TextContent).Data.CollapsedChildIds);
        Assert.Equal(System.Windows.Visibility.Visible, FrameMembership.VisibilityConverter.Convert([inside.Id, FrameMembership.Version], typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task FramingASelection_WrapsTheCards_BehindThem_AndCopyWithFormatIncludesThem()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Frames");
        CanvasItem first = Item(pad.Id, CanvasItemType.Text, "First", "one", 100, 100, 200, 100, z: 5);
        CanvasItem second = Item(pad.Id, CanvasItemType.Text, "Second", "two", 400, 300, 200, 100, z: 6);
        await items.SaveAsync(first);
        await items.SaveAsync(second);
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        board.SelectAll();

        CanvasItemViewModel? created = await ElementRegistry.Default.Get(CanvasItemType.Frame)
            .CreateNewAsync(new ElementCreationContext(board, new System.Windows.Point(0, 0), new NoPrompts()));

        FrameElementViewModel frame = Assert.IsType<FrameElementViewModel>(created);
        Assert.True(frame.X <= 100 - FrameElementCore.DefaultPadding + 0.5);
        Assert.True(frame.Y <= 100 - FrameElementCore.DefaultPadding - FrameElementCore.DefaultHeaderHeight + 0.5);
        Assert.True(frame.X + frame.Width >= 600 && frame.Y + frame.Height >= 400);
        Assert.True(frame.ZIndex < 5);
        Assert.Equal(2, frame.GetMembers().Count);
        string markdown = frame.ToMarkdown();
        Assert.StartsWith("## Frame", markdown);
        Assert.True(markdown.IndexOf("one", StringComparison.Ordinal) < markdown.IndexOf("two", StringComparison.Ordinal));

        ActionDescriptor fill = frame.GetActions(board.CreateActionContext()).Single(a => a.Id == "frame.fill");
        fill.Children.Single(c => c.Label == "Blue").TryExecute();
        Assert.Equal("#3B82F6", frame.FillColor);
        Assert.Equal("#263B82F6", frame.FillTint);
    }

    [Fact]
    public async Task SelectedCards_OfferFrameTheSelection_FromTheRegistryCardActionProvider()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Frames");
        CanvasItem first = Item(pad.Id, CanvasItemType.Text, "First", "one", 100, 100, 200, 100, z: 5);
        CanvasItem second = Item(pad.Id, CanvasItemType.Text, "Second", "two", 400, 300, 200, 100, z: 6);
        await items.SaveAsync(first);
        await items.SaveAsync(second);
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        CanvasItemViewModel a = board.Items.Single(i => i.Id == first.Id);
        Assert.DoesNotContain(a.GetActions(board.CreateActionContext()), x => x.Id == "frame.wrapSelection");

        board.SelectAll();
        ActionDescriptor wrap = a.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu).Single(x => x.Id == "frame.wrapSelection");
        Assert.Equal("Frame the Selection (2 cards)", wrap.Label);
        await ((AsyncRelayCommand)wrap.Command!).ExecuteAsync();

        FrameElementViewModel frame = Assert.IsType<FrameElementViewModel>(Assert.Single(board.Items.OfType<FrameElementViewModel>()));
        Assert.Equal(2, frame.GetMembers().Count);
        Assert.True(frame.ZIndex < 5);
    }

    [Fact]
    public async Task SecretAndTimerActions_OnABoard_SecretOffersNoAi()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Tools");
        CanvasItem secretItem = Item(pad.Id, CanvasItemType.Secret, "Key", null, 0, 0, 300, 160, z: 1);
        CanvasItem timerItem = Item(pad.Id, CanvasItemType.Timer, "Focus", null, 400, 0, 280, 240, z: 2);
        await items.SaveAsync(secretItem);
        await items.SaveAsync(timerItem);
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        ElementActionContext context = board.CreateActionContext();

        CanvasItemViewModel secret = board.Items.Single(i => i.Id == secretItem.Id);
        IReadOnlyList<ActionDescriptor> secretActions = secret.GetActions(context);
        Assert.DoesNotContain(secretActions, a => a.RequiresAi);
        Assert.Contains(secretActions, a => a.Id == "secret.copy");
        Assert.Equal("secret.copy", secret.GetPrimaryAction(context)?.Id);

        CanvasItemViewModel timer = board.Items.Single(i => i.Id == timerItem.Id);
        Assert.Equal("timer.startPause", timer.GetPrimaryAction(context)?.Id);
        Assert.Contains(timer.GetActions(context, ActionPlacement.Popover), a => a.Id == "timer.startPause");
        Assert.Contains(timer.GetActions(context, ActionPlacement.Popover), a => a.Id == "card.fold"); // B1's split: fold is in-place
    }

    private (BoardViewModel Board, BoardWorkspaceService Workspace, ICanvasItemRepository Items) CreateBoard(ServiceProvider sp)
    {
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        var bus = new InlineUiDeliveryBus();
        var notifications = new RecordingNotificationCenter();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();
        var clipboard = new FakeClipboardPort();

        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        var board = new BoardViewModel(workspace, capture, selection, vault, shell, _clock, settings, ops, bus, notifications, preview, NullLogger<BoardViewModel>.Instance);
        return (board, workspace, itemRepo);
    }

    private async Task<ServiceProvider> BuildProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_options);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    private CanvasItem Item(Guid boardId, CanvasItemType type, string title, string? text, double x, double y, double width, double height, int z) =>
        CanvasItem.Create(boardId, type, title, CanvasRect.Create(x, y, width, height), StorageMode.Inline, _clock.UtcNow, textContent: text, zIndex: z);

    private sealed class NoPrompts : IElementCreationServices
    {
        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") =>
            Task.FromResult<string?>(null);

        public Task<ElementBoardChoice?> PickBoardAsync(string title) => Task.FromResult<ElementBoardChoice?>(null);

        public string? PickFolder(string title) => null;

        public string? PickFile(string title, string filter) => null;
    }
}
