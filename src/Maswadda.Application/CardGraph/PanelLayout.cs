using Maswadda.Application.Elements;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>A card of a panel. Heights are as they are drawn, so a folded card has only its header.</summary>
/// <param name="Before">Where it was before the change; the order of the cards is read from it.</param>
/// <param name="Now">Where it is, with the size it has now.</param>
/// <param name="IsDropped">Somebody just put it there, so its place decides where in the order it goes.</param>
public sealed record PanelSlot(Guid Id, CanvasRect Before, CanvasRect Now, bool IsDropped);

/// <summary>
/// Where the cards of a panel lie and how big it is. A panel grows until its cards fit and never shrinks by itself. The order
/// is kept nowhere: it is where the cards lie. Doing it twice changes nothing more.
/// </summary>
public static class PanelLayout
{
    /// <summary>The panel's own header with the space below it.</summary>
    public const double Top = 52;

    public const double Side = 16;

    public const double Gap = 16;

    /// <param name="panel">The whole panel, also while it is folded.</param>
    /// <param name="fromRight">The first card lies on the right, as in an Arabic text.</param>
    /// <param name="fits">The panel has a new width or a new arrangement, so columns that have no room go under the last one. Otherwise it grows.</param>
    public static (CanvasRect Panel, IReadOnlyDictionary<Guid, CanvasRect> Cards) Settle(
        CanvasRect panel, PanelArrange arrange, IReadOnlyList<PanelSlot> cards, bool fromRight = false, bool fits = false)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count == 0)
        {
            return (panel, new Dictionary<Guid, CanvasRect>());
        }

        if (arrange == PanelArrange.Free)
        {
            Dictionary<Guid, CanvasRect> places = cards.ToDictionary(c => c.Id, c => c.Now);
            return (Around(places.Values, panel), places);
        }

        if (fromRight)
        {
            // Laid out in a mirror, so there is one way to lay out.
            double axis = panel.CenterX;
            CanvasRect Mirror(CanvasRect r) => r with { X = (2 * axis) - r.Right };
            (CanvasRect Panel, IReadOnlyDictionary<Guid, CanvasRect> Cards) mirrored = Settle(
                panel, arrange, [.. cards.Select(c => c with { Before = Mirror(c.Before), Now = Mirror(c.Now) })], fromRight: false, fits);
            return (Mirror(mirrored.Panel), mirrored.Cards.ToDictionary(c => c.Key, c => Mirror(c.Value)));
        }

        return arrange == PanelArrange.Columns ? Columns(panel, cards, fits) : Grid(panel, cards);
    }

    /// <summary>The box that holds all <paramref name="cards"/>, and <paramref name="least"/> too when it is given.</summary>
    public static CanvasRect Around(IEnumerable<CanvasRect> cards, CanvasRect? least = null)
    {
        double left = least?.X ?? double.MaxValue, top = least?.Y ?? double.MaxValue, right = least?.Right ?? double.MinValue, bottom = least?.Bottom ?? double.MinValue;
        foreach (CanvasRect card in cards)
        {
            left = Math.Min(left, card.X - Side);
            top = Math.Min(top, card.Y - Top);
            right = Math.Max(right, card.Right + Side);
            bottom = Math.Max(bottom, card.Bottom + Side);
        }

        return new CanvasRect(left, top, right - left, bottom - top);
    }

    private static (CanvasRect Panel, IReadOnlyDictionary<Guid, CanvasRect> Cards) Columns(CanvasRect panel, IReadOnlyList<PanelSlot> cards, bool fits)
    {
        // Cards that start at about the same place are one column.
        var columns = new List<List<PanelSlot>>();
        double edge = double.MinValue;
        foreach (PanelSlot card in cards.Where(c => !c.IsDropped).OrderBy(c => c.Before.X).ThenByDescending(c => c.Before.Width))
        {
            if (columns.Count == 0 || card.Before.X >= edge)
            {
                columns.Add([]);
                edge = card.Before.X + (card.Before.Width / 2);
            }

            columns[^1].Add(card);
        }

        columns.ForEach(c => c.Sort((a, b) => a.Before.Y.CompareTo(b.Before.Y)));
        foreach (PanelSlot card in cards.Where(c => c.IsDropped).OrderBy(c => c.Now.Y).ThenBy(c => c.Now.X))
        {
            int at = columns.FindIndex(c => card.Now.CenterX < c.Max(o => LeftOf(o) + o.Now.Width) + (Gap / 2));
            if (at < 0 || (at > 0 && card.Now.CenterX < columns[at].Min(LeftOf) - (Gap / 2)))
            {
                columns.Insert(at < 0 ? columns.Count : at, [card]);
                continue;
            }

            int row = columns[at].FindIndex(o => card.Now.Y < (o.IsDropped ? o.Now : o.Before).CenterY);
            columns[at].Insert(row < 0 ? columns[at].Count : row, card);
        }

        if (fits)
        {
            double used = 0;
            int room = columns.TakeWhile((c, i) => (used += Width(c) + (i == 0 ? 0 : Gap)) <= panel.Width - (2 * Side) + 0.01 || i == 0).Count();
            columns[room - 1].AddRange(columns.Skip(room).SelectMany(c => c));
            columns.RemoveRange(room, columns.Count - room);
        }

        var places = new Dictionary<Guid, CanvasRect>();
        double x = panel.X + Side;
        foreach (List<PanelSlot> column in columns)
        {
            double y = panel.Y + Top;
            foreach (PanelSlot card in column)
            {
                places[card.Id] = card.Now with { X = x, Y = y };
                y += card.Now.Height + Gap;
            }

            x += Width(column) + Gap;
        }

        return (Around(places.Values, panel), places);

        static double Width(List<PanelSlot> column) => column.Max(c => c.Now.Width);
        static double LeftOf(PanelSlot card) => card.IsDropped ? card.Now.X : card.Before.X;
    }

    private static (CanvasRect Panel, IReadOnlyDictionary<Guid, CanvasRect> Cards) Grid(CanvasRect panel, IReadOnlyList<PanelSlot> cards)
    {
        // Cards that start at about the same height are one row.
        var order = new List<PanelSlot>();
        var row = new List<PanelSlot>();
        double edge = double.MinValue;
        foreach (PanelSlot card in cards.Where(c => !c.IsDropped).OrderBy(c => c.Before.Y).ThenBy(c => c.Before.Height))
        {
            if (card.Before.Y >= edge)
            {
                order.AddRange(row.OrderBy(c => c.Before.X));
                row.Clear();
                edge = card.Before.Y + (card.Before.Height / 2);
            }

            row.Add(card);
        }

        order.AddRange(row.OrderBy(c => c.Before.X));
        double cell = cards.Max(c => c.Now.Width);
        int columns = Math.Max(1, (int)((panel.Width - (2 * Side) + Gap) / (cell + Gap)));
        foreach (PanelSlot card in cards.Where(c => c.IsDropped).OrderBy(c => c.Now.Y).ThenBy(c => c.Now.X))
        {
            List<(double Top, double Height)> rows = [.. Places().Chunk(columns).Select(r => (r[0].Y, r.Max(p => p.Height)))];
            int at = rows.FindIndex(r => card.Now.Y <= r.Top + (r.Height / 2));
            int column = Math.Clamp((int)Math.Round((card.Now.X - panel.X - Side) / (cell + Gap)), 0, columns - 1);
            order.Insert(at < 0 ? order.Count : Math.Min((at * columns) + column, order.Count), card);
        }

        Dictionary<Guid, CanvasRect> places = order.Zip(Places()).ToDictionary(p => p.First.Id, p => p.Second);
        return (Around(places.Values, panel), places);

        List<CanvasRect> Places()
        {
            var result = new List<CanvasRect>();
            double y = panel.Y + Top;
            foreach (PanelSlot[] cells in order.Chunk(columns))
            {
                result.AddRange(cells.Select((c, i) => c.Now with { X = panel.X + Side + (i * (cell + Gap)), Y = y }));
                y += cells.Max(c => c.Now.Height) + Gap;
            }

            return result;
        }
    }
}
