using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp;

/// <summary>
/// Posted after MCP tools, web research or the importer changed a board through the repositories, so the canvas reloads
/// it when it is the open board.
/// </summary>
public sealed record BoardContentChangedMessage(Guid BoardId, string Source, IReadOnlyList<Guid> ChangedItemIds);

/// <summary>A card to create or update (null fields keep their current value on update).</summary>
public sealed record CardUpsertRequest
{
    public Guid? CardId { get; init; }
    public CanvasItemType? Type { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public string? FilePath { get; init; }

    /// <summary>FilePath is a vault-relative path of a file Maswadda wrote (the card becomes vault-managed).</summary>
    public bool FileIsInVault { get; init; }
    public string? CodeLanguage { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public string? AccentColor { get; init; }
    public string? BackgroundColor { get; init; }
    public string? TextColor { get; init; }
    public string? BorderColor { get; init; }
    public bool? Collapsed { get; init; }
    public bool? IsTask { get; init; }
    public bool? TaskDone { get; init; }
    public bool? RightToLeft { get; init; }
}

/// <summary>The board operations behind the MCP tools, web research and the importer: one place, UI-free, through the repositories.</summary>
public sealed class McpBoardService
{
    private const double PlacementGap = 40.0;

    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly ItemCaptureService _capture;
    private readonly IDateTimeProvider _clock;
    private readonly IUiDeliveryBus? _bus;
    private readonly IActiveBoardContext? _active;

    public McpBoardService(
        IBoardRepository boards,
        ICanvasItemRepository items,
        IConnectionRepository connections,
        ItemCaptureService capture,
        IDateTimeProvider clock,
        IUiDeliveryBus? bus = null,
        IActiveBoardContext? active = null)
    {
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _bus = bus;
        _active = active;
    }

    public Guid? ActiveBoardId => _active?.ActiveBoardId;

    public Task<IReadOnlyList<Board>> GetBoardsAsync(CancellationToken ct = default) => _boards.GetAllAsync(ct);

    public Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) => _boards.GetFoldersAsync(ct);

    /// <summary>The given board, else the open one, else the first; fails with not_found.</summary>
    public async Task<Board> ResolveBoardAsync(Guid? boardId, CancellationToken ct = default)
    {
        Guid? target = boardId ?? ActiveBoardId;
        if (target is { } id)
        {
            return await _boards.GetByIdAsync(id, ct).ConfigureAwait(false)
                ?? throw McpToolException.NotFound($"No board with id {id}. Call maswadda_board_tree to list boards.");
        }

        IReadOnlyList<Board> all = await _boards.GetAllAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault() ?? throw McpToolException.NotFound("Maswadda has no boards yet.");
    }

    public async Task<BoardSnapshot> LoadAsync(Guid boardId, CancellationToken ct = default)
    {
        Board board = await ResolveBoardAsync(boardId, ct).ConfigureAwait(false);
        Task<IReadOnlyList<CanvasItem>> items = _items.GetByBoardIdAsync(board.Id, ct);
        Task<IReadOnlyList<CanvasConnection>> connections = _connections.GetByBoardIdAsync(board.Id, ct);
        await Task.WhenAll(items, connections).ConfigureAwait(false);
        return new BoardSnapshot(board, items.Result, connections.Result);
    }

    public async Task<CanvasItem> GetCardAsync(Guid cardId, CancellationToken ct = default) =>
        await _items.GetByIdAsync(cardId, ct).ConfigureAwait(false)
        ?? throw McpToolException.NotFound($"No card with id {cardId}.");

    public Task<IReadOnlyList<SearchMatch>> SearchAsync(string query, Guid? boardId, CancellationToken ct = default) =>
        _items.SearchAsync(query, boardId, ct);

    /// <summary>Creates a card (type required) or updates one (card id given); returns the saved card and whether it is new.</summary>
    public Task<(CanvasItem Card, bool Created)> UpsertCardAsync(Guid boardId, CardUpsertRequest request, CancellationToken ct = default) =>
        CardWrites.OneByOneAsync(_items, () => UpsertCardCoreAsync(boardId, request, ct), ct);

    private async Task<(CanvasItem Card, bool Created)> UpsertCardCoreAsync(Guid boardId, CardUpsertRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CanvasItem card;
        bool created;
        if (request.CardId is { } cardId)
        {
            card = await GetCardAsync(cardId, ct).ConfigureAwait(false);
            if (card.BoardId != boardId)
            {
                throw McpToolException.Invalid($"Card {cardId} is on another board ({card.BoardId}).");
            }

            if (request.Type is { } type && type != card.ItemType)
            {
                throw McpToolException.Invalid($"A card's type cannot change (it is {card.ItemType}); create a new card instead.");
            }

            created = false;
        }
        else
        {
            CanvasItemType type = request.Type ?? throw McpToolException.Invalid("'type' is required to create a card.");
            IReadOnlyList<CanvasItem> existing = await _items.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
            (double x, double y) = request.X is { } rx && request.Y is { } ry ? (rx, ry) : NextFreeSpot(existing);
            int z = existing.Count == 0 ? 0 : existing.Max(i => i.ZIndex) + 1;
            card = type == CanvasItemType.Link
                ? await _capture.CreateLinkAsync(boardId, request.Text ?? string.Empty, x, y, z, request.Title, ct).ConfigureAwait(false)
                : await _capture.CreateElementAsync(
                    boardId,
                    type,
                    x,
                    y,
                    zIndex: z,
                    title: request.Title,
                    textContent: request.Text,
                    filePath: request.FilePath,
                    originalFileName: request.FilePath is null ? null : Path.GetFileName(request.FilePath),
                    codeLanguage: request.CodeLanguage,
                    borderColor: request.BorderColor,
                    backgroundColor: request.BackgroundColor,
                    ct: ct).ConfigureAwait(false);
            created = true;
        }

        CanvasItem before = CanvasItemCopy.Clone(card);
        Apply(card, request, created);
        CanvasChangeSet change = await PanelRules.FollowAsync(
            _items, new CanvasChangeSet("Card", created ? [] : [before], [card], [], []), isDecided: false, _clock.UtcNow, ct).ConfigureAwait(false);
        await _items.SaveBatchAsync(change.ItemsAfter, ct).ConfigureAwait(false);
        return (card, created);
    }

    /// <summary>Connects two cards of a board (an existing edge with the same ends is returned instead of a duplicate).</summary>
    public async Task<(CanvasConnection Connection, bool Created)> ConnectAsync(
        Guid boardId,
        Guid sourceId,
        Guid targetId,
        string? label,
        ConnectionStyle style,
        CancellationToken ct = default)
    {
        if (sourceId == targetId)
        {
            throw McpToolException.Invalid("A card cannot connect to itself.");
        }

        await EnsureOnBoardAsync(boardId, sourceId, ct).ConfigureAwait(false);
        await EnsureOnBoardAsync(boardId, targetId, ct).ConfigureAwait(false);
        IReadOnlyList<CanvasConnection> existing = await _connections.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
        if (existing.FirstOrDefault(c => c.SourceItemId == sourceId && c.TargetItemId == targetId) is { } same)
        {
            if (label is not null && label != same.Label)
            {
                same.UpdateLabel(label);
                await _connections.SaveAsync(same, ct).ConfigureAwait(false);
            }

            return (same, false);
        }

        CanvasConnection connection = CanvasConnection.Create(boardId, sourceId, targetId, _clock.UtcNow, label, style);
        await _connections.SaveAsync(connection, ct).ConfigureAwait(false);
        return (connection, true);
    }

    /// <summary>Removes edges by id, or every edge from source to target; returns how many were removed.</summary>
    public async Task<int> DisconnectAsync(Guid boardId, Guid? connectionId, Guid? sourceId, Guid? targetId, CancellationToken ct = default)
    {
        IReadOnlyList<CanvasConnection> existing = await _connections.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
        List<CanvasConnection> doomed = connectionId is { } id
            ? [.. existing.Where(c => c.Id == id)]
            : [.. existing.Where(c => c.SourceItemId == sourceId && c.TargetItemId == targetId)];
        foreach (CanvasConnection connection in doomed)
        {
            await _connections.DeleteAsync(connection.Id, ct).ConfigureAwait(false);
        }

        return doomed.Count;
    }

    /// <summary>Tells the canvas the board changed (it reloads when the board is open).</summary>
    public void NotifyChanged(Guid boardId, string source, IReadOnlyList<Guid>? changedItemIds = null) =>
        _bus?.Post(new BoardContentChangedMessage(boardId, source, changedItemIds ?? []));

    /// <summary>A spot to the right of everything on the board (top-aligned), or near the origin on an empty board.</summary>
    public static (double X, double Y) NextFreeSpot(IReadOnlyList<CanvasItem> existing)
    {
        if (existing.Count == 0)
        {
            return (120, 120);
        }

        double right = existing.Max(i => i.Bounds.X + i.Bounds.Width);
        double top = existing.Min(i => i.Bounds.Y);
        return (right + PlacementGap, top);
    }

    private async Task EnsureOnBoardAsync(Guid boardId, Guid cardId, CancellationToken ct)
    {
        CanvasItem card = await GetCardAsync(cardId, ct).ConfigureAwait(false);
        if (card.BoardId != boardId)
        {
            throw McpToolException.Invalid($"Card {cardId} is not on board {boardId}.");
        }
    }

    private void Apply(CanvasItem card, CardUpsertRequest request, bool created)
    {
        DateTimeOffset now = _clock.UtcNow;
        if (created && request.FileIsInVault && !string.IsNullOrWhiteSpace(request.FilePath))
        {
            card.ConvertToVaultManaged(request.FilePath, null, now);
        }

        if (!created)
        {
            if (!string.IsNullOrWhiteSpace(request.Title))
            {
                card.Rename(request.Title, now);
            }

            if (request.Text is not null)
            {
                card.UpdateText(request.Text, now);
                AutoCodeLanguage.Follow(card, now);
            }

            if (request.CodeLanguage is not null)
            {
                card.SetCodeLanguage(request.CodeLanguage, now);
            }

            if (request.BackgroundColor is not null)
            {
                card.SetBackgroundColor(request.BackgroundColor, now);
            }

            if (request.BorderColor is not null)
            {
                card.SetBorderColor(request.BorderColor, now);
            }
        }

        if (!created && (request.X is not null || request.Y is not null))
        {
            card.MoveTo(request.X ?? card.Bounds.X, request.Y ?? card.Bounds.Y, now);
        }

        if (request.Width is not null || request.Height is not null)
        {
            card.Resize(request.Width ?? card.Bounds.Width, request.Height ?? card.Bounds.Height, now);
        }

        if (request.AccentColor is not null)
        {
            card.SetAccentColor(request.AccentColor, now);
        }

        if (request.TextColor is not null)
        {
            card.SetTextColor(request.TextColor, now);
        }

        if (request.Collapsed is { } collapsed)
        {
            card.SetCollapsed(collapsed, now);
        }

        if (request.IsTask is { } isTask)
        {
            card.SetTask(isTask, now);
        }

        if (request.TaskDone is { } done)
        {
            card.SetTaskDone(done, now);
        }

        if (request.RightToLeft is { } rtl)
        {
            card.SetTextAlignment(rtl ? ItemTextAlignment.Right : ItemTextAlignment.Left, now);
        }
    }
}
