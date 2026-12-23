using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// A BoardViewModel on a real SQLite database in a temp folder, with the optional ports a test needs (link previews,
/// JSON repair, templates). Lighter than <see cref="PadWorkspaceHarness"/> (no MainViewModel).
/// </summary>
public sealed class SqliteBoardFixture : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private SqliteBoardFixture(string root, ServiceProvider services, BoardViewModel board, BoardWorkspaceService workspace, RecordingNotificationCenter notifications)
    {
        Root = root;
        _services = services;
        Board = board;
        Workspace = workspace;
        Notifications = notifications;
    }

    public string Root { get; }
    public BoardViewModel Board { get; }
    public BoardWorkspaceService Workspace { get; }
    public RecordingNotificationCenter Notifications { get; }
    public ICanvasItemRepository Items => _services.GetRequiredService<ICanvasItemRepository>();

    public static async Task<SqliteBoardFixture> CreateAsync(
        ILinkPreviewService? linkPreviews = null,
        IJsonRepairPort? jsonRepair = null,
        ITemplateRenderPort? templates = null,
        ICodeSyntaxVerifierPort? syntaxVerifier = null)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaBoardFixture_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();

        var clock = new FakeDateTimeProvider();
        IVaultStorageService vault = provider.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository items = provider.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connections = provider.GetRequiredService<IConnectionRepository>();
        IBoardRepository boards = provider.GetRequiredService<IBoardRepository>();
        IOperationTracker ops = provider.GetRequiredService<IOperationTracker>();
        var bus = new InlineUiDeliveryBus();
        var notifications = new RecordingNotificationCenter();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();

        var workspace = new BoardWorkspaceService(boards, items, connections, vault, clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        var capture = new ItemCaptureService(items, connections, vault, new FakeClipboardPort(), clock, NullLogger<ItemCaptureService>.Instance, ops);
        var selection = new SpatialSelectionService(items, connections, vault, clock, ops);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        var board = new BoardViewModel(
            workspace, capture, selection, vault, shell, clock, settings, ops, bus, notifications, preview, NullLogger<BoardViewModel>.Instance,
            codeSyntaxVerifier: syntaxVerifier,
            linkPreviews: linkPreviews,
            jsonRepair: jsonRepair,
            templateRenderer: templates);
        return new SqliteBoardFixture(root, provider, board, workspace, notifications);
    }

    /// <summary>Creates a pad, saves <paramref name="cards"/> on it and loads it into the board.</summary>
    public async Task<Board> LoadPadAsync(string title, params Func<Guid, CanvasItem>[] cards)
    {
        Board pad = await Workspace.CreateBoardAsync(title);
        foreach (Func<Guid, CanvasItem> card in cards)
        {
            await Items.SaveAsync(card(pad.Id));
        }

        Board.LoadSnapshot((await Workspace.LoadBoardAsync(pad.Id))!);
        return pad;
    }

    public async ValueTask DisposeAsync()
    {
        Board.Dispose();
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 5 && Directory.Exists(Root); attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
