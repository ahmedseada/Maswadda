using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Tools;

/// <summary>maswadda_search_boards: search card titles and content across boards, optionally re-ranked semantically on one board.</summary>
public sealed class SearchBoardsTool(McpToolServices services, McpBoardService boards, ISemanticSearchPort? semantic = null)
    : McpTool<SearchBoardsTool.Args>(services)
{
    public override string Name => "maswadda_search_boards";

    public override string Description =>
        "Search Maswadda's cards across all boards (titles, text, code, list rows, link URLs, file names) and return " +
        "matching cards with board, excerpt and a maswadda:// URI. semantic=true adds meaning-based matches from one board.";

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        // Keyword repository search, plus the semantic port, which E1's L3.08 hybrid search (BM25 + embeddings) serves.
        IReadOnlyList<SearchMatch> keyword = await boards.SearchAsync(args.Query, args.BoardId, ct).ConfigureAwait(false);
        var hits = new List<Hit>();
        var seen = new HashSet<Guid>();
        foreach (SearchMatch match in keyword)
        {
            if (seen.Add(match.ItemId))
            {
                hits.Add(Hit.From(match.BoardId, match.BoardTitle, match.ItemId, match.ItemTitle, match.ItemType, match.Snippet, "keyword"));
            }
        }

        if (args.Semantic && semantic is not null)
        {
            Board board = await boards.ResolveBoardAsync(args.BoardId, ct).ConfigureAwait(false);
            await semantic.IndexBoardAsync(board.Id, ct).ConfigureAwait(false);
            IReadOnlyList<Guid> similar = await semantic.QuerySimilarItemsAsync(board.Id, args.Query, args.Limit, ct).ConfigureAwait(false);
            foreach (Guid id in similar.Where(seen.Add))
            {
                CanvasItem card = await boards.GetCardAsync(id, ct).ConfigureAwait(false);
                hits.Add(Hit.From(board.Id, board.Title, card.Id, card.Title, card.ItemType, card.TextContent, "semantic"));
            }
        }

        return new { query = args.Query, total = hits.Count, hits = hits.Take(args.Limit).ToList() };
    }

    public sealed class Args
    {
        [Description("Words to find.")]
        [StringLength(500, MinimumLength = 1)]
        public required string Query { get; init; }

        [Description("Only this board (default: all boards).")]
        public Guid? BoardId { get; init; }

        [Description("Most hits returned (default 20).")]
        [Range(1, 100)]
        public int Limit { get; init; } = 20;

        [Description("Also add meaning-based matches from one board (board_id, or the open board).")]
        public bool Semantic { get; init; }
    }

    public sealed record Hit(Guid BoardId, string BoardTitle, Guid CardId, string Title, string Type, string? Excerpt, string Match, string Uri)
    {
        public static Hit From(Guid boardId, string boardTitle, Guid cardId, string title, CanvasItemType type, string? snippet, string match)
        {
            string? excerpt = type is CanvasItemType.Secret or CanvasItemType.Mail or CanvasItemType.Database or CanvasItemType.Environment or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command or CanvasItemType.McpTool or CanvasItemType.Event or CanvasItemType.Hook or CanvasItemType.AgenticCode or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.ExplainError or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.TodoFinder or CanvasItemType.LoadTest or CanvasItemType.Deploy ? null : snippet;
            if (excerpt is { Length: > 240 })
            {
                excerpt = excerpt[..240] + "…";
            }

            return new Hit(boardId, boardTitle, cardId, title, System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(type.ToString()),
                excerpt, match, Elements.CardLink.To(boardId, cardId));
        }
    }
}

/// <summary>Arguments naming one card.</summary>
public sealed class CardArgs
{
    [Description("The card (from maswadda_board_tree or maswadda_search_boards).")]
    public required Guid CardId { get; init; }
}

/// <summary>maswadda_media_ocr: text of an Image card through the OCR port (tiny CRNN OCR, no VLM).</summary>
public sealed class MediaOcrTool(McpToolServices services, McpBoardService boards, McpMediaTextService media) : McpTool<CardArgs>(services)
{
    public override string Name => "maswadda_media_ocr";

    public override string Description =>
        "Extract the text of an Image card (Arabic and English) with Maswadda's local OCR and return it.";

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(5);

    protected override async Task<object?> ExecuteAsync(CardArgs args, McpCallContext context, CancellationToken ct)
    {
        CanvasItem card = await boards.GetCardAsync(args.CardId, ct).ConfigureAwait(false);
        string text = await media.OcrAsync(card, ct).ConfigureAwait(false);
        return new { card_id = card.Id, title = card.Title, text };
    }
}

/// <summary>Arguments of the transcribe tool.</summary>
public sealed class TranscribeArgs
{
    [Description("The Audio or Video card.")]
    public required Guid CardId { get; init; }

    [Description("Return timestamped segments instead of one text (default false).")]
    public bool Timestamps { get; init; }
}

/// <summary>maswadda_audio_transcribe: transcript of a voice note through the transcription port (Whisper tiny/base).</summary>
public sealed class AudioTranscribeTool(McpToolServices services, McpBoardService boards, McpMediaTextService media) : McpTool<TranscribeArgs>(services)
{
    public override string Name => "maswadda_audio_transcribe";

    public override string Description =>
        "Transcribe an Audio (voice note) or Video card with Maswadda's local Whisper model (Arabic and English); " +
        "timestamps=true returns segments with start and end seconds.";

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(10);

    protected override async Task<object?> ExecuteAsync(TranscribeArgs args, McpCallContext context, CancellationToken ct)
    {
        CanvasItem card = await boards.GetCardAsync(args.CardId, ct).ConfigureAwait(false);
        if (!args.Timestamps)
        {
            return new { card_id = card.Id, title = card.Title, text = await media.TranscribeAsync(card, ct).ConfigureAwait(false) };
        }

        IReadOnlyList<TimestampedTranscriptSegment> segments = await media.TranscribeWithTimestampsAsync(card, ct).ConfigureAwait(false);
        return new
        {
            card_id = card.Id,
            title = card.Title,
            segments = segments.Select(s => new { start = Math.Round(s.StartSeconds, 2), end = Math.Round(s.EndSeconds, 2), text = s.Text }).ToList()
        };
    }
}
