using System.Globalization;
using System.Text;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>A proposed topic group.</summary>
/// <param name="Index">Group number (0 = largest).</param>
/// <param name="Label">Short title (tiny chat model) or top keywords.</param>
/// <param name="Keywords">TF-IDF keywords of the group.</param>
/// <param name="ItemIds">Cards in the group, in layout order.</param>
/// <param name="Frame">Where the group block goes.</param>
/// <param name="IsUnread">The group of cards that were not read (Secret or no text).</param>
/// <param name="LabelFromModel">True when <see cref="Label"/> came from the tiny chat model.</param>
public sealed record OrganizerGroup(
    int Index,
    string Label,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<Guid> ItemIds,
    CanvasRect Frame,
    bool IsUnread,
    bool LabelFromModel = false);

/// <summary>One card's current and proposed bounds.</summary>
public sealed record OrganizerPlacement(Guid ItemId, string Title, CanvasRect From, CanvasRect To, int GroupIndex);

/// <summary>A layout proposal for one pad; nothing moves until <see cref="SpatialOrganizerService.ApplyAsync"/>.</summary>
public sealed record OrganizerPlan(
    Guid BoardId,
    SimilarityMode Mode,
    string StatusMessage,
    IReadOnlyList<OrganizerGroup> Groups,
    IReadOnlyList<OrganizerPlacement> Placements,
    IReadOnlyList<string> Notes,
    double Silhouette);

/// <summary>
/// L3.12 + L3.05 spatial organiser: clusters a pad's cards by meaning (or shared words when the embedding model cannot
/// run), names each group, proposes a non-overlapping layout as a preview, applies it as one undoable step, and builds
/// a foldable table-of-contents TreeView card (group → cards). Image cards are grouped by caption/OCR text and file
/// name: Idrak ships no image embedder small enough for the Tiny tier.
/// </summary>
public sealed class SpatialOrganizerService
{
    private const int MaxCards = 2000;

    private static readonly string[] GroupColors =
        ["#3B82F6", "#10B981", "#F59E0B", "#8B5CF6", "#F43F5E", "#06B6D4", "#84CC16", "#EC4899", "#6366F1", "#14B8A6"];

    private readonly ICanvasItemRepository _items;
    private readonly CardEmbeddingIndex _index;
    private readonly ICardGraphRewriter _rewriter;
    private readonly IDateTimeProvider _clock;
    private readonly ICardLanguagePort? _language;

    public SpatialOrganizerService(
        ICanvasItemRepository items,
        CardEmbeddingIndex index,
        ICardGraphRewriter rewriter,
        IDateTimeProvider clock,
        ICardLanguagePort? language = null)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _rewriter = rewriter ?? throw new ArgumentNullException(nameof(rewriter));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _language = language;
    }

    /// <summary>Group colour used by the preview and by heading cards.</summary>
    public static string ColorOf(int groupIndex) => GroupColors[Math.Abs(groupIndex) % GroupColors.Length];

    /// <summary>Clusters the pad and proposes a layout (keyword labels; see <see cref="NameGroupsWithModelAsync"/>).</summary>
    public async Task<OrganizerPlan> ProposeAsync(
        Guid boardId,
        IProgress<EmbeddingProgress>? progress = null,
        SimilarityMode? forceMode = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
        if (items.Count < 2)
        {
            throw new CardGraphException("Organize needs at least two cards on the pad.");
        }

        if (items.Count > MaxCards)
        {
            throw new CardGraphException($"This pad has {items.Count} cards; Organize handles up to {MaxCards}.");
        }

        CardVectorSet set = await _index.EmbedAsync(items, progress: progress, forceMode: forceMode, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return BuildPlan(boardId, set);
    }

    /// <summary>Pure planning step (clusters → labels → layout) used by <see cref="ProposeAsync"/> and tests.</summary>
    public static OrganizerPlan BuildPlan(Guid boardId, CardVectorSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        double threshold = set.Mode == SimilarityMode.Semantic ? 0.55 : 0.2;
        ClusteringResult clustering = VectorClustering.Cluster([.. set.Cards.Select(c => c.Vector)], threshold);

        List<string> corpus = [.. set.Cards.Select(c => c.Text)];
        var groupsMembers = new List<List<CardVector>>();
        for (int c = 0; c < clustering.ClusterCount; c++)
        {
            groupsMembers.Add([]);
        }

        for (int i = 0; i < set.Cards.Count; i++)
        {
            groupsMembers[clustering.Assignments[i]].Add(set.Cards[i]);
        }

        var drafts = new List<(string Label, IReadOnlyList<string> Keywords, IReadOnlyList<CanvasItem> Items, bool Unread)>();
        foreach (List<CardVector> members in groupsMembers)
        {
            IReadOnlyList<string> keywords = TextFeatures.TopKeywords([.. members.Select(m => m.Text)], corpus, 3);
            drafts.Add((KeywordLabel(keywords, members), keywords, [.. members.Select(m => m.Item)], false));
        }

        if (set.Skipped.Count > 0)
        {
            drafts.Add(("Not read (secret or no text)", [], set.Skipped, true));
        }

        List<CanvasItem> all = [.. drafts.SelectMany(d => d.Items)];
        double originX = all.Min(i => i.Bounds.X);
        double originY = all.Min(i => i.Bounds.Y);
        OrganizerLayoutResult layout = OrganizerLayout.Arrange(
            [.. drafts.Select(d => (IReadOnlyList<(Guid, CanvasRect)>)[.. d.Items.Select(i => (i.Id, i.Bounds))])],
            originX,
            originY);

        var groups = new List<OrganizerGroup>(drafts.Count);
        var placements = new List<OrganizerPlacement>(all.Count);
        for (int g = 0; g < drafts.Count; g++)
        {
            List<CanvasItem> ordered = [.. drafts[g].Items.OrderBy(i => layout.Positions[i.Id].Y).ThenBy(i => layout.Positions[i.Id].X)];
            groups.Add(new OrganizerGroup(g, drafts[g].Label, drafts[g].Keywords, [.. ordered.Select(i => i.Id)], layout.Frames[g], drafts[g].Unread));
            placements.AddRange(ordered.Select(i => new OrganizerPlacement(i.Id, i.Title, i.Bounds, layout.Positions[i.Id], g)));
        }

        var notes = new List<string>();
        int images = set.Cards.Count(c => IsVisual(c.Item.ItemType));
        if (images > 0)
        {
            notes.Add($"{images} image/media card(s) were grouped by their caption, OCR text and file name: Idrak has no image embedder small enough for the Tiny tier.");
        }

        int unreadImages = set.Skipped.Count(i => IsVisual(i.ItemType));
        if (set.Skipped.Count > 0)
        {
            notes.Add(unreadImages > 0
                ? $"{set.Skipped.Count} card(s) have no readable text or are secret; they stay together in “Not read”. Run OCR or add captions to images to group them."
                : $"{set.Skipped.Count} card(s) have no readable text or are secret; they stay together in “Not read”.");
        }

        if (clustering.ClusterCount <= 1 && set.Cards.Count >= 4)
        {
            notes.Add("No clear topics were found; the cards are simply tidied into one grid.");
        }

        return new OrganizerPlan(boardId, set.Mode, set.StatusMessage, groups, placements, notes, clustering.Silhouette);
    }

    /// <summary>
    /// Replaces keyword labels with short titles from the tiny chat model. Returns the plan unchanged plus the reason
    /// when the model cannot run.
    /// </summary>
    public async Task<(OrganizerPlan Plan, string? Message)> NameGroupsWithModelAsync(
        OrganizerPlan plan,
        IReadOnlyDictionary<Guid, string> cardTexts,
        IProgress<EmbeddingProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(cardTexts);
        if (_language is null)
        {
            return (plan, "Group names use keywords: no chat model is wired into this build.");
        }

        var groups = plan.Groups.ToList();
        List<OrganizerGroup> named = groups.Where(g => !g.IsUnread).ToList();
        for (int n = 0; n < named.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            OrganizerGroup group = named[n];
            progress?.Report(new EmbeddingProgress(n, named.Count, $"Naming group {n + 1}/{named.Count}"));
            AiResult<string> result = await _language.CondenseTitleAsync(BuildNamingPrompt(group, cardTexts), 4, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return (plan with { Groups = groups }, $"Group names use keywords: {result.Message ?? "the tiny chat model cannot run here."}");
            }

            if (CleanModelTitle(result.Value!, group.Keywords) is { } title)
            {
                groups[group.Index] = group with { Label = title, LabelFromModel = true };
            }
        }

        progress?.Report(new EmbeddingProgress(named.Count, named.Count, "Groups named"));
        return (plan with { Groups = groups }, null);
    }

    /// <summary>Moves the cards to their proposed positions (plus optional heading cards) as one undo step.</summary>
    public async Task<CardGraphResult> ApplyAsync(OrganizerPlan plan, bool addHeadings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        DateTimeOffset now = _clock.UtcNow;
        var upserts = new List<CanvasItem>();
        foreach (OrganizerPlacement placement in plan.Placements)
        {
            CanvasItem? current = await _items.GetByIdAsync(placement.ItemId, ct).ConfigureAwait(false);
            if (current is null || current.BoardId != plan.BoardId)
            {
                continue;
            }

            upserts.Add(CanvasItemCopy.With(
                current,
                bounds: CanvasRect.Create(placement.To.X, placement.To.Y, current.Bounds.Width, current.Bounds.Height),
                updatedAt: now));
        }

        if (addHeadings)
        {
            upserts.AddRange(plan.Groups.Select(g => CreateHeading(plan.BoardId, g, now)));
        }

        return await _rewriter.ApplyAsync(
            CardGraphEdit.Of($"Organize pad into {plan.Groups.Count} group(s)", upserts),
            ct).ConfigureAwait(false);
    }

    /// <summary>Creates the table-of-contents TreeView card left of the pad's content (one undo step).</summary>
    public async Task<CardGraphResult> CreateTableOfContentsAsync(OrganizerPlan plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(plan.BoardId, ct).ConfigureAwait(false);
        Dictionary<Guid, string> titles = items.ToDictionary(i => i.Id, i => i.Title);
        string tree = BuildTableOfContents(plan, titles);
        int lines = tree.Count(ch => ch == '\n') + 1;
        double left = items.Count == 0 ? 0 : items.Min(i => i.Bounds.X);
        double top = items.Count == 0 ? 0 : items.Min(i => i.Bounds.Y);
        DateTimeOffset now = _clock.UtcNow;
        CanvasItem toc = CanvasItem.Create(
            plan.BoardId,
            CanvasItemType.TreeView,
            "Table of contents",
            CanvasRect.Create(left - 400, top, 340, Math.Clamp(80 + (lines * 24), 160, 900)),
            StorageMode.Inline,
            now,
            textContent: tree,
            zIndex: items.Count == 0 ? 1 : items.Max(i => i.ZIndex) + 1,
            accentColor: "#6366F1");
        return await _rewriter.ApplyAsync(CardGraphEdit.Of("Add table of contents", [toc]), ct).ConfigureAwait(false);
    }

    /// <summary>The TOC in the TreeView card format: a group per line, its cards indented below it.</summary>
    public static string BuildTableOfContents(OrganizerPlan plan, IReadOnlyDictionary<Guid, string> titles)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(titles);
        var sb = new StringBuilder();
        foreach (OrganizerGroup group in plan.Groups)
        {
            sb.Append(group.Label).Append(" (").Append(group.ItemIds.Count.ToString(CultureInfo.InvariantCulture)).Append(")\n");
            foreach (Guid id in group.ItemIds)
            {
                string title = titles.TryGetValue(id, out string? t) && !string.IsNullOrWhiteSpace(t) ? t.Trim() : "Untitled";
                sb.Append("  ").Append(title.Replace('\n', ' ')).Append('\n');
            }
        }

        return sb.ToString().TrimEnd('\n');
    }

    // WAVE2-MERGE: C owns the TreeView element. TOC lines are card titles under group lines; a double-click on a
    // tree row whose text matches a card title on the pad could centre on that card (the Organize panel's own TOC tree
    // already jumps to cards).

    private static CanvasItem CreateHeading(Guid boardId, OrganizerGroup group, DateTimeOffset now)
    {
        string keywords = group.Keywords.Count > 0 ? $" · {string.Join(", ", group.Keywords)}" : string.Empty;
        return CanvasItem.Create(
            boardId,
            CanvasItemType.Text,
            group.Label,
            CanvasRect.Create(group.Frame.X + OrganizerLayout.Padding, group.Frame.Y + 8, Math.Min(420, Math.Max(260, group.Frame.Width - (2 * OrganizerLayout.Padding))), 76),
            StorageMode.Inline,
            now,
            textContent: $"{group.ItemIds.Count} card(s){keywords}",
            isBold: true,
            accentColor: ColorOf(group.Index),
            borderColor: ColorOf(group.Index));
    }

    private static string KeywordLabel(IReadOnlyList<string> keywords, IReadOnlyList<CardVector> members)
    {
        if (keywords.Count > 0)
        {
            return string.Join(" · ", keywords.Select(Capitalize));
        }

        string title = members.Count > 0 ? members[0].Item.Title.Trim() : "Group";
        return title.Length > 40 ? $"{title[..37]}…" : title;
    }

    private static string Capitalize(string word) =>
        word.Length == 0 ? word : char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..];

    private static string BuildNamingPrompt(OrganizerGroup group, IReadOnlyDictionary<Guid, string> cardTexts)
    {
        var sb = new StringBuilder();
        if (group.Keywords.Count > 0)
        {
            sb.Append("Keywords: ").Append(string.Join(", ", group.Keywords)).Append('\n');
        }

        foreach (Guid id in group.ItemIds.Take(8))
        {
            if (cardTexts.TryGetValue(id, out string? text) && !string.IsNullOrWhiteSpace(text))
            {
                string line = text.Replace('\n', ' ').Trim();
                sb.Append("- ").Append(line.Length > 120 ? line[..120] : line).Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Tidies a title from the chat model (quotes, markdown, casing) or returns null when it is unusable: empty,
    /// glued keywords ("flourbutterbake") or just the keywords run together; the keyword label is kept then.
    /// </summary>
    public static string? CleanModelTitle(string raw, IReadOnlyList<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        string title = (raw ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        title = title.Trim('"', '“', '”', '\'', '*', '#', ' ', '.', ':', '-');
        if (title.StartsWith("Title", StringComparison.OrdinalIgnoreCase) && title.Contains(':', StringComparison.Ordinal))
        {
            title = title[(title.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Trim('"', '“', '”');
        }

        if (title.Length == 0)
        {
            return null;
        }

        string squashed = new([.. title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        string keywordRun = string.Concat(keywords).ToLowerInvariant();
        bool latin = title.All(ch => ch < 0x0250);
        if ((latin && !title.Contains(' ', StringComparison.Ordinal) && title.Length > 14)
            || (keywordRun.Length > 0 && squashed == keywordRun))
        {
            return null;
        }

        string cased = string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
            w.All(ch => ch < 0x0250 && !char.IsUpper(ch)) && w.Length > 0 ? char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..] : w));
        return cased.Length > 48 ? $"{cased[..45]}…" : cased;
    }

    private static bool IsVisual(CanvasItemType type) =>
        type is CanvasItemType.Image or CanvasItemType.Video or CanvasItemType.Gif or CanvasItemType.Sticker
            or CanvasItemType.VideoSticker or CanvasItemType.Pdf;
}
