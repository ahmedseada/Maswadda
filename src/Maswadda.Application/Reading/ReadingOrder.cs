using Maswadda.Application.Services;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Reading;

/// <summary>A card as the reading order sees it: identity, type and bounds (use the folded height for folded cards).</summary>
public sealed record ReadingOrderItem(Guid Id, CanvasItemType Type, CanvasRect Bounds)
{
    /// <summary>The Panel card it is in: it is read after that one, before what lies next to the panel.</summary>
    public Guid? PanelId { get; init; }
}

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

    /// <summary>The pad's table of contents.</summary>
    TableOfContents = 2
}

/// <summary>One card in reading order.</summary>
/// <param name="Id">The card.</param>
/// <param name="Index">0-based position.</param>
/// <param name="Depth">Nesting: 0 at the top level, +1 inside each TOC level and inside a panel.</param>
/// <param name="ParentId">The TOC parent or panel it is read under, or null.</param>
/// <param name="Source">Why it is here.</param>
public sealed record ReadingOrderEntry(Guid Id, int Index, int Depth, Guid? ParentId, ReadingOrderSource Source);

/// <summary>How <see cref="ReadingOrder.Compute"/> orders a pad.</summary>
/// <param name="RightToLeft">Read rows right to left (Arabic pads; see <see cref="ReadingOrder.DetectRightToLeft"/>).</param>
/// <param name="TableOfContents">The pad's table of contents, when it has one: it wins over geometry.</param>
/// <param name="IncludeSecret">Keep Secret cards (only for a pure layout use; voice, AI and export never do).</param>
public sealed record ReadingOrderOptions(
    bool RightToLeft = false,
    IReadOnlyList<ReadingOrderTocNode>? TableOfContents = null,
    bool IncludeSecret = false);

/// <summary>
/// The ONE reading order of a pad, shared by the narrated tour (S-B7), flashcard sessions (L4.13), the table of contents
/// (K1, L3.05) and exports: the table of contents when the pad has one; otherwise
/// spatial order: rows top to bottom, each row left to right, or right to left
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
        HashSet<Guid> panels = [.. remaining.Where(i => i.Type == CanvasItemType.Panel).Select(i => i.Id)];
        ILookup<Guid, ReadingOrderItem> byPanel = remaining.ToLookup(i => i.PanelId is { } id && id != i.Id && panels.Contains(id) ? id : Guid.Empty);
        foreach (ReadingOrderItem item in SortSpatially(byPanel[Guid.Empty], i => i.Bounds, options.RightToLeft))
        {
            result.Add(new ReadingOrderEntry(item.Id, result.Count, 0, null, ReadingOrderSource.Spatial));
            foreach (ReadingOrderItem held in SortSpatially(byPanel[item.Id], i => i.Bounds, options.RightToLeft))
            {
                result.Add(new ReadingOrderEntry(held.Id, result.Count, 1, item.Id, ReadingOrderSource.Spatial));
            }
        }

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
}
