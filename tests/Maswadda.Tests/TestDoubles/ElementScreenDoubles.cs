using Maswadda.App.Elements;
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

/// <summary>An app-services provider for element tests: explicit instances first, then an optional fallback provider.</summary>
public sealed class DictionaryServiceProvider(IServiceProvider? fallback = null) : IServiceProvider
{
    private readonly Dictionary<Type, object> _services = [];

    public DictionaryServiceProvider Add<T>(T instance)
        where T : class
    {
        _services[typeof(T)] = instance;
        return this;
    }

    public object? GetService(Type serviceType) =>
        _services.TryGetValue(serviceType, out object? service) ? service : fallback?.GetService(serviceType);
}

/// <summary>Repairs JSON by dropping trailing commas (enough to exercise the DataViewer's preview → apply flow).</summary>
public sealed class FakeJsonRepairPort : IJsonRepairPort
{
    public int Calls { get; private set; }

    public bool IsValidJson(string text)
    {
        try
        {
            System.Text.Json.JsonDocument.Parse(text).Dispose();
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    public JsonRepairOutcome Repair(string text, bool indent = true)
    {
        Calls++;
        string fixedText = System.Text.RegularExpressions.Regex.Replace(text, @",(\s*[}\]])", "$1");
        return IsValidJson(fixedText)
            ? new JsonRepairOutcome(true, fixedText != text, fixedText)
            : new JsonRepairOutcome(false, false, text, "Cannot repair");
    }
}

/// <summary>Answers save dialogs with a fixed path (or cancels with null).</summary>
public sealed class FakeElementFilePicker(string? path) : IElementFilePicker
{
    public List<(string Title, string Filter, string FileName)> Requests { get; } = [];

    public string? PickSaveFile(string title, string filter, string suggestedFileName)
    {
        Requests.Add((title, filter, suggestedFileName));
        return path;
    }
}

/// <summary>A real board (SQLite in a temp folder) with optional app services, for element action and creation tests.</summary>
public sealed class ElementBoardHarness : IAsyncDisposable
{
    private readonly string _root;

    private ElementBoardHarness(string root, ServiceProvider provider, BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items)
    {
        _root = root;
        Provider = provider;
        Board = board;
        Workspace = workspace;
        Items = items;
    }

    public ServiceProvider Provider { get; }
    public BoardViewModel Board { get; }
    public BoardWorkspaceService Workspace { get; }
    public ICanvasItemRepository Items { get; }
    public FakeDateTimeProvider Clock { get; } = new();
    public RecordingNotificationCenter Notifications { get; } = new();

    /// <summary>Creates the board; <paramref name="appServices"/> receives the board so services needing it can be built.</summary>
    public static async Task<ElementBoardHarness> CreateAsync(Func<BoardViewModel, ServiceProvider, IServiceProvider?>? appServices = null, ElementTools? tools = null,
        IUiDeliveryBus? uiBus = null)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaElementScreens_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var options = new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") };
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(options);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();

        var clock = new FakeDateTimeProvider();
        IVaultStorageService vault = provider.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository itemRepo = provider.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = provider.GetRequiredService<IConnectionRepository>();
        IBoardRepository boardRepo = provider.GetRequiredService<IBoardRepository>();
        IOperationTracker ops = provider.GetRequiredService<IOperationTracker>();
        IUiDeliveryBus bus = uiBus ?? new InlineUiDeliveryBus();
        var notifications = new RecordingNotificationCenter();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();
        var clipboard = new FakeClipboardPort();
        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, clipboard, clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, clock, ops);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);

        var lateServices = new LateBoundServiceProvider();
        var board = new BoardViewModel(workspace, capture, selection, vault, shell, clock, settings, ops, bus, notifications, preview,
            NullLogger<BoardViewModel>.Instance, appServices: appServices is null ? null : lateServices, elementTools: tools);
        if (appServices is not null)
        {
            lateServices.Inner = appServices(board, provider);
        }

        return new ElementBoardHarness(root, provider, board, workspace, itemRepo) { Settings = settings };
    }

    /// <summary>The settings of the pad; AI is off until a test switches it on.</summary>
    public required ISettingsService Settings { get; init; }

    /// <summary>Saves the items on a new pad and loads it into the board.</summary>
    public async Task<Board> OpenPadAsync(params Func<Guid, CanvasItem>[] items)
    {
        Board pad = await Workspace.CreateBoardAsync("Pad");
        foreach (Func<Guid, CanvasItem> build in items)
        {
            await Items.SaveAsync(build(pad.Id));
        }

        Board.LoadSnapshot((await Workspace.LoadBoardAsync(pad.Id))!);
        return pad;
    }

    public async ValueTask DisposeAsync()
    {
        Board.Dispose();
        await Provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 5 && Directory.Exists(_root); attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50);
            }
        }
    }

    private sealed class LateBoundServiceProvider : IServiceProvider
    {
        public IServiceProvider? Inner { get; set; }

        public object? GetService(Type serviceType) => Inner?.GetService(serviceType);
    }
}
