using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.CanvasIntelligence;

/// <summary>In-memory board repository for canvas-intelligence tests.</summary>
internal sealed class InMemoryBoardRepository : IBoardRepository
{
    private readonly List<Board> _boards = [];

    public Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Board>>([.. _boards]);

    public Task<Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default) =>
        Task.FromResult(_boards.FirstOrDefault(b => b.Id == boardId));

    public Task SaveAsync(Board board, CancellationToken ct = default)
    {
        _boards.RemoveAll(b => b.Id == board.Id);
        _boards.Add(board);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid boardId, CancellationToken ct = default)
    {
        _boards.RemoveAll(b => b.Id == boardId);
        return Task.CompletedTask;
    }
}

/// <summary>Embedding port double: returns caller-defined vectors and records every text it was asked to embed.</summary>
internal sealed class FakeEmbeddingPort(Func<string, float[]> embed) : ITextEmbeddingPort
{
    public List<string> SeenTexts { get; } = [];
    public int Calls { get; private set; }

    public Task<AiResult<IReadOnlyList<float[]>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        Calls++;
        SeenTexts.AddRange(texts);
        return Task.FromResult(AiResult<IReadOnlyList<float[]>>.Ok([.. texts.Select(embed)]));
    }
}

/// <summary>Embedding port that cannot run (model missing / AI off).</summary>
internal sealed class UnavailableEmbeddingPort(string reason) : ITextEmbeddingPort
{
    public Task<AiResult<IReadOnlyList<float[]>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(new AiResult<IReadOnlyList<float[]>>(AiCapabilityStatus.NotConfigured, null, reason));
}

/// <summary>Chat port double for group naming.</summary>
internal sealed class FakeLanguagePort(Func<string, AiResult<string>> condense) : ICardLanguagePort
{
    public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.NotConfigured());

    public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) =>
        Task.FromResult(condense(text));

    public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.NotConfigured());
}

/// <summary>Wires repositories, history and the rewriter over in-memory stores.</summary>
internal sealed class CardGraphFixture : IDisposable
{
    private readonly string _vaultRoot = Path.Combine(Path.GetTempPath(), "maswadda-k1-tests", Guid.NewGuid().ToString("N"));

    public CardGraphFixture()
    {
        Vault = new FakeVaultStorageService(_vaultRoot);
        History = new CanvasChangeHistory(Items, Connections);
        Rewriter = new CardGraphRewriter(Items, Connections, Vault, Clock, History, DefaultCardPlainTextProvider.Instance);
    }

    public InMemoryBoardRepository Boards { get; } = new();
    public InMemoryCanvasItemRepository Items { get; } = new();
    public InMemoryConnectionRepository Connections { get; } = new();
    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
    public FakeVaultStorageService Vault { get; }
    public CanvasChangeHistory History { get; }
    public CardGraphRewriter Rewriter { get; }

    public async Task<Board> AddBoardAsync(string title)
    {
        Board board = Board.Create(title, null, Clock.UtcNow);
        await Boards.SaveAsync(board);
        return board;
    }

    public async Task<CanvasItem> AddCardAsync(
        Guid boardId,
        string title,
        string? text,
        CanvasItemType type = CanvasItemType.Text,
        double x = 0,
        double y = 0,
        Action<CanvasItem>? configure = null)
    {
        CanvasItem item = CanvasItem.Create(boardId, type, title, CanvasRect.Create(x, y, 240, 120), StorageMode.Inline, Clock.UtcNow, textContent: text);
        configure?.Invoke(item);
        await Items.SaveAsync(item);
        return item;
    }

    public async Task<CanvasConnection> ConnectAsync(Guid boardId, Guid from, Guid to, string? label = null)
    {
        CanvasConnection line = CanvasConnection.Create(boardId, from, to, Clock.UtcNow, label);
        await Connections.SaveAsync(line);
        return line;
    }

    public CardEmbeddingIndex Index(ITextEmbeddingPort? port = null) => new(DefaultCardPlainTextProvider.Instance, port);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_vaultRoot))
            {
                Directory.Delete(_vaultRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of the temp vault.
        }
    }
}

/// <summary>Small deterministic "topic" embedder: one axis per known keyword family.</summary>
internal static class TopicVectors
{
    private static readonly string[][] Families =
    [
        ["physics", "quantum", "electron", "photon", "energy"],
        ["recipe", "flour", "sugar", "oven", "bake"],
        ["travel", "flight", "hotel", "passport", "trip"]
    ];

    public static float[] Embed(string text)
    {
        var v = new float[Families.Length + 1];
        string lower = text.ToLowerInvariant();
        for (int f = 0; f < Families.Length; f++)
        {
            v[f] = Families[f].Count(w => lower.Contains(w, StringComparison.Ordinal));
        }

        v[^1] = 0.05f; // keeps every vector non-zero
        return v;
    }
}
