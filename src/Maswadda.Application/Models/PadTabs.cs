namespace Maswadda.Application.Models;

/// <summary>What a tab close action targets. Only <see cref="ForceAll"/> ever closes pinned tabs.</summary>
public enum PadTabCloseKind
{
    /// <summary>The tab itself (never a pinned tab).</summary>
    Close,

    /// <summary>Every unpinned tab except the anchor tab.</summary>
    Others,

    /// <summary>Unpinned tabs to the right of the anchor tab.</summary>
    ToTheRight,

    /// <summary>Unpinned tabs to the left of the anchor tab.</summary>
    ToTheLeft,

    /// <summary>Every unpinned tab.</summary>
    All,

    /// <summary>Every tab, pinned ones included.</summary>
    ForceAll
}

/// <summary>
/// Pure rules of the open-pad tab strip: which tabs a close action closes, which tab becomes active afterwards,
/// where a dragged or pinned tab lands, and keyboard switching. Tabs are described by their pinned flags, in strip
/// order; pinned tabs always form one zone at the left.
/// </summary>
public static class PadTabRules
{
    /// <summary>
    /// The indices (ascending) of the tabs a close action closes. Pinned tabs are never closed except by
    /// <see cref="PadTabCloseKind.ForceAll"/>. With <paramref name="keepCurrent"/>, the bulk closes (Others, To the
    /// right, To the left, All) also keep the active tab; Close (one tab) and Force close all ignore it.
    /// </summary>
    public static IReadOnlyList<int> PlanClose(IReadOnlyList<bool> pinned, int anchor, int active, PadTabCloseKind kind, bool keepCurrent)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        bool anchorValid = anchor >= 0 && anchor < pinned.Count;
        if (!anchorValid && kind is not (PadTabCloseKind.All or PadTabCloseKind.ForceAll))
        {
            return [];
        }

        bool bulk = kind is PadTabCloseKind.Others or PadTabCloseKind.ToTheRight or PadTabCloseKind.ToTheLeft or PadTabCloseKind.All;
        var closed = new List<int>();
        for (int i = 0; i < pinned.Count; i++)
        {
            bool include = kind switch
            {
                PadTabCloseKind.Close => i == anchor && !pinned[i],
                PadTabCloseKind.Others => i != anchor && !pinned[i],
                PadTabCloseKind.ToTheRight => i > anchor && !pinned[i],
                PadTabCloseKind.ToTheLeft => i < anchor && !pinned[i],
                PadTabCloseKind.All => !pinned[i],
                PadTabCloseKind.ForceAll => true,
                _ => false
            };

            if (include && bulk && keepCurrent && i == active)
            {
                include = false;
            }

            if (include)
            {
                closed.Add(i);
            }
        }

        return closed;
    }

    /// <summary>
    /// The tab (index in the list BEFORE closing) to show after <paramref name="closed"/> are closed, or -1 when no tab
    /// is left. The active tab stays when it survives; otherwise the anchor tab (the one the action was started from),
    /// else the nearest survivor to the right of the old active tab, else to its left.
    /// </summary>
    public static int ChooseActiveAfterClose(int count, IReadOnlyCollection<int> closed, int active, int anchor)
    {
        ArgumentNullException.ThrowIfNull(closed);
        if (active >= 0 && active < count && !closed.Contains(active))
        {
            return active;
        }

        if (anchor >= 0 && anchor < count && !closed.Contains(anchor))
        {
            return anchor;
        }

        int start = Math.Clamp(active, -1, count);
        for (int i = start + 1; i < count; i++)
        {
            if (!closed.Contains(i))
            {
                return i;
            }
        }

        for (int i = Math.Min(start, count) - 1; i >= 0; i--)
        {
            if (!closed.Contains(i))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The final index of a tab dragged from <paramref name="from"/> and dropped before / after <paramref name="target"/>,
    /// or null when the drop is not allowed (pinned and unpinned tabs stay in their own zones) or changes nothing.
    /// </summary>
    public static int? PlanMove(IReadOnlyList<bool> pinned, int from, int target, bool after)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (from < 0 || from >= pinned.Count || target < 0 || target >= pinned.Count || from == target || pinned[from] != pinned[target])
        {
            return null;
        }

        int insert = after ? target + 1 : target;
        if (from < insert)
        {
            insert--;
        }

        return insert == from ? null : insert;
    }

    /// <summary>The final index of a tab moved to the end of its own zone, or null when it is already there.</summary>
    public static int? PlanMoveToZoneEnd(IReadOnlyList<bool> pinned, int from)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (from < 0 || from >= pinned.Count)
        {
            return null;
        }

        int end = pinned[from] ? PinnedCount(pinned) - 1 : pinned.Count - 1;
        return end == from ? null : end;
    }

    /// <summary>Clamps an insert position into the zone a tab belongs to (unpinned tabs never go before pinned ones).</summary>
    public static int ClampToZone(IReadOnlyList<bool> pinned, int index, bool isPinned)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        int boundary = PinnedCount(pinned);
        return isPinned ? Math.Clamp(index, 0, boundary) : Math.Clamp(index, boundary, pinned.Count);
    }

    /// <summary>Number of pinned tabs (they are always the first ones).</summary>
    public static int PinnedCount(IReadOnlyList<bool> pinned)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        int count = 0;
        foreach (bool isPinned in pinned)
        {
            if (isPinned)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Positional Ctrl+Tab / Ctrl+Shift+Tab: the next (delta = 1) or previous (delta = -1) tab, wrapping; -1 when empty.</summary>
    public static int Cycle(int count, int current, int delta)
    {
        if (count <= 0)
        {
            return -1;
        }

        if (current < 0 || current >= count)
        {
            return delta >= 0 ? 0 : count - 1;
        }

        return (((current + delta) % count) + count) % count;
    }

    /// <summary>Ctrl+1 to Ctrl+8 pick tabs 1 to 8; Ctrl+9 picks the last tab. -1 when there is no such tab.</summary>
    public static int IndexForNumber(int count, int number)
    {
        if (count <= 0)
        {
            return -1;
        }

        if (number == 9)
        {
            return count - 1;
        }

        return number is >= 1 and <= 8 && number <= count ? number - 1 : -1;
    }
}

/// <summary>A closed tab, remembered so Ctrl+Shift+T can bring it back with its place, pin and history.</summary>
public sealed record ClosedPadTab
{
    public Guid PadId { get; init; }
    public bool IsPinned { get; init; }

    /// <summary>Position in the strip when it was closed.</summary>
    public int Index { get; init; }

    /// <summary>Back history, oldest first.</summary>
    public IReadOnlyList<Guid> Back { get; init; } = [];

    /// <summary>Forward history, oldest first.</summary>
    public IReadOnlyList<Guid> Forward { get; init; } = [];
}

/// <summary>Recently closed tabs, most recent on top, capped at <see cref="Capacity"/>.</summary>
public sealed class ClosedPadTabStack
{
    public const int Capacity = 25;

    private readonly List<ClosedPadTab> _items = [];

    public int Count => _items.Count;

    /// <summary>Most recently closed first.</summary>
    public IReadOnlyList<ClosedPadTab> MostRecentFirst => Enumerable.Reverse(_items).ToList();

    /// <summary>Oldest first (the storage order).</summary>
    public IReadOnlyList<ClosedPadTab> OldestFirst => _items.ToList();

    public void Push(ClosedPadTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        _items.Add(tab);
        if (_items.Count > Capacity)
        {
            _items.RemoveAt(0);
        }
    }

    /// <summary>Takes the most recent entry whose pad still exists; entries of deleted pads are dropped on the way.</summary>
    public ClosedPadTab? Pop(Func<Guid, bool> padExists)
    {
        ArgumentNullException.ThrowIfNull(padExists);
        while (_items.Count > 0)
        {
            ClosedPadTab top = _items[^1];
            _items.RemoveAt(_items.Count - 1);
            if (padExists(top.PadId))
            {
                return top;
            }
        }

        return null;
    }

    /// <summary>Removes one specific entry (reopening a chosen closed tab). False when it is no longer there.</summary>
    public bool Remove(ClosedPadTab tab) => _items.Remove(tab);

    /// <summary>Forgets a deleted pad: its entries go, and it is dropped from every remembered history.</summary>
    public void ForgetPad(Guid padId)
    {
        _items.RemoveAll(t => t.PadId == padId);
        for (int i = 0; i < _items.Count; i++)
        {
            ClosedPadTab t = _items[i];
            if (t.Back.Contains(padId) || t.Forward.Contains(padId))
            {
                _items[i] = t with { Back = t.Back.Where(id => id != padId).ToList(), Forward = t.Forward.Where(id => id != padId).ToList() };
            }
        }
    }

    /// <summary>Replaces the contents (restoring from storage), oldest first, keeping only the newest <see cref="Capacity"/>.</summary>
    public void Load(IEnumerable<ClosedPadTab> oldestFirst)
    {
        ArgumentNullException.ThrowIfNull(oldestFirst);
        _items.Clear();
        foreach (ClosedPadTab tab in oldestFirst)
        {
            Push(tab);
        }
    }
}

/// <summary>One open tab as remembered between runs.</summary>
public sealed record PadTabState
{
    public Guid PadId { get; init; }
    public bool IsPinned { get; init; }
    public IReadOnlyList<Guid> Back { get; init; } = [];
    public IReadOnlyList<Guid> Forward { get; init; } = [];
}

/// <summary>The open-pad tab strip as remembered between runs (ui-state.json, key <see cref="StorageKey"/>).</summary>
public sealed record PadTabsState
{
    public const string StorageKey = "padTabs";

    /// <summary>Open tabs in strip order (pinned first).</summary>
    public IReadOnlyList<PadTabState> Tabs { get; init; } = [];

    /// <summary>Index of the active tab in <see cref="Tabs"/>, or -1 when no pad is open.</summary>
    public int ActiveIndex { get; init; } = -1;

    /// <summary>The "Keep current tab open in bulk closes" choice of the tab menu.</summary>
    public bool KeepCurrentOnBulkClose { get; init; }

    /// <summary>Recently closed tabs, oldest first.</summary>
    public IReadOnlyList<ClosedPadTab> RecentlyClosed { get; init; } = [];
}
