using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// Which cards are in which Panel card, and what else changes when one of them changes. A card says itself in which panel it is, in
/// its metadata, so there is no list that can point to a card that is gone. An id of a panel that is not on the pad means nothing:
/// the card is loose. That is also what a deleted panel leaves, and why undoing the deletion brings everything back.
/// </summary>
public static class PanelRules
{
    public const string MetadataName = "inPanel";

    /// <summary>Why a panel stays out of another one.</summary>
    public const string NotInPanel = "A panel can't go in a panel.";

    private const double Same = 0.01;

    /// <summary>The panel the metadata names, whether it is there or not.</summary>
    public static Guid? PanelOf(string? metadata) =>
        metadata is not null && metadata.Contains(MetadataName, StringComparison.Ordinal) ? PanelOf(CardMetadata.Parse(metadata)) : null;

    public static Guid? PanelOf(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return Guid.TryParse(metadata.GetText(MetadataName), out Guid id) ? id : null;
    }

    public static Guid? PanelOf(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.ItemType == CanvasItemType.Panel ? null : PanelOf(card.Metadata);
    }

    public static CardMetadata With(CardMetadata metadata, Guid? panel)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.WithText(MetadataName, panel?.ToString("D")); // "D", because copies find the ids by it
    }

    /// <summary>Puts a card in a panel, or takes it out of the one it is in.</summary>
    public static void Put(CanvasItem card, Guid? panel, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (PanelOf(card.Metadata) != panel)
        {
            card.SetMetadata(With(CardMetadata.Parse(card.Metadata), panel).ToJson(), now);
        }
    }

    /// <summary>The cards in a panel, as they are read: from the top down.</summary>
    public static IReadOnlyList<CanvasItem> CardsIn(IEnumerable<CanvasItem> pad, Guid panel)
    {
        ArgumentNullException.ThrowIfNull(pad);
        return [.. pad.Where(c => PanelOf(c) == panel).OrderBy(c => c.Bounds.Y).ThenBy(c => c.Bounds.X)];
    }

    /// <summary>These cards with the cards of the panels among them.</summary>
    public static IReadOnlyList<CanvasItem> WithTheirCards(IReadOnlyList<CanvasItem> cards, IEnumerable<CanvasItem> pad)
    {
        ArgumentNullException.ThrowIfNull(cards);
        HashSet<Guid> panels = [.. cards.Where(c => c.ItemType == CanvasItemType.Panel).Select(c => c.Id)];
        if (panels.Count == 0)
        {
            return cards;
        }

        HashSet<Guid> there = [.. cards.Select(c => c.Id)];
        return [.. cards, .. pad.Where(c => PanelOf(c) is { } panel && panels.Contains(panel) && there.Add(c.Id))];
    }

    /// <summary>The place of a card as it is drawn.</summary>
    public static CanvasRect DrawnPlace(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.IsCollapsed ? card.Bounds with { Height = card.IsMinimal ? 34 : 40 } : card.Bounds;
    }

    /// <summary>
    /// A change that is not written yet, with all that follows from it for panels: a moved panel takes its cards along, a panel
    /// grows and arranges its cards again, and a card that was moved or made lands in the panel it lies on.
    /// </summary>
    /// <param name="items">The cards as they are stored before the change.</param>
    /// <param name="isDecided">The change already says which card is in which panel, as when somebody drags with the mouse.</param>
    public static async Task<CanvasChangeSet> FollowAsync(
        ICanvasItemRepository items, CanvasChangeSet change, bool isDecided, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(change);
        Dictionary<Guid, CanvasItem> before = change.ItemsBefore.ToDictionary(i => i.Id);
        bool touchesPanels = change.ItemsBefore.Concat(change.ItemsAfter).Any(i => i.ItemType == CanvasItemType.Panel || PanelOf(i) is not null);
        if (!touchesPanels && (isDecided || !change.ItemsAfter.Any(i => IsNewOrMoved(before.GetValueOrDefault(i.Id), i))))
        {
            return change;
        }

        foreach (Guid board in change.AffectedBoardIds)
        {
            change = Follow(await items.GetByBoardIdAsync(board, ct).ConfigureAwait(false), board, change, isDecided, now);
        }

        return change;
    }

    /// <summary><see cref="FollowAsync"/> for one pad. <paramref name="pad"/> are its cards before the change.</summary>
    public static CanvasChangeSet Follow(IReadOnlyList<CanvasItem> pad, Guid board, CanvasChangeSet change, bool isDecided, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pad);
        ArgumentNullException.ThrowIfNull(change);
        Dictionary<Guid, CanvasItem> changed = change.ItemsAfter.ToDictionary(i => i.Id);
        HashSet<Guid> made = [.. changed.Keys.Except(change.ItemsBefore.Select(i => i.Id))]; // some are stored already
        Dictionary<Guid, CanvasItem> before = pad.Where(i => i.BoardId == board && !made.Contains(i.Id)).ToDictionary(i => i.Id);
        foreach (CanvasItem item in change.ItemsBefore.Where(i => i.BoardId == board))
        {
            before[item.Id] = item; // the pad can hold the changed card itself
        }

        HashSet<Guid> gone = [.. change.ItemsBefore.Select(i => i.Id).Where(id => !changed.TryGetValue(id, out CanvasItem? after) || after.BoardId != board)];
        Dictionary<Guid, CanvasItem> there = before.Values.Where(i => !gone.Contains(i.Id)).Concat(change.ItemsAfter.Where(i => i.BoardId == board))
            .GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.Last());
        Dictionary<Guid, CanvasItem> panels = there.Values.Where(i => i.ItemType == CanvasItemType.Panel).ToDictionary(i => i.Id);
        var added = new Dictionary<Guid, CanvasItem>();

        CanvasItem Own(Guid id)
        {
            if (!changed.ContainsKey(id) && !added.ContainsKey(id))
            {
                added[id] = there[id] = CanvasItemCopy.Clone(there[id]);
                if (panels.ContainsKey(id))
                {
                    panels[id] = there[id];
                }
            }

            return there[id];
        }

        Guid? In(CanvasItem? card) => card is not null && PanelOf(card) is { } id && panels.ContainsKey(id) ? id : null;

        List<CanvasItem> mine = [.. change.ItemsAfter.Where(i => i.BoardId == board)];

        // A copy or a moved card whose panel stayed behind is loose here, and no panel is in another one.
        foreach (CanvasItem card in mine.Where(i => PanelOf(i.Metadata) is { } id && (i.ItemType == CanvasItemType.Panel || (!before.ContainsKey(i.Id) && !panels.ContainsKey(id)))))
        {
            Put(card, null, now);
        }

        if (panels.Count == 0)
        {
            return change;
        }

        // Moved panels take their cards along.
        var moves = new Dictionary<Guid, (double X, double Y)>();
        foreach (CanvasItem panel in mine.Where(i => i.ItemType == CanvasItemType.Panel))
        {
            if (before.GetValueOrDefault(panel.Id) is { } old && IsNewOrMoved(old, panel))
            {
                moves[panel.Id] = (panel.Bounds.X - old.Bounds.X, panel.Bounds.Y - old.Bounds.Y);
            }
        }

        bool GoesAlong(CanvasItem card) => In(card) is { } panel && moves.ContainsKey(panel) && In(before.GetValueOrDefault(card.Id)) == panel;

        foreach (CanvasItem card in there.Values.Where(GoesAlong).ToList())
        {
            (double dx, double dy) = moves[In(card)!.Value];
            CanvasRect old = before[card.Id].Bounds;
            if (!IsAt(card, old.X + dx, old.Y + dy))
            {
                Own(card.Id).MoveTo(old.X + dx, old.Y + dy, now);
            }
        }

        // A card that something else than a hand moved or made lands in the panel it lies on.
        if (!isDecided)
        {
            foreach (CanvasItem card in mine.Where(i => i.ItemType != CanvasItemType.Panel && !GoesAlong(i) && IsNewOrMoved(before.GetValueOrDefault(i.Id), i)))
            {
                CanvasRect place = DrawnPlace(card);
                bool stays = In(card) is { } own && (!before.ContainsKey(card.Id) || Holds(panels[own].Bounds, place));
                if (!stays)
                {
                    Put(card, panels.Values.Where(p => !p.IsCollapsed && Holds(p.Bounds, place)).MaxBy(p => p.ZIndex)?.Id, now);
                }
            }
        }

        // The panels where something changed get their cards in order.
        HashSet<Guid> unsettled = [.. mine.Where(i => i.ItemType == CanvasItemType.Panel && !moves.ContainsKey(i.Id)).Select(i => i.Id)];
        foreach (CanvasItem card in mine)
        {
            CanvasItem? old = before.GetValueOrDefault(card.Id);
            if (In(card) != In(old) || (old is null ? In(card) is not null : DrawnPlace(old) != DrawnPlace(card)))
            {
                unsettled.UnionWith(new[] { In(card), In(old) }.OfType<Guid>());
            }
        }

        unsettled.UnionWith(gone.Select(id => In(before.GetValueOrDefault(id))).OfType<Guid>());
        foreach (Guid id in unsettled)
        {
            CanvasItem panel = panels[id];
            CanvasItem? old = before.GetValueOrDefault(id);
            (double dx, double dy) = moves.GetValueOrDefault(id);
            PanelArrange arrange = PanelElementCore.Load(panel.TextContent).Arrange;
            bool isRearranged = old is null || PanelElementCore.Load(old.TextContent).Arrange != arrange;
            var slots = new List<PanelSlot>();
            foreach (CanvasItem card in there.Values.Where(c => In(c) == id))
            {
                CanvasRect place = DrawnPlace(card);
                CanvasItem? was = before.GetValueOrDefault(card.Id) is { } stored && In(stored) == id ? stored : null;
                bool isDropped = !isRearranged && (was is null || (!GoesAlong(card) && IsNewOrMoved(was, card)));
                slots.Add(new PanelSlot(card.Id, was is null ? place : DrawnPlace(was).Translated(dx, dy), place, isDropped));
            }

            (CanvasRect box, IReadOnlyDictionary<Guid, CanvasRect> places) = PanelLayout.Settle(
                panel.Bounds, arrange, slots, CardMetadata.Parse(panel.Metadata).Direction == CardMetadata.RightToLeft,
                fits: isRearranged || Math.Abs(old!.Bounds.Width - panel.Bounds.Width) > Same);
            foreach ((Guid card, CanvasRect place) in places)
            {
                if (!IsAt(there[card], place.X, place.Y))
                {
                    Own(card).MoveTo(place.X, place.Y, now);
                }
            }

            if (!IsAt(panel, box.X, box.Y) || Math.Abs(panel.Bounds.Width - box.Width) > Same || Math.Abs(panel.Bounds.Height - box.Height) > Same)
            {
                CanvasItem grown = Own(id);
                grown.MoveTo(box.X, box.Y, now);
                grown.Resize(box.Width, box.Height, now);
            }
        }

        return added.Count == 0
            ? change
            : new CanvasChangeSet(
                change.Description, [.. change.ItemsBefore, .. added.Keys.Select(id => CanvasItemCopy.Clone(before[id]))], [.. change.ItemsAfter, .. added.Values],
                change.ConnectionsBefore, change.ConnectionsAfter) { Workspace = change.Workspace };
    }

    private static CanvasRect Translated(this CanvasRect place, double dx, double dy) => place with { X = place.X + dx, Y = place.Y + dy };

    private static bool IsAt(CanvasItem card, double x, double y) => Math.Abs(card.Bounds.X - x) <= Same && Math.Abs(card.Bounds.Y - y) <= Same;

    private static bool Holds(CanvasRect panel, CanvasRect card) =>
        card.CenterX >= panel.X && card.CenterX <= panel.Right && card.CenterY >= panel.Y && card.CenterY <= panel.Bottom;

    /// <summary>A resize from the left or the top changes the place too, but it is no move.</summary>
    private static bool IsNewOrMoved(CanvasItem? before, CanvasItem after) =>
        before is null || before.BoardId != after.BoardId
        || (!IsAt(before, after.Bounds.X, after.Bounds.Y) && Math.Abs(before.Bounds.Width - after.Bounds.Width) <= Same && Math.Abs(before.Bounds.Height - after.Bounds.Height) <= Same);
}
