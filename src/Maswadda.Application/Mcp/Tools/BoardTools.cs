using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Tools;

/// <summary>maswadda_board_tree: folders, boards, and one board's cards and edges (the only JSON reader of a board).</summary>
public sealed class BoardTreeTool(McpToolServices services, McpBoardService boards) : McpTool<BoardTreeTool.Args>(services)
{
    private const int PreviewLength = 160;

    public override string Name => "maswadda_board_tree";

    public override string Description =>
        "List Maswadda's folders and boards, and one board's cards (id, type, title, position, size, task state, text) and " +
        "connections. Call this first to learn the layout and ids before changing a board.";

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        IReadOnlyList<BoardFolder> folders = await boards.GetFoldersAsync(ct).ConfigureAwait(false);
        IReadOnlyList<Board> all = await boards.GetBoardsAsync(ct).ConfigureAwait(false);
        Guid? open = boards.ActiveBoardId;
        BoardDetail? detail = null;
        if (args.IncludeItems && all.Count > 0)
        {
            BoardSnapshot snapshot = await boards.LoadAsync((await boards.ResolveBoardAsync(args.BoardId, ct).ConfigureAwait(false)).Id, ct).ConfigureAwait(false);
            detail = new BoardDetail(
                snapshot.Board.Id,
                snapshot.Board.Title,
                snapshot.Board.Description,
                [.. snapshot.Items.OrderBy(i => i.ZIndex).Select(i => CardView.From(i, args.IncludeText ? null : PreviewLength))],
                [.. snapshot.Connections.Select(c => new EdgeView(c.Id, c.SourceItemId, c.TargetItemId, c.Label, c.Style.ToString().ToLowerInvariant()))]);
        }

        return new TreeResult(
            [.. folders.OrderBy(f => f.SortOrder).Select(f => new FolderView(f.Id, f.Name))],
            [.. all.OrderByDescending(b => b.IsPinned).ThenBy(b => b.SortOrder).Select(b => new BoardView(b.Id, b.Title, b.FolderId, b.IsPinned, b.Id == open))],
            detail);
    }

    public sealed class Args
    {
        [Description("Board whose cards and connections to include (default: the board open in Maswadda).")]
        public Guid? BoardId { get; init; }

        [Description("Include that board's cards and connections (default true).")]
        public bool IncludeItems { get; init; } = true;

        [Description("Include each card's full text instead of a 160-character preview (default false).")]
        public bool IncludeText { get; init; }
    }

    public sealed record TreeResult(IReadOnlyList<FolderView> Folders, IReadOnlyList<BoardView> Boards, BoardDetail? Board);

    public sealed record FolderView(Guid Id, string Name);

    public sealed record BoardView(Guid Id, string Title, Guid? FolderId, bool Pinned, bool IsOpen);

    public sealed record BoardDetail(Guid Id, string Title, string? Description, IReadOnlyList<CardView> Cards, IReadOnlyList<EdgeView> Connections);

    public sealed record EdgeView(Guid Id, Guid SourceId, Guid TargetId, string? Label, string Style);
}

/// <summary>A card as tool results show it.</summary>
public sealed record CardView(
    Guid Id,
    Guid BoardId,
    string Type,
    string Title,
    double X,
    double Y,
    double Width,
    double Height,
    bool IsTask,
    bool TaskDone,
    bool Collapsed,
    string? Language,
    string? FilePath,
    string? Text)
{
    /// <summary>The panel card this card is in.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PanelId { get; init; }

    public static CardView From(CanvasItem item, int? previewLength = null)
    {
        string? text = item.ItemType is CanvasItemType.Secret or CanvasItemType.Mail or CanvasItemType.Database or CanvasItemType.Environment or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command or CanvasItemType.McpTool or CanvasItemType.Event or CanvasItemType.Hook or CanvasItemType.AgenticCode or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.ExplainError or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.TodoFinder or CanvasItemType.LoadTest or CanvasItemType.Deploy ? null : CardGraph.DefaultCardPlainTextProvider.Readable(item);
        if (text is not null && previewLength is { } max && text.Length > max)
        {
            text = text[..max] + "…";
        }

        return new CardView(
            item.Id,
            item.BoardId,
            System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(item.ItemType.ToString()),
            item.Title,
            Math.Round(item.Bounds.X, 1),
            Math.Round(item.Bounds.Y, 1),
            Math.Round(item.Bounds.Width, 1),
            Math.Round(item.Bounds.Height, 1),
            item.IsTask,
            item.IsTaskDone,
            item.IsCollapsed,
            item.CodeLanguage,
            item.FilePath,
            string.IsNullOrEmpty(text) ? null : text)
        {
            PanelId = CardGraph.PanelRules.PanelOf(item)
        };
    }
}

/// <summary>Card kinds an MCP client may create (legacy kinds are migrated: markdown becomes a Code card in Markdown).</summary>
public enum McpCardType
{
    Text,
    Code,
    Markdown,
    BulletList,
    TreeView,
    TaskList,
    Link,
    FolderShortcut,
    AppShortcut,
    BoardPortal,
    Image,
    Audio,
    Video,
    Pdf,
    File
}

/// <summary>maswadda_card_upsert: create or update one card, including moving it and its task state.</summary>
public sealed class CardUpsertTool(McpToolServices services, McpBoardService boards) : McpTool<CardUpsertTool.Args>(services)
{
    private const string HexPattern = "^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$";

    public override string Name => "maswadda_card_upsert";

    public override string Description =>
        "Create a card on a board (give type) or update one (give card_id): title, text, position, size, colours, fold, " +
        "task / done state and right-to-left text. Text formats: bullet_list and tree_view take one item per line " +
        "(tree_view indents children with two spaces), task_list takes '[ ] item' / '[x] item' lines, link takes the URL, " +
        "code takes source with 'language'. File kinds (image, audio, video, pdf, file, folder_shortcut, app_shortcut) need file_path.";

    public override McpToolAccess Access => McpToolAccess.Write;

    protected override string? Validate(Args args)
    {
        if (args.CardId is null && args.Type is null)
        {
            return "Give 'type' to create a card, or 'card_id' to update one.";
        }

        if (args.CardId is null && args.Type is McpCardType.Image or McpCardType.Audio or McpCardType.Video or McpCardType.Pdf or McpCardType.File
                or McpCardType.FolderShortcut or McpCardType.AppShortcut)
        {
            if (string.IsNullOrWhiteSpace(args.FilePath))
            {
                return $"A {args.Type} card needs 'file_path'.";
            }

            bool folder = args.Type == McpCardType.FolderShortcut;
            if (folder ? !Directory.Exists(args.FilePath) : !File.Exists(args.FilePath))
            {
                return $"'{args.FilePath}' does not exist.";
            }
        }

        return null;
    }

    protected override string Summarize(Args args) =>
        args.CardId is { } id
            ? $"Update card {id}{(args.Title is null ? string.Empty : $" → title '{args.Title}'")}{(args.X is null && args.Y is null ? string.Empty : $" → move to ({args.X}, {args.Y})")}{(args.TaskDone is null ? string.Empty : $" → done = {args.TaskDone}")}."
            : $"Create a {args.Type} card '{args.Title ?? "(untitled)"}'{(args.Text is null ? string.Empty : $": {Preview(args.Text)}")}.";

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        Board board = await boards.ResolveBoardAsync(args.BoardId, ct).ConfigureAwait(false);
        (CanvasItemType? type, string? language) = args.Type switch
        {
            null => ((CanvasItemType?)null, args.Language),
            McpCardType.Markdown => (CanvasItemType.Code, "markdown"),
            { } t => (Enum.Parse<CanvasItemType>(t.ToString()), args.Language)
        };

        (CanvasItem card, bool created) = await boards.UpsertCardAsync(board.Id, new CardUpsertRequest
        {
            CardId = args.CardId,
            Type = type,
            Title = args.Title,
            Text = args.Text,
            FilePath = args.FilePath,
            CodeLanguage = language,
            X = args.X,
            Y = args.Y,
            Width = args.Width,
            Height = args.Height,
            AccentColor = args.AccentColor,
            BackgroundColor = args.BackgroundColor,
            TextColor = args.TextColor,
            BorderColor = args.BorderColor,
            Collapsed = args.Collapsed,
            IsTask = args.IsTask,
            TaskDone = args.TaskDone,
            RightToLeft = args.RightToLeft
        }, ct).ConfigureAwait(false);

        boards.NotifyChanged(board.Id, Name, [card.Id]);
        return new UpsertResult(created, CardView.From(card, 160));
    }

    private static string Preview(string text) => text.Length > 120 ? text[..120] + "…" : text;

    public sealed class Args
    {
        [Description("Board to work on (default: the board open in Maswadda).")]
        public Guid? BoardId { get; init; }

        [Description("Card to update; omit to create a new card.")]
        public Guid? CardId { get; init; }

        [Description("Kind of card to create (required when card_id is omitted; a card's kind never changes).")]
        public McpCardType? Type { get; init; }

        [Description("Card title.")]
        [StringLength(300)]
        public string? Title { get; init; }

        [Description("Card text (see the tool description for each kind's format).")]
        [StringLength(200_000)]
        public string? Text { get; init; }

        [Description("Code language for code cards (csharp, python, sql, json, markdown, ...).")]
        public string? Language { get; init; }

        [Description("File or folder on this machine for file-based kinds.")]
        public string? FilePath { get; init; }

        [Description("Left edge in canvas units (default on create: right of the existing cards).")]
        [Range(-1_000_000, 1_000_000)]
        public double? X { get; init; }

        [Description("Top edge in canvas units.")]
        [Range(-1_000_000, 1_000_000)]
        public double? Y { get; init; }

        [Description("Width in canvas units (at least 80).")]
        [Range(80, 10_000)]
        public double? Width { get; init; }

        [Description("Height in canvas units (at least 48).")]
        [Range(48, 10_000)]
        public double? Height { get; init; }

        [Description("Accent colour, #RRGGBB.")]
        [RegularExpression(HexPattern)]
        public string? AccentColor { get; init; }

        [Description("Background colour, #RRGGBB.")]
        [RegularExpression(HexPattern)]
        public string? BackgroundColor { get; init; }

        [Description("Text colour, #RRGGBB.")]
        [RegularExpression(HexPattern)]
        public string? TextColor { get; init; }

        [Description("Border colour, #RRGGBB.")]
        [RegularExpression(HexPattern)]
        public string? BorderColor { get; init; }

        [Description("Fold the card to its header.")]
        public bool? Collapsed { get; init; }

        [Description("Mark the card as a task (counts in the board's task progress).")]
        public bool? IsTask { get; init; }

        [Description("Mark the task done (also marks the card as a task).")]
        public bool? TaskDone { get; init; }

        [Description("Right-to-left text (Arabic).")]
        public bool? RightToLeft { get; init; }
    }

    public sealed record UpsertResult(bool Created, CardView Card);
}

/// <summary>Connection actions.</summary>
public enum McpConnectAction
{
    Connect,
    Disconnect
}

/// <summary>maswadda_graph_connect: add or remove mind-map edges between cards (edges only; moves and tasks are card_upsert).</summary>
public sealed class GraphConnectTool(McpToolServices services, McpBoardService boards) : McpTool<GraphConnectTool.Args>(services)
{
    public override string Name => "maswadda_graph_connect";

    public override string Description =>
        "Connect two cards of a board with a directed mind-map edge (optional label and style), or remove an edge by " +
        "connection_id or by its source and target. Connecting the same pair twice returns the existing edge.";

    public override McpToolAccess Access => McpToolAccess.Write;

    protected override string? Validate(Args args) => args.Action switch
    {
        McpConnectAction.Connect when args.SourceId is null || args.TargetId is null => "Connecting needs 'source_id' and 'target_id'.",
        McpConnectAction.Disconnect when args.ConnectionId is null && (args.SourceId is null || args.TargetId is null) =>
            "Disconnecting needs 'connection_id', or 'source_id' and 'target_id'.",
        _ => null
    };

    protected override string Summarize(Args args) => args.Action == McpConnectAction.Connect
        ? $"Connect card {args.SourceId} → {args.TargetId}{(args.Label is null ? string.Empty : $" labelled '{args.Label}'")}."
        : $"Remove the edge {(args.ConnectionId?.ToString() ?? $"{args.SourceId} → {args.TargetId}")}.";

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        Board board = await boards.ResolveBoardAsync(args.BoardId, ct).ConfigureAwait(false);
        if (args.Action == McpConnectAction.Disconnect)
        {
            int removed = await boards.DisconnectAsync(board.Id, args.ConnectionId, args.SourceId, args.TargetId, ct).ConfigureAwait(false);
            if (removed == 0)
            {
                throw McpToolException.NotFound("No such connection on this board.");
            }

            boards.NotifyChanged(board.Id, Name);
            return new { removed };
        }

        (CanvasConnection connection, bool created) = await boards
            .ConnectAsync(board.Id, args.SourceId!.Value, args.TargetId!.Value, args.Label, args.Style, ct)
            .ConfigureAwait(false);
        boards.NotifyChanged(board.Id, Name);
        return new ConnectResult(created, connection.Id, connection.SourceItemId, connection.TargetItemId, connection.Label);
    }

    public sealed class Args
    {
        [Description("connect (default) or disconnect.")]
        public McpConnectAction Action { get; init; } = McpConnectAction.Connect;

        [Description("Board to work on (default: the board open in Maswadda).")]
        public Guid? BoardId { get; init; }

        [Description("Card the edge starts at.")]
        public Guid? SourceId { get; init; }

        [Description("Card the edge points to.")]
        public Guid? TargetId { get; init; }

        [Description("Edge to remove (disconnect).")]
        public Guid? ConnectionId { get; init; }

        [Description("Edge label.")]
        [StringLength(120)]
        public string? Label { get; init; }

        [Description("Edge style: curved (default), straight or dashed.")]
        public ConnectionStyle Style { get; init; } = ConnectionStyle.Curved;
    }

    public sealed record ConnectResult(bool Created, Guid ConnectionId, Guid SourceId, Guid TargetId, string? Label);
}

/// <summary>Export formats.</summary>
public enum McpExportFormat
{
    Markdown,
    Spec,
    Png
}

/// <summary>maswadda_board_export: a board as topological Markdown, a gathered coding spec (pad-to-spec), or a PNG file.</summary>
public sealed class BoardExportTool(
    McpToolServices services,
    McpBoardService boards,
    McpMediaTextService media,
    IBoardRasterExportPort? raster = null) : McpTool<BoardExportTool.Args>(services)
{
    private const int MaxMediaCards = 12;

    public override string Name => "maswadda_board_export";

    public override string Description =>
        "Export a board (or some of its cards) as Markdown in connection order, as an agent-ready coding spec gathered " +
        "from its tasks, notes, code, links and media (format 'spec'), or as a PNG image file (returns its path). " +
        "include_media_text adds OCR of image cards and transcripts of voice notes (slower; local tiny models).";

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(10);

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        Board board = await boards.ResolveBoardAsync(args.BoardId, ct).ConfigureAwait(false);
        BoardSnapshot snapshot = await boards.LoadAsync(board.Id, ct).ConfigureAwait(false);
        if (args.CardIds is { Count: > 0 } subset)
        {
            HashSet<Guid> keep = [.. subset];
            snapshot = snapshot with
            {
                Items = [.. snapshot.Items.Where(i => keep.Contains(i.Id))],
                Connections = [.. snapshot.Connections.Where(c => keep.Contains(c.SourceItemId) && keep.Contains(c.TargetItemId))]
            };
        }

        if (args.Format == McpExportFormat.Png)
        {
            return await ExportPngAsync(snapshot, ct).ConfigureAwait(false);
        }

        IReadOnlyDictionary<Guid, string>? mediaText = args.IncludeMediaText
            ? await media.GatherAsync(BoardMarkdownExporter.Order(snapshot).Select(o => o.Card), MaxMediaCards, ct).ConfigureAwait(false)
            : null;
        return args.Format == McpExportFormat.Spec
            ? BoardMarkdownExporter.ToCodingSpec(snapshot, mediaText)
            : BoardMarkdownExporter.ToMarkdown(snapshot, mediaText);
    }

    private async Task<object> ExportPngAsync(BoardSnapshot snapshot, CancellationToken ct)
    {
        IBoardRasterExportPort port = raster ?? throw McpToolException.Unavailable("PNG export is not available in this build.");
        if (snapshot.Items.Count == 0)
        {
            throw McpToolException.Invalid("The board has no cards to draw.");
        }

        double minX = snapshot.Items.Min(i => i.Bounds.X) - 40;
        double minY = snapshot.Items.Min(i => i.Bounds.Y) - 40;
        double width = snapshot.Items.Max(i => i.Bounds.Right) - minX + 40;
        double height = snapshot.Items.Max(i => i.Bounds.Bottom) - minY + 40;
        Dictionary<Guid, CanvasItem> byId = snapshot.Items.ToDictionary(i => i.Id);
        List<BoardRasterCard> cards = [.. snapshot.Items.OrderBy(i => i.ItemType != CanvasItemType.Panel).Select(i => new BoardRasterCard(
            i.Title,
            i.ItemType is CanvasItemType.Secret or CanvasItemType.Mail or CanvasItemType.Database or CanvasItemType.Environment or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command or CanvasItemType.McpTool or CanvasItemType.Event or CanvasItemType.Hook or CanvasItemType.AgenticCode or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.ExplainError or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.TodoFinder or CanvasItemType.LoadTest or CanvasItemType.Deploy ? string.Empty : CardGraph.DefaultCardPlainTextProvider.Readable(i) ?? string.Empty,
            i.Bounds.X - minX,
            i.Bounds.Y - minY,
            i.Bounds.Width,
            i.Bounds.Height,
            i.AccentColor,
            i.BorderColor,
            i.BackgroundColor,
            i.TextAlignment == ItemTextAlignment.Right))];
        List<BoardRasterEdge> edges = [.. snapshot.Connections
            .Where(c => byId.ContainsKey(c.SourceItemId) && byId.ContainsKey(c.TargetItemId))
            .Select(c => new BoardRasterEdge(
                byId[c.SourceItemId].Bounds.CenterX - minX,
                byId[c.SourceItemId].Bounds.CenterY - minY,
                byId[c.TargetItemId].Bounds.CenterX - minX,
                byId[c.TargetItemId].Bounds.CenterY - minY,
                c.Label,
                c.Style == ConnectionStyle.Dashed))];
        byte[] png = (await port.RasterizeBoardAsync(
            cards,
            edges,
            new BoardRasterExportOptions((int)Math.Clamp(width, 200, 8000), (int)Math.Clamp(height, 200, 8000), HeaderTitle: snapshot.Board.Title),
            ct).ConfigureAwait(false)).ValueOrThrow("PNG export");
        string folder = Path.Combine(Path.GetTempPath(), "Maswadda-mcp-exports");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"{Sanitize(snapshot.Board.Title)}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        await File.WriteAllBytesAsync(path, png, ct).ConfigureAwait(false);
        return new { path, bytes = png.Length, cards = cards.Count };
    }

    private static string Sanitize(string title)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new([.. title.Select(c => invalid.Contains(c) ? '_' : c)]);
        return clean.Length > 60 ? clean[..60] : clean;
    }

    public sealed class Args
    {
        [Description("Board to export (default: the board open in Maswadda).")]
        public Guid? BoardId { get; init; }

        [Description("markdown (default), spec (coding spec for an agent) or png (image file).")]
        public McpExportFormat Format { get; init; } = McpExportFormat.Markdown;

        [Description("Only these cards (default: the whole board).")]
        [MaxLength(500)]
        public IReadOnlyList<Guid>? CardIds { get; init; }

        [Description("Add OCR text of image cards and transcripts of audio cards (up to 12 cards; slower).")]
        public bool IncludeMediaText { get; init; }
    }
}
