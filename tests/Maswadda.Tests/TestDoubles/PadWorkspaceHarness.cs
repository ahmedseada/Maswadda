using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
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
/// A real SQLite workspace in a temp folder plus the full MainViewModel graph, for pad / folder / sidebar tests.
/// <paramref name="wrapBoards"/> lets a test decorate the board repository (e.g. to delay loads).
/// </summary>
public sealed class PadWorkspaceHarness : IAsyncDisposable
{
    private readonly string _root;
    private readonly ServiceProvider _services;
    private readonly List<MainViewModel> _restarts = [];

    private PadWorkspaceHarness(string root, ServiceProvider services, IBoardRepository boards)
    {
        _root = root;
        _services = services;
        Boards = boards;
        Bus = new SynchronousUiDeliveryBus();
        Workspace = new BoardWorkspaceService(
            boards,
            services.GetRequiredService<ICanvasItemRepository>(),
            services.GetRequiredService<IConnectionRepository>(),
            services.GetRequiredService<IVaultStorageService>(),
            Clock,
            NullLogger<BoardWorkspaceService>.Instance);
    }

    public FakeDateTimeProvider Clock { get; } = new();
    public FakeShellLauncher Shell { get; } = new();
    public FakeClipboardPort Clipboard { get; } = new();
    public SynchronousUiDeliveryBus Bus { get; }
    public IBoardRepository Boards { get; }
    public ICanvasItemRepository Items => _services.GetRequiredService<ICanvasItemRepository>();
    public IConnectionRepository Connections => _services.GetRequiredService<IConnectionRepository>();
    public BoardWorkspaceService Workspace { get; }
    public MainViewModel Main { get; private set; } = null!;
    public BoardViewModel Board => Main.Board;

    /// <summary>The per-pad undo history of the last built main view model (as in the app).</summary>
    public CanvasChangeHistory History { get; private set; } = null!;

    public ISettingsService Settings => _services.GetRequiredService<ISettingsService>();

    public IVaultStorageService Vault => _services.GetRequiredService<IVaultStorageService>();

    private IDialogService? _dialogs;
    private ICardLanguagePort? _cardLanguage;
    private ISpatialConversationPort? _conversation;
    private IRelatedCardsPort? _relatedCards;
    private ISpatialAudioWorkflowPort? _spatialAudio;
    private ICardClassifierPort? _cardClassifier;
    private ISpatialVisionWorkflowPort? _spatialVision;
    private IAiTextAssistant? _textAssistant;
    private IAskPadsPort? _askPads;
    private IPadChatPort? _padChat;
    private ITokenCounterPort? _tokens;
    private App.AskText.AskTextViewModel? _askText;
    private bool _withAppServices;
    private App.Elements.ElementTools? _tools;
    private Func<PadWorkspaceHarness, IServiceProvider>? _appServices;

    public IServiceProvider Services => _services;

    public static async Task<PadWorkspaceHarness> CreateAsync(
        Func<IBoardRepository, IBoardRepository>? wrapBoards = null,
        IDialogService? dialogs = null,
        ICardLanguagePort? cardLanguage = null,
        ISpatialConversationPort? conversation = null,
        IRelatedCardsPort? relatedCards = null,
        ISpatialAudioWorkflowPort? spatialAudio = null,
        ICardClassifierPort? cardClassifier = null,
        ISpatialVisionWorkflowPort? spatialVision = null,
        IAiTextAssistant? textAssistant = null,
        IAskPadsPort? askPads = null,
        IPadChatPort? padChat = null,
        ITokenCounterPort? tokens = null,
        App.AskText.AskTextViewModel? askText = null,
        bool withAppServices = false,
        Func<PadWorkspaceHarness, IServiceProvider>? appServices = null,
        App.Elements.ElementTools? tools = null)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaPadTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") });
        var clipboard = new FakeClipboardPort();
        services.AddSingleton<IClipboardPort>(clipboard);
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();

        IBoardRepository boards = provider.GetRequiredService<IBoardRepository>();
        var harness = new PadWorkspaceHarness(root, provider, wrapBoards?.Invoke(boards) ?? boards)
        {
            _dialogs = dialogs,
            _cardLanguage = cardLanguage,
            _conversation = conversation,
            _relatedCards = relatedCards,
            _spatialAudio = spatialAudio,
            _cardClassifier = cardClassifier,
            _spatialVision = spatialVision,
            _textAssistant = textAssistant,
            _askPads = askPads,
            _padChat = padChat,
            _tokens = tokens,
            _askText = askText,
            _withAppServices = withAppServices,
            _appServices = appServices,
            _tools = tools
        };
        harness.Main = harness.BuildMainViewModel();
        return harness;
    }

    /// <summary>Creates a pad with a distinct creation time so ordering is deterministic.</summary>
    public async Task<Board> CreatePadAsync(string title)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        return await Workspace.CreateBoardAsync(title);
    }

    public async Task<Board> ReloadAsync(Guid boardId) =>
        await Workspace.GetBoardAsync(boardId) ?? throw new InvalidOperationException("Pad vanished.");

    /// <summary>The pad's lines as they are stored now.</summary>
    public Task<IReadOnlyList<CanvasConnection>> ReloadConnectionsAsync(Guid boardId) =>
        _services.GetRequiredService<IConnectionRepository>().GetByBoardIdAsync(boardId);

    public PadRowViewModel Row(PadSectionViewModel section, Guid boardId) =>
        section.Rows.Single(r => r.Pad.Id == boardId);

    public IReadOnlyList<string> Titles(PadSectionViewModel section) =>
        section.Rows.Select(r => r.Pad.Title).ToList();

    public BoardFolderViewModel Folder(string name) =>
        Main.Folders.Single(f => f.Name == name);

    public async ValueTask DisposeAsync()
    {
        // Open tabs are written to ui-state.json in the background: let the last writes finish before deleting the folder.
        foreach (MainViewModel vm in _restarts.Prepend(Main))
        {
            await vm.FlushTabsSaveAsync();
        }

        Main.Dispose();
        await _services.DisposeAsync();
        for (int attempt = 0; attempt < 40; attempt++)
        {
            SqliteConnection.ClearAllPools(); // each time: a save that was still running gives its connection back to the pool later
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 39)
            {
                await Task.Delay(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 39)
            {
                await Task.Delay(50);
            }
        }
    }

    /// <summary>A second MainViewModel over the same database and UI-state file (simulates restarting the app).</summary>
    public MainViewModel CreateAnotherMainViewModel()
    {
        MainViewModel vm = BuildMainViewModel();
        _restarts.Add(vm);
        return vm;
    }

    private MainViewModel BuildMainViewModel()
    {
        ISettingsService settings = _services.GetRequiredService<ISettingsService>();
        IVaultStorageService vault = _services.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository items = _services.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connections = _services.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = _services.GetRequiredService<IOperationTracker>();
        IAiCapabilities ai = _services.GetRequiredService<IAiCapabilities>();

        var notifications = new NotificationCenterViewModel(Bus, Clipboard, Clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), Shell, settings, Bus, notifications, NullLogger<QuickPreviewViewModel>.Instance,
            related: new App.RelatedCards.RelatedCardsViewModel(_relatedCards ?? _services.GetRequiredService<IRelatedCardsPort>()), askText: _askText);
        var capture = new ItemCaptureService(items, connections, vault, Clipboard, Clock, NullLogger<ItemCaptureService>.Instance, ops);
        var selection = new SpatialSelectionService(items, connections, vault, Clock, ops);
        // As in the app: the ONE undo history and the shared card-graph rewriter, the clipboard and the Arabic text tools.
        History = new CanvasChangeHistory(items, connections, vault);
        var rewriter = new CardGraphRewriter(items, connections, vault, Clock, History, DefaultCardPlainTextProvider.Instance);
        var board = new BoardViewModel(Workspace, capture, selection, vault, Shell, Clock, settings, ops, Bus, notifications, preview, NullLogger<BoardViewModel>.Instance,
            dialogService: _dialogs, cardLanguage: _cardLanguage, spatialConversation: _conversation, spatialAudio: _spatialAudio, cardClassifier: _cardClassifier, spatialVision: _spatialVision, textAssistant: _textAssistant, tokenCounter: _tokens, cardGraph: rewriter, history: History, clipboard: Clipboard, bidi: _services.GetService<IBidiTextPort>(), cleaner: _services.GetService<ITextCleanerPort>(), appServices: _appServices?.Invoke(this) ?? (_withAppServices ? _services : null), elementTools: _tools);
        board.AttachConversion(new Maswadda.Application.Elements.Conversion.ElementConversionService(
            Maswadda.Application.Elements.Conversion.ElementConversionRegistry.CreateDefault(), Clock));
        var settingsVm = new SettingsViewModel(settings, ai, Shell, Bus, notifications, NullLogger<SettingsViewModel>.Instance);
        var operations = new OperationsProgressViewModel(Bus, ops, NullLogger<OperationsProgressViewModel>.Instance);
        var workbench = new AiWorkbenchViewModel(settings, ai, ops, Clipboard, Bus, notifications, board, settingsVm, NullLogger<AiWorkbenchViewModel>.Instance);
        return new MainViewModel(
            Workspace,
            vault,
            _services.GetRequiredService<IAudioRecorderPort>(),
            Shell,
            settings,
            ai,
            ops,
            Bus,
            board,
            preview,
            notifications,
            operations,
            settingsVm,
            workbench,
            NullLogger<MainViewModel>.Instance,
            uiState: _services.GetRequiredService<IUiStateStore>(),
            clipboard: Clipboard,
            placeholderText: _services.GetService<IPlaceholderTextPort>(),
            linkSuggestions: new App.RelatedCards.LinkSuggestionsViewModel(board, _relatedCards ?? _services.GetRequiredService<IRelatedCardsPort>(), notifications),
            askPads: _askPads is null ? null : new App.AskPads.AskPadsViewModel(_askPads, board, Bus, notifications),
            padChat: _padChat is null ? null : new App.PadChat.PadChatViewModel(_padChat, board, settings, Bus, notifications, _tokens));
    }
}
