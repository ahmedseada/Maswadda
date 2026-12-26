using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements.Conversion;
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

namespace Maswadda.Tests.Presentation;

/// <summary>Convert / split / combine on a real SQLite board through the board view model, each undone in one step.</summary>
[Trait("Category", "Conversion")]
public sealed class BoardConversionPresentationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaConvertTests_{Guid.NewGuid():N}");
    private readonly FakeDateTimeProvider _clock = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeShellLauncher _shell = new();

    public BoardConversionPresentationTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // A pooled handle may linger briefly; the temp folder is disposable.
        }
    }

    [Fact]
    public async Task ConvertSplitCombine_UpdateTheBoard_AndUndoRestoresIt()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.AddSingleton<IClipboardPort>(_clipboard);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository items = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connections = sp.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        var bus = new InlineBus();
        var notifications = new NotificationCenterViewModel(bus, _clipboard, _clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        var workspace = new BoardWorkspaceService(sp.GetRequiredService<IBoardRepository>(), items, connections, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        var capture = new ItemCaptureService(items, connections, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        var selection = new SpatialSelectionService(items, connections, vault, _clock, ops);
        using var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), _shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        // ONE undo system: conversions go through the shared card-graph rewriter and the per-pad history.
        var history = new CanvasChangeHistory(items, connections, vault);
        var rewriter = new CardGraphRewriter(items, connections, vault, _clock, history, DefaultCardPlainTextProvider.Instance);
        using var board = new BoardViewModel(workspace, capture, selection, vault, _shell, _clock, settings, ops, bus, notifications, preview,
            NullLogger<BoardViewModel>.Instance, cardGraph: rewriter, history: history);
        board.AttachConversion(new ElementConversionService(ElementConversionRegistry.CreateDefault(), _clock));

        Board pad = await workspace.CreateBoardAsync("Convert pad");
        CanvasItem a = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Shopping", CanvasRect.Create(0, 0, 280, 170), StorageMode.Inline, _clock.UtcNow, "milk\neggs");
        CanvasItem b = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Note", CanvasRect.Create(0, 400, 280, 170), StorageMode.Inline, _clock.UtcNow, "call mom");
        CanvasItem c = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Other", CanvasRect.Create(700, 0, 280, 170), StorageMode.Inline, _clock.UtcNow, "unrelated");
        await items.SaveBatchAsync([a, b, c]);
        await connections.SaveAsync(CanvasConnection.Create(pad.Id, c.Id, a.Id, _clock.UtcNow, "see"));
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        string original = await Describe(items, connections, pad.Id);

        // Convert in place: same id, new type, line still attached.
        board.SelectItem(board.Items.Single(i => i.Id == a.Id), additive: false);
        await board.ConvertCardsAsync(CanvasItemType.TaskList);
        CanvasItemViewModel converted = board.Items.Single(i => i.Id == a.Id);
        Assert.Equal(CanvasItemType.TaskList, converted.ItemType);
        Assert.Equal("[ ] milk\n[ ] eggs", converted.TextContent);
        Assert.Same(converted, board.Connections.Single().Target);
        Assert.Equal(CanvasItemType.TaskList, (await items.GetByIdAsync(a.Id))!.ItemType);
        Assert.True(board.CanUndo);
        Assert.Equal("Convert to Task list", history.UndoDescription);

        Assert.True(await board.UndoAsync());
        Assert.Equal(CanvasItemType.Text, board.Items.Single(i => i.Id == a.Id).ItemType);
        Assert.Equal(original, await Describe(items, connections, pad.Id));
        Assert.False(board.CanUndo);

        // Redo re-applies exactly; undo again restores.
        Assert.True(await board.RedoAsync());
        Assert.Equal(CanvasItemType.TaskList, board.Items.Single(i => i.Id == a.Id).ItemType);
        Assert.True(await board.UndoAsync());
        Assert.Equal(original, await Describe(items, connections, pad.Id));

        // Split: pieces beside the card, connected to it.
        await board.SplitCardAsync(board.Items.Single(i => i.Id == a.Id), new SplitOptions(SplitMode.Lines));
        Assert.Equal(5, board.Items.Count);
        Assert.Equal(3, board.Connections.Count);
        Assert.Equal(2, board.GetSelectedItems().Count);
        Assert.True(await board.UndoAsync());
        Assert.Equal(3, board.Items.Count);
        Assert.Equal(original, await Describe(items, connections, pad.Id));

        // Combine: one card, the outside line re-pointed to it.
        board.SelectItem(board.Items.Single(i => i.Id == a.Id), additive: false);
        board.SelectItem(board.Items.Single(i => i.Id == b.Id), additive: true);
        await board.CombineCardsAsync(CanvasItemType.BulletList, keepOriginals: false);
        Assert.Equal(2, board.Items.Count);
        CanvasItemViewModel combined = board.Items.Single(i => i.Id != c.Id);
        Assert.Equal("Shopping\n  milk\n  eggs\ncall mom", combined.TextContent);
        Assert.Same(combined, board.Connections.Single().Target);
        Assert.True(await board.UndoAsync());
        Assert.Equal(original, await Describe(items, connections, pad.Id));
        Assert.Equal(3, board.Items.Count);
        Assert.Equal(a.Id, board.Connections.Single().Target.Id);
    }

    private static async Task<string> Describe(ICanvasItemRepository items, IConnectionRepository connections, Guid boardId)
    {
        IReadOnlyList<CanvasItem> all = await items.GetByBoardIdAsync(boardId);
        IReadOnlyList<CanvasConnection> lines = await connections.GetByBoardIdAsync(boardId);
        return string.Join("\n", all.OrderBy(i => i.Id).Select(i => $"{i.Id}|{i.ItemType}|{i.Title}|{i.TextContent}|{i.Bounds.X},{i.Bounds.Y}")) + "\n--\n" +
               string.Join("\n", lines.Select(l => $"{l.SourceItemId}->{l.TargetItemId}|{l.Label}").Order(StringComparer.Ordinal));
    }

    private sealed class InlineBus : IUiDeliveryBus
    {
        private readonly TestThread? _window = TestThread.OfThisTest;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _window.DoAsync(uiAction, ct);

        public Task RunOnUiAsync(Func<Task> uiAction, CancellationToken ct = default) => uiAction();

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Token();

        private sealed class Token : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
