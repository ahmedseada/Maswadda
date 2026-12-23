using System.Globalization;
using Maswadda.Application.Models;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.Services;

/// <summary>
/// The single set of rules for how pads and folders are grouped and ordered in the sidebar.
/// The workspace service uses it to write orders and the sidebar uses it to display them, so both always agree.
/// </summary>
public static class PadOrdering
{
    /// <summary>Display order of pads inside any section: sort order, then newest first.</summary>
    public static IReadOnlyList<T> SortPads<T>(IEnumerable<T> pads, Func<T, Board> board) =>
        pads.OrderBy(p => board(p).SortOrder)
            .ThenByDescending(p => board(p).CreatedAt)
            .ThenBy(p => board(p).Id)
            .ToList();

    /// <summary>Display order of folders: sort order, then name.</summary>
    public static IReadOnlyList<T> SortFolders<T>(IEnumerable<T> folders, Func<T, BoardFolder> folder) =>
        folders.OrderBy(f => folder(f).SortOrder)
            .ThenBy(f => folder(f).Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => folder(f).CreatedAt)
            .ToList();

    /// <summary>
    /// Re-orders an already manually-ordered list for display: Manual keeps it, Name sorts alphabetically,
    /// RecentlyEdited puts the most recently edited first.
    /// </summary>
    public static IReadOnlyList<T> ApplySort<T>(IReadOnlyList<T> manualOrder, PadSortMode mode, Func<T, string> name, Func<T, DateTimeOffset> lastEdited) =>
        mode switch
        {
            PadSortMode.Name => manualOrder.OrderBy(name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            PadSortMode.RecentlyEdited => manualOrder.OrderByDescending(lastEdited).ToList(),
            _ => manualOrder
        };

    /// <summary>
    /// True when <paramref name="board"/> is shown in <paramref name="section"/>.
    /// Pinned pads appear in Pinned AND in their home (their folder, or Ungrouped).
    /// A pad whose folder no longer exists counts as ungrouped.
    /// </summary>
    public static bool IsInSection(Board board, PadSectionRef section, IReadOnlySet<Guid> existingFolderIds) =>
        section.Kind switch
        {
            PadSectionKind.Pinned => board.IsPinned,
            PadSectionKind.Folder => section.FolderId is { } fid && board.FolderId == fid,
            _ => board.FolderId is not { } folderId || !existingFolderIds.Contains(folderId)
        };

    /// <summary>The pads of one section, in display order.</summary>
    public static IReadOnlyList<T> PadsInSection<T>(IEnumerable<T> pads, Func<T, Board> board, PadSectionRef section, IReadOnlySet<Guid> existingFolderIds) =>
        SortPads(pads.Where(p => IsInSection(board(p), section, existingFolderIds)), board);

    /// <summary>Moves <paramref name="item"/> next to <paramref name="anchor"/> (or to the end when there is no anchor).</summary>
    public static IReadOnlyList<Guid> PlaceNextTo(IReadOnlyList<Guid> order, Guid item, Guid? anchor, bool after)
    {
        if (anchor == item && order.Contains(item))
        {
            return order;
        }

        List<Guid> result = order.Where(id => id != item).ToList();
        int anchorIndex = anchor is { } a ? result.IndexOf(a) : -1;
        if (anchorIndex < 0)
        {
            result.Add(item);
        }
        else
        {
            result.Insert(after ? anchorIndex + 1 : anchorIndex, item);
        }

        return result;
    }

    /// <summary>Moves <paramref name="item"/> by <paramref name="delta"/> places, clamped to the list. Returns null when nothing moves.</summary>
    public static IReadOnlyList<Guid>? MoveBy(IReadOnlyList<Guid> order, Guid item, int delta)
    {
        List<Guid> result = order.ToList();
        int index = result.IndexOf(item);
        if (index < 0)
        {
            return null;
        }

        int target = Math.Clamp(index + delta, 0, result.Count - 1);
        if (target == index)
        {
            return null;
        }

        result.RemoveAt(index);
        result.Insert(target, item);
        return result;
    }

    /// <summary>
    /// Applies a new order to one section while every other pad keeps its relative order: the section's members
    /// are poured, in their new order, into the global positions they already occupy. Returns only the pads whose
    /// sort order changes, so titles and every other column are never touched.
    /// </summary>
    public static IReadOnlyList<SortOrderAssignment> ReorderSection(IReadOnlyList<Board> allBoards, IReadOnlyList<Guid> desiredSectionOrder)
    {
        var known = new HashSet<Guid>(allBoards.Select(b => b.Id));
        var members = new HashSet<Guid>(desiredSectionOrder.Where(known.Contains));
        var queue = new Queue<Guid>(desiredSectionOrder.Where(members.Contains).Distinct());
        var newGlobal = new List<Guid>(allBoards.Count);
        foreach (Board board in SortPads(allBoards, b => b))
        {
            newGlobal.Add(members.Contains(board.Id) ? queue.Dequeue() : board.Id);
        }

        return Densify(newGlobal, allBoards.ToDictionary(b => b.Id, b => b.SortOrder));
    }

    /// <summary>Dense 0..n-1 sort orders for <paramref name="order"/>, returning only the entries that change.</summary>
    public static IReadOnlyList<SortOrderAssignment> Densify(IReadOnlyList<Guid> order, IReadOnlyDictionary<Guid, int> currentSortOrders)
    {
        List<SortOrderAssignment> changes = [];
        for (int i = 0; i < order.Count; i++)
        {
            if (!currentSortOrders.TryGetValue(order[i], out int existing) || existing != i)
            {
                changes.Add(new SortOrderAssignment(order[i], i));
            }
        }

        return changes;
    }

    /// <summary>"Pad N" with the smallest N that no existing pad uses.</summary>
    public static string NextDefaultPadTitle(IEnumerable<string> existingTitles)
    {
        var taken = new HashSet<string>(existingTitles.Select(t => t.Trim()), StringComparer.CurrentCultureIgnoreCase);
        for (int n = 1; ; n++)
        {
            string candidate = string.Create(CultureInfo.InvariantCulture, $"Pad {n}");
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
