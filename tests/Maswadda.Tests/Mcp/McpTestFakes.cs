using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.Infrastructure.Ai;
using System.Text.Json.Nodes;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Tests.Mcp;

internal sealed class TestSettingsService(AppSettings? initial = null) : ISettingsService
{
    public AppSettings Current { get; private set; } = initial ?? AppSettings.Default;

    public event Action<AppSettings>? SettingsChanged;

    public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        SettingsChanged?.Invoke(settings);
        return Task.CompletedTask;
    }

    public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        Current = AppSettings.Default;
        return Task.FromResult(Current);
    }
}

internal sealed class InMemoryBoardRepository : IBoardRepository
{
    private readonly ConcurrentDictionary<Guid, Board> _boards = new();
    private readonly ConcurrentDictionary<Guid, BoardFolder> _folders = new();

    public Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Board>>([.. _boards.Values.OrderBy(b => b.SortOrder).ThenBy(b => b.CreatedAt)]);

    public Task<Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default) => Task.FromResult(_boards.GetValueOrDefault(boardId));

    public Task SaveAsync(Board board, CancellationToken ct = default)
    {
        _boards[board.Id] = board;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid boardId, CancellationToken ct = default)
    {
        _boards.TryRemove(boardId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BoardFolder>>([.. _folders.Values]);

    public Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default)
    {
        _folders[folder.Id] = folder;
        return Task.CompletedTask;
    }
}

internal sealed class RecordingBus : IUiDeliveryBus
{
    private readonly ConcurrentQueue<object> _posted = new();

    public IReadOnlyList<object> Posted => [.. _posted];

    public void Post<TMessage>(TMessage message) where TMessage : class => _posted.Enqueue(message);

    public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class
    {
        _posted.Enqueue(message);
        return Task.CompletedTask;
    }

    public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
    {
        uiAction();
        return Task.CompletedTask;
    }

    public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class FakeActiveBoard : IActiveBoardContext
{
    public Guid? ActiveBoardId { get; set; }
}

internal sealed class FakeConfirmationPrompt(bool answer) : IMcpConfirmationPrompt
{
    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        Asked.Add(message);
        return Task.FromResult(answer);
    }
}

internal sealed class FakeMediaPorts : IVisionOcrPort, IAudioTranscriptionPort, ISpatialConversationPort, IAiTextAssistant, ICitedAnswerPort
{
    public string OcrText { get; set; } = "مرحبا OCR text";
    public string Transcript { get; set; } = "voice note transcript";
    public List<string> Prompts { get; } = [];
    public bool SummarizeWorks { get; set; } = true;

    public Task<AiResult<string>> ExtractTextOrDescribeAsync(string imagePath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Ok(OcrText));

    public Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Ok(Transcript));

    public Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(string prompt, int maxNodes = 8, CancellationToken ct = default) =>
        Task.FromResult(AiResult<MindMapGraphResult>.Fail("not used"));

    public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(IReadOnlyList<ConversationTurnInput> ancestorHistory, string prompt, bool enableThinking = true, CancellationToken ct = default)
    {
        Prompts.Add($"{ancestorHistory.Count}|{prompt}|{enableThinking}");
        return Task.FromResult(AiResult<BranchedReplyResult>.Ok(new BranchedReplyResult($"reply to {prompt}", enableThinking ? "thought" : null, 12.5)));
    }

    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        Prompts.Add(string.Join("\n", texts));
        return Task.FromResult(SummarizeWorks ? AiResult<string>.Ok($"summary of {texts.Count} texts") : AiResult<string>.NotConfigured());
    }

    public Task<AiResult<string>> AnswerAsync(string question, IReadOnlyList<AnswerSource> sources, CancellationToken ct = default)
    {
        Prompts.Add($"{question}|{string.Join("|", sources.Select(s => s.Label))}");
        return Task.FromResult(SummarizeWorks ? AiResult<string>.Ok($"answer from {sources.Count} sources [1]") : AiResult<string>.NotConfigured());
    }

    public Task<AiResult<string>> AnswerAsync(string question, IReadOnlyList<AnswerSource> sources, IProgress<string>? preview, CancellationToken ct = default)
    {
        preview?.Report("answer from");
        return AnswerAsync(question, sources, ct);
    }

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Ok($"{instruction}: {text}"));
}

internal sealed class FakeRepoRunner : IRepoCommandRunner
{
    public List<(string Folder, string Command, IReadOnlyList<string> Programs, TimeSpan Timeout)> Calls { get; } = [];

    public Task<RepoCommandResult> RunAsync(string workingDirectory, string commandLine, IReadOnlyList<string> allowedPrograms, TimeSpan timeout, CancellationToken ct = default)
    {
        Calls.Add((workingDirectory, commandLine, allowedPrograms, timeout));
        return Task.FromResult(new RepoCommandResult(0, false, "On branch main\nnothing to commit", TimeSpan.FromMilliseconds(120), false));
    }
}

/// <summary>Smart invert that returns a tiny PNG-like payload (stands in for G's image core).</summary>
internal sealed class FakeInvert : IImageSmartInvertPort
{
    public Task<AiResult<ImageInvertAnalysis>> AnalyzeAsync(string imagePath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ImageInvertAnalysis>.Ok(new ImageInvertAnalysis(true, 0.9, 0.9, 0.1)));

    public Task<AiResult<byte[]>> RenderInvertedAsync(string imagePath, int maxDimension = 2048, CancellationToken ct = default) =>
        Task.FromResult(AiResult<byte[]>.Ok(new byte[] { 137, 80, 78, 71 }));
}

/// <summary>An HTTP handler answering from a URL → (status, body) map; any other URL answers 404 (no real network).</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes = new(StringComparer.Ordinal);

    public List<string> Requested { get; } = [];

    public FakeHttpHandler Route(string url, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[url] = (status, body);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.ToString();
        Requested.Add(url);
        (HttpStatusCode status, string body) = _routes.TryGetValue(url, out var route) ? route : (HttpStatusCode.NotFound, "not found");
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request });
    }
}

/// <summary>Everything a tool test needs, wired with in-memory fakes.</summary>
internal sealed class McpTestContext
{
    public McpTestContext(AppSettings? settings = null, IMcpConfirmationPrompt? prompt = null)
    {
        Settings = new TestSettingsService(settings);
        Clock = new FakeDateTimeProvider();
        VaultRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaMcpTests_{Guid.NewGuid():N}");
        Vault = new FakeVaultStorageService(VaultRoot);
        var capture = new ItemCaptureService(Items, Connections, Vault, new FakeClipboardPort(), Clock, NullLogger<ItemCaptureService>.Instance);
        Boards = new McpBoardService(BoardRepository, Items, Connections, capture, Clock, Bus, Active);
        Guard = new McpSessionGuard(Settings, prompt);
        Services = new McpToolServices(Guard, Monitor);
        Media = new McpMediaTextService(Vault, Fakes, Fakes);
    }

    public TestSettingsService Settings { get; }
    public FakeDateTimeProvider Clock { get; }
    public string VaultRoot { get; }
    public FakeVaultStorageService Vault { get; }
    public InMemoryBoardRepository BoardRepository { get; } = new();
    public InMemoryCanvasItemRepository Items { get; } = new();
    public InMemoryConnectionRepository Connections { get; } = new();
    public RecordingBus Bus { get; } = new();
    public FakeActiveBoard Active { get; } = new();
    public McpActivityMonitor Monitor { get; } = new();
    public McpBoardService Boards { get; }
    public McpSessionGuard Guard { get; }
    public McpToolServices Services { get; }
    public FakeMediaPorts Fakes { get; } = new();
    public McpMediaTextService Media { get; }
    public FakeRepoRunner Runner { get; } = new();

    public MediaProcessTool MediaCore => new(Items, Vault, new NoOpIdrakExtrasServices(), new NoOpIdrakExtrasServices(), new NoOpAiServices(), new NoOpAiServices(), new FakeInvert());

    public static TextUtilsTool TextCore()
    {
        var tools = new IdrakTextToolsService(NullLogger<IdrakTextToolsService>.Instance);
        return new TextUtilsTool(new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance), tools, tools);
    }

    public async Task<Board> AddBoardAsync(string title = "Plan", bool open = true)
    {
        Board board = Board.Create(title, "Ship the MCP feature", Clock.UtcNow);
        await BoardRepository.SaveAsync(board);
        if (open)
        {
            Active.ActiveBoardId = board.Id;
        }

        return board;
    }

    public async Task<CanvasItem> AddCardAsync(Board board, CanvasItemType type, string title, string? text = null, double x = 0, double y = 0, string? filePath = null)
    {
        CanvasItem item = CanvasItem.Create(board.Id, type, title, CanvasRect.Create(x, y, 280, 170), filePath is null ? StorageMode.Inline : StorageMode.ExternalLinked,
            Clock.UtcNow, textContent: text, filePath: filePath);
        await Items.SaveAsync(item);
        return item;
    }

    public string WriteTempFile(string name, byte[]? content = null)
    {
        Directory.CreateDirectory(VaultRoot);
        string path = Path.Combine(VaultRoot, name);
        File.WriteAllBytes(path, content ?? [0x52, 0x49, 0x46, 0x46]);
        return path;
    }

    public McpToolCatalog Catalog(IMcpClientHub? hub = null)
    {
        McpToolCatalog? catalog = null;
        catalog = new McpToolCatalog(
        [
            new BoardTreeTool(Services, Boards),
            new CardUpsertTool(Services, Boards),
            new GraphConnectTool(Services, Boards),
            new BoardExportTool(Services, Boards, Media),
            new SearchBoardsTool(Services, Boards),
            new MediaOcrTool(Services, Boards, Media),
            new AudioTranscribeTool(Services, Boards, Media),
            new ModelTool(Services, Fakes, Fakes),
            new StatusTool(Services, Monitor, () => catalog!, hub),
            new RepoCommandTool(Services, Boards, Settings, Runner),
            new MediaProcessMcpTool(Services, MediaCore, Boards),
            new TextUtilsMcpTool(Services, TextCore(), Boards)
        ]);
        return catalog;
    }

    public static JsonObject Args(object value) => (JsonObject)JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value))!;

    public static JsonNode Json(McpToolResult result) => JsonNode.Parse(result.Content)!;
}
