using Maswadda.Application.Services;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Reading;

/// <summary>A card as the reading order sees it: identity, type and bounds (use the folded height for folded cards).</summary>
public sealed record ReadingOrderItem(Guid Id, CanvasItemType Type, CanvasRect Bounds);

/// <summary>A node of a pad's table of contents (K1's TOC tree, L3.05): a card and the cards under it, in order.</summary>
public sealed record ReadingOrderTocNode(Guid ItemId, IReadOnlyList<ReadingOrderTocNode> Children)
{
    public static ReadingOrderTocNode Leaf(Guid itemId) => new(itemId, []);
}

/// <summary>Where a card's place in the reading order came from.</summary>
public enum ReadingOrderSource
{
    /// <summary>Top-to-bottom rows, left-to-right (right-to-left on Arabic pads).</summary>
    Spatial = 0,

    /// <summary>Inside a Frame: the frame is read first, then its cards in spatial order.</summary>
    Frame = 1,

    /// <summary>The pad's table of contents.</summary>
    TableOfContents = 2
}

/// <summary>One card in reading order.</summary>
/// <param name="Id">The card.</param>
/// <param name="Index">0-based position.</param>
/// <param name="Depth">Nesting: 0 at the top level, +1 inside each Frame or TOC level.</param>
/// <param name="ParentId">The Frame (or TOC parent) it is read under, or null.</param>
/// <param name="Source">Why it is here.</param>
public sealed record ReadingOrderEntry(Guid Id, int Index, int Depth, Guid? ParentId, ReadingOrderSource Source);

/// <summary>How <see cref="ReadingOrder.Compute"/> orders a pad.</summary>
/// <param name="RightToLeft">Read rows right to left (Arabic pads; see <see cref="ReadingOrder.DetectRightToLeft"/>).</param>
/// <param name="TableOfContents">The pad's table of contents, when it has one: it wins over frames and geometry.</param>
/// <param name="IncludeSecret">Keep Secret cards (only for a pure layout use; voice, AI and export never do).</param>
public sealed record ReadingOrderOptions(
    bool RightToLeft = false,
    IReadOnlyList<ReadingOrderTocNode>? TableOfContents = null,
    bool IncludeSecret = false);

/// <summary>
/// The ONE reading order of a pad, shared by the narrated tour (S-B7), flashcard sessions (L4.13), the table of contents
/// (K1, L3.05) and exports: the table of contents when the pad has one; otherwise Frames first-class (a frame, then the
/// cards inside it), and everything else in spatial order: rows top to bottom, each row left to right, or right to left
/// on Arabic pads. Secret cards are left out unless asked for.
/// </summary>
public static class ReadingOrder
{
    /// <summary>Two cards share a row when their vertical overlap is at least this share of the smaller height.</summary>
    public const double RowOverlapShare = 0.5;

    /// <summary>Orders <paramref name="items"/>; see the class summary.</summary>
    public static IReadOnlyList<ReadingOrderEntry> Compute(IEnumerable<ReadingOrderItem> items, ReadingOrderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        options ??= new ReadingOrderOptions();

        List<ReadingOrderItem> candidates = items
            .Where(i => options.IncludeSecret || i.Type != CanvasItemType.Secret)
            .GroupBy(i => i.Id)
            .Select(g => g.First())
            .ToList();

        var result = new List<ReadingOrderEntry>(candidates.Count);
        var emitted = new HashSet<Guid>();
        Dictionary<Guid, ReadingOrderItem> byId = candidates.ToDictionary(i => i.Id);

        if (options.TableOfContents is { Count: > 0 } toc)
        {
            EmitToc(toc, depth: 0, parentId: null, byId, emitted, result);
        }

        List<ReadingOrderItem> remaining = candidates.Where(i => !emitted.Contains(i.Id)).ToList();
        EmitFramesAndSpatial(remaining, options.RightToLeft, emitted, result);
        return result;
    }

    /// <summary>Spatial order alone: rows top to bottom (cards whose vertical spans overlap by half share a row), each row by x.</summary>
    public static IReadOnlyList<T> SortSpatially<T>(IEnumerable<T> items, Func<T, CanvasRect> bounds, bool rightToLeft)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(bounds);

        List<(T Item, CanvasRect Rect)> sorted = items
            .Select(i => (Item: i, Rect: bounds(i)))
            .OrderBy(x => x.Rect.Y)
            .ThenBy(x => rightToLeft ? -x.Rect.Right : x.Rect.X)
            .ToList();

        var rows = new List<List<(T Item, CanvasRect Rect)>>();
        double rowTop = 0;
        double rowBottom = 0;
        foreach ((T Item, CanvasRect Rect) entry in sorted)
        {
            if (rows.Count > 0 && SharesRow(rowTop, rowBottom, entry.Rect))
            {
                rows[^1].Add(entry);
                rowBottom = Math.Max(rowBottom, entry.Rect.Bottom);
                continue;
            }

            rows.Add([entry]);
            rowTop = entry.Rect.Y;
            rowBottom = entry.Rect.Bottom;
        }

        var ordered = new List<T>(sorted.Count);
        foreach (List<(T Item, CanvasRect Rect)> row in rows)
        {
            IEnumerable<(T Item, CanvasRect Rect)> inRow = rightToLeft
                ? row.OrderByDescending(x => x.Rect.Right).ThenBy(x => x.Rect.Y)
                : row.OrderBy(x => x.Rect.X).ThenBy(x => x.Rect.Y);
            ordered.AddRange(inRow.Select(x => x.Item));
        }

        return ordered;
    }

    /// <summary>
    /// True when a card with <paramref name="item"/> bounds belongs to a frame with <paramref name="frame"/> bounds: its
    /// centre lies inside the frame and it is smaller (so overlapping frames never capture each other).
    /// </summary>
    // WAVE2-MERGE: same rule as D1's FrameElementCore.Contains; switch to it once D1's cores are on main.
    public static bool FrameContains(CanvasRect frame, CanvasRect item) =>
        item.CenterX >= frame.X && item.CenterX <= frame.Right &&
        item.CenterY >= frame.Y && item.CenterY <= frame.Bottom &&
        item.Width * item.Height < frame.Width * frame.Height;

    /// <summary>True when the pad reads right to left: its text has more Arabic letters than Latin ones.</summary>
    public static bool DetectRightToLeft(IEnumerable<string?> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        long arabic = 0;
        long latin = 0;
        foreach (string? text in texts)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            ScriptAnalysis analysis = ScriptDriftGuard.Analyze(text, ignoreCodeBlocks: true);
            arabic += analysis.CountsByScript.GetValueOrDefault("Arabic");
            latin += analysis.CountsByScript.GetValueOrDefault("Latin");
        }

        return arabic > latin;
    }

    private static bool SharesRow(double rowTop, double rowBottom, CanvasRect rect)
    {
        double overlap = Math.Min(rowBottom, rect.Bottom) - Math.Max(rowTop, rect.Y);
        if (overlap <= 0)
        {
            return false;
        }

        double smaller = Math.Max(1.0, Math.Min(rowBottom - rowTop, rect.Height));
        return overlap >= smaller * RowOverlapShare;
    }

    private static void EmitToc(
        IReadOnlyList<ReadingOrderTocNode> nodes,
        int depth,
        Guid? parentId,
        Dictionary<Guid, ReadingOrderItem> byId,
        HashSet<Guid> emitted,
        List<ReadingOrderEntry> result)
    {
        foreach (ReadingOrderTocNode node in nodes)
        {
            bool known = byId.ContainsKey(node.ItemId) && emitted.Add(node.ItemId);
            if (known)
            {
                result.Add(new ReadingOrderEntry(node.ItemId, result.Count, depth, parentId, ReadingOrderSource.TableOfContents));
            }

            if (node.Children.Count > 0)
            {
                EmitToc(node.Children, known ? depth + 1 : depth, known ? node.ItemId : parentId, byId, emitted, result);
            }
        }
    }

    private static void EmitFramesAndSpatial(
        List<ReadingOrderItem> items,
        bool rightToLeft,
        HashSet<Guid> emitted,
        List<ReadingOrderEntry> result)
    {
        if (items.Count == 0)
        {
            return;
        }

        List<ReadingOrderItem> frames = items.Where(i => i.Type == CanvasItemType.Frame).ToList();

        // Each card's parent is the smallest frame that contains it (nested frames nest).
        var parentOf = new Dictionary<Guid, Guid?>(items.Count);
        foreach (ReadingOrderItem item in items)
        {
            ReadingOrderItem? parent = frames
                .Where(f => f.Id != item.Id && FrameContains(f.Bounds, item.Bounds))
                .OrderBy(f => f.Bounds.Width * f.Bounds.Height)
                .FirstOrDefault();
            parentOf[item.Id] = parent?.Id;
        }

        ILookup<Guid?, ReadingOrderItem> childrenOf = items.ToLookup(i => parentOf[i.Id]);
        Emit(childrenOf[null], depth: 0, parentId: null);

        void Emit(IEnumerable<ReadingOrderItem> level, int depth, Guid? parentId)
        {
            foreach (ReadingOrderItem item in SortSpatially(level, i => i.Bounds, rightToLeft))
            {
                if (!emitted.Add(item.Id))
                {
                    continue;
                }

                result.Add(new ReadingOrderEntry(
                    item.Id,
                    result.Count,
                    depth,
                    parentId,
                    parentId is null ? ReadingOrderSource.Spatial : ReadingOrderSource.Frame));

                if (item.Type == CanvasItemType.Frame)
                {
                    Emit(childrenOf[item.Id], depth + 1, item.Id);
                }
            }
        }
    }
}
