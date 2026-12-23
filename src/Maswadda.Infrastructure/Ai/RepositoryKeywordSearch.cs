using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// The default <see cref="IHybridSearchPort"/> when the Idrak AI module is not registered: the database's full-text
/// search over every pad, keyword-only.
/// </summary>
public sealed class RepositoryKeywordSearch(ICanvasItemRepository items) : IHybridSearchPort
{
    private const string Notice = "Keyword search only: the AI module that searches by meaning is not installed.";

    public HybridSearchStatus Status { get; } = new(0, HybridSearchMode.KeywordOnly, null, Notice, false);

    public event Action<HybridSearchStatus>? StatusChanged
    {
        add { }
        remove { }
    }

    public async Task<HybridSearchResult> SearchAsync(string query, int top = 20, Guid? boardId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new HybridSearchResult([], HybridSearchMode.KeywordOnly, Notice);
        }

        IReadOnlyList<SearchMatch> matches = await items.SearchAsync(query, boardId, ct).ConfigureAwait(false);
        return new HybridSearchResult(
            [.. matches.Take(Math.Max(1, top)).Select((m, i) => new HybridSearchHit(m.BoardId, m.ItemId, m.ItemType, m.ItemTitle, m.Snippet ?? string.Empty, 1.0 / (i + 1), i + 1, null))],
            HybridSearchMode.KeywordOnly,
            Notice);
    }

    public Task RebuildAsync(CancellationToken ct = default) => Task.CompletedTask;
}
