using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Research;

/// <summary>One source the research read.</summary>
public sealed record WebResearchSource(string Title, string Url, string? Snippet, string? Excerpt);

/// <summary>A synthesized answer and its sources.</summary>
public sealed record WebResearchResult(string Query, string Summary, IReadOnlyList<WebResearchSource> Sources, bool SummarizedByModel);

/// <summary>The cards research placed: the summary card and the Link cards around it.</summary>
public sealed record WebResearchCluster(Guid BoardId, Guid SummaryCardId, IReadOnlyList<Guid> LinkCardIds);

/// <summary>
/// MCP web research (L3.19): the query goes through the hub's web search tool, the top pages through web_fetch, a
/// local tiny model answers from them with citations (<see cref="ICitedAnswerPort"/>; an extractive digest when no model
/// is set up), and the result becomes a Markdown summary card connected to Link cards placed in a ring around it.
/// </summary>
public sealed partial class WebResearchService
{
    private const int ExcerptLength = 1800;
    private const double Radius = 420;
    private const double SummaryWidth = 380;
    private const double SummaryHeight = 280;
    private const double CardGap = 24;

    private readonly IMcpClientHub _hub;
    private readonly McpBoardService _boards;
    private readonly ISettingsService _settings;
    private readonly ICitedAnswerPort? _answers;
    private readonly IOperationTracker? _operations;

    public WebResearchService(
        IMcpClientHub hub,
        McpBoardService boards,
        ISettingsService settings,
        ICitedAnswerPort? answers = null,
        IOperationTracker? operations = null)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _answers = answers;
        _operations = operations;
    }

    /// <summary>Step 1 (explicit click): searches and returns the pages that step 2 would read, so the user sees them first.</summary>
    public async Task<IReadOnlyList<WebSearchHit>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Type something to research.", nameof(query));
        }

        string q = query.Trim();
        int max = Math.Clamp(_settings.Current.McpResearchMaxSources, 1, 8);
        AiResult<IReadOnlyList<WebSearchHit>> search = await _hub.SearchWebAsync(q, max, ct).ConfigureAwait(false);
        if (!search.IsSuccess || search.Value!.Count == 0)
        {
            throw new InvalidOperationException(search.IsSuccess ? $"No results for '{q}'." : search.Message ?? "Web search failed.");
        }

        return [.. search.Value!.Take(max)];
    }

    /// <summary>Step 2 (explicit click): reads exactly the chosen pages and summarizes them; nothing is placed yet (preview).</summary>
    public async Task<WebResearchResult> ReadAndSummarizeAsync(string query, IReadOnlyList<WebSearchHit> pages, CancellationToken ct = default, IProgress<string>? preview = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        string q = query.Trim();
        using IOperationHandle? op = _operations?.Begin("MCP web research", q, 5);
        var sources = new List<WebResearchSource>();
        int index = 0;
        foreach (WebSearchHit hit in pages)
        {
            op?.Report(10 + (60.0 * index++ / Math.Max(1, pages.Count)), $"Reading {hit.Title}");
            AiResult<string> page = await _hub.FetchPageAsync(hit.Url, ct).ConfigureAwait(false);
            sources.Add(new WebResearchSource(hit.Title, hit.Url, hit.Snippet, page.IsSuccess ? Excerpt(page.Value!) : null));
        }

        op?.Report(75, "Summarizing");
        (string summary, bool byModel) = await SummarizeAsync(q, sources, preview, ct).ConfigureAwait(false);
        op?.Complete(byModel ? "Summarized by the local model" : "Digest ready");
        return new WebResearchResult(q, summary, sources, byModel);
    }

    /// <summary>The cards <see cref="PlaceOnBoardAsync"/> would add, for the preview.</summary>
    public static string DescribeCards(WebResearchResult result) =>
        $"1 summary card \"Research: {Shorten(result.Query, 60)}\" and {result.Sources.Count} Link cards around it, each connected from the summary:\n"
        + string.Join('\n', result.Sources.Select((s, i) => $"  {i + 1}. {s.Title}\n      {WebUrlPolicy.Readable(s.Url)}"));

    /// <summary>Step 3 (Apply): places the summary card (right of the board's cards) and a ring of connected Link cards.</summary>
    public async Task<WebResearchCluster> PlaceOnBoardAsync(WebResearchResult result, Guid? boardId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        Board board = await _boards.ResolveBoardAsync(boardId, ct).ConfigureAwait(false);
        BoardSnapshot snapshot = await _boards.LoadAsync(board.Id, ct).ConfigureAwait(false);
        (double x, double y) = McpBoardService.NextFreeSpot(snapshot.Items);
        (double linkWidth, double linkHeight) = FileTypeClassifier.GetDefaultSize(CanvasItemType.Link);
        double radius = RingRadius(result.Sources.Count, linkWidth, linkHeight);
        double centerX = x + radius + (linkWidth / 2);
        double centerY = y + radius + (linkHeight / 2);
        (CanvasItem summary, _) = await _boards.UpsertCardAsync(board.Id, new CardUpsertRequest
        {
            Type = CanvasItemType.Code,
            CodeLanguage = "markdown",
            Title = $"Research: {Shorten(result.Query, 60)}",
            Text = ToMarkdown(result),
            X = centerX - (SummaryWidth / 2),
            Y = centerY - (SummaryHeight / 2),
            Width = SummaryWidth,
            Height = SummaryHeight,
            AccentColor = "#2563EB"
        }, ct).ConfigureAwait(false);

        var links = new List<Guid>();
        for (int i = 0; i < result.Sources.Count; i++)
        {
            (double offsetX, double offsetY) = RingOffset(i, result.Sources.Count, radius);
            WebResearchSource source = result.Sources[i];
            (CanvasItem link, _) = await _boards.UpsertCardAsync(board.Id, new CardUpsertRequest
            {
                Type = CanvasItemType.Link,
                Title = Shorten(source.Title, 80),
                Text = source.Url,
                X = centerX + offsetX - (linkWidth / 2),
                Y = centerY + offsetY - (linkHeight / 2)
            }, ct).ConfigureAwait(false);
            await _boards.ConnectAsync(board.Id, summary.Id, link.Id, $"source {i + 1}", ConnectionStyle.Curved, ct).ConfigureAwait(false);
            links.Add(link.Id);
        }

        _boards.NotifyChanged(board.Id, "web research", [summary.Id, .. links]);
        return new WebResearchCluster(board.Id, summary.Id, links);
    }

    private static (double X, double Y) RingOffset(int index, int count, double radius)
    {
        double angle = (2 * Math.PI * index / Math.Max(1, count)) - (Math.PI / 2);
        return (radius * Math.Cos(angle), radius * Math.Sin(angle));
    }

    /// <summary>The smallest ring on which no link card covers another one or the summary in the middle.</summary>
    private static double RingRadius(int count, double width, double height)
    {
        double radius = Radius;
        while (Overlaps())
        {
            radius += 20;
        }

        return radius;

        bool Overlaps()
        {
            (double X, double Y)[] spots = [.. Enumerable.Range(0, count).Select(i => RingOffset(i, count, radius))];
            return spots.Any(a => Math.Abs(a.X) < ((SummaryWidth + width) / 2) + CardGap && Math.Abs(a.Y) < ((SummaryHeight + height) / 2) + CardGap)
                || spots.Select((a, i) => (a, i)).Any(p => spots.Skip(p.i + 1)
                    .Any(b => Math.Abs(p.a.X - b.X) < width + CardGap && Math.Abs(p.a.Y - b.Y) < height + CardGap));
        }
    }

    public static string ToMarkdown(WebResearchResult result)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(result.Query).AppendLine();
        sb.AppendLine(result.Summary.Trim()).AppendLine();
        sb.AppendLine("## Sources");
        for (int i = 0; i < result.Sources.Count; i++)
        {
            sb.Append(i + 1).Append(". [").Append(MarkdownBlocks.EscapeInline(result.Sources[i].Title)).Append("](").Append(result.Sources[i].Url).AppendLine(")");
        }

        if (!result.SummarizedByModel)
        {
            sb.AppendLine().AppendLine("_Digest of the sources (no local text model is set up to summarize)._");
        }

        return sb.ToString().TrimEnd();
    }

    private async Task<(string Summary, bool ByModel)> SummarizeAsync(string query, IReadOnlyList<WebResearchSource> sources, IProgress<string>? preview, CancellationToken ct)
    {
        if (_answers is not null)
        {
            AiResult<string> answer = await _answers.AnswerAsync(
                query, [.. sources.Select(s => new AnswerSource($"{s.Title}, {s.Url}", s.Excerpt ?? s.Snippet ?? string.Empty))], preview, ct).ConfigureAwait(false);
            if (answer.IsSuccess && !string.IsNullOrWhiteSpace(answer.Value))
            {
                return (answer.Value.Trim(), true);
            }
        }

        var digest = new StringBuilder();
        for (int i = 0; i < sources.Count; i++)
        {
            string body = FirstSentences(sources[i].Snippet ?? sources[i].Excerpt ?? string.Empty, 2);
            digest.Append("- **").Append(sources[i].Title).Append("** [").Append(i + 1).Append("]");
            digest.AppendLine(body.Length > 0 ? $": {body}" : string.Empty);
        }

        return (digest.ToString().TrimEnd(), false);
    }

    private static string Excerpt(string page)
    {
        string text = SpaceRegex().Replace(page, " ").Trim();
        return text.Length <= ExcerptLength ? text : text[..ExcerptLength] + "…";
    }

    private static string FirstSentences(string text, int count)
    {
        string clean = SpaceRegex().Replace(text, " ").Trim();
        var sb = new StringBuilder();
        int found = 0;
        foreach (string sentence in SentenceRegex().Split(clean))
        {
            if (sentence.Trim().Length == 0)
            {
                continue;
            }

            sb.Append(sentence.Trim()).Append(' ');
            if (++found >= count || sb.Length > 320)
            {
                break;
            }
        }

        string result = sb.ToString().Trim();
        return result.Length > 360 ? result[..360] + "…" : result;
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"(?<=[.!?؟])\s+")]
    private static partial Regex SentenceRegex();
}
