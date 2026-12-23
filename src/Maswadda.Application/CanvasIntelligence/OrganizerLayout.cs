using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>Result of <see cref="OrganizerLayout.Arrange"/>: one frame per group and a new position per card.</summary>
public sealed record OrganizerLayoutResult(IReadOnlyList<CanvasRect> Frames, IReadOnlyDictionary<Guid, CanvasRect> Positions);

/// <summary>
/// Non-overlapping group layout: each group becomes a block with a heading band and its cards in a near-square grid
/// (reading order kept from the current positions); blocks are packed in rows with wide gaps between groups.
/// </summary>
public static class OrganizerLayout
{
    public const double CardGap = 24.0;
    public const double GroupGap = 140.0;
    public const double HeaderHeight = 96.0;
    public const double Padding = 24.0;

    /// <summary>Lays out <paramref name="groups"/> (cards with their current bounds) from the given origin.</summary>
    public static OrganizerLayoutResult Arrange(
        IReadOnlyList<IReadOnlyList<(Guid Id, CanvasRect Bounds)>> groups,
        double originX,
        double originY)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var blocks = new List<(double Width, double Height, List<(Guid Id, double X, double Y, CanvasRect Bounds)> Cells)>();
        foreach (IReadOnlyList<(Guid Id, CanvasRect Bounds)> group in groups)
        {
            blocks.Add(LayoutBlock(group));
        }

        double totalArea = blocks.Sum(b => b.Width * b.Height);
        double shelfLimit = Math.Max(1600.0, Math.Sqrt(Math.Max(1.0, totalArea)) * 1.6);

        var frames = new List<CanvasRect>(blocks.Count);
        var positions = new Dictionary<Guid, CanvasRect>();
        double x = originX, y = originY, shelfHeight = 0;
        foreach ((double width, double height, List<(Guid Id, double X, double Y, CanvasRect Bounds)> cells) in blocks)
        {
            if (x > originX && x - originX + width > shelfLimit)
            {
                x = originX;
                y += shelfHeight + GroupGap;
                shelfHeight = 0;
            }

            frames.Add(CanvasRect.Create(x, y, width, height));
            foreach ((Guid id, double cx, double cy, CanvasRect bounds) in cells)
            {
                positions[id] = CanvasRect.Create(x + cx, y + cy, bounds.Width, bounds.Height);
            }

            x += width + GroupGap;
            shelfHeight = Math.Max(shelfHeight, height);
        }

        return new OrganizerLayoutResult(frames, positions);
    }

    private static (double Width, double Height, List<(Guid Id, double X, double Y, CanvasRect Bounds)> Cells) LayoutBlock(
        IReadOnlyList<(Guid Id, CanvasRect Bounds)> group)
    {
        var cells = new List<(Guid, double, double, CanvasRect)>(group.Count);
        if (group.Count == 0)
        {
            return (320, HeaderHeight + Padding, cells);
        }

        var ordered = group.OrderBy(g => Math.Round(g.Bounds.Y / 40.0)).ThenBy(g => g.Bounds.X).ToList();
        int columns = (int)Math.Ceiling(Math.Sqrt(ordered.Count));
        double y = HeaderHeight;
        double maxRowWidth = 0;
        for (int start = 0; start < ordered.Count; start += columns)
        {
            double x = Padding;
            double rowHeight = 0;
            foreach ((Guid id, CanvasRect bounds) in ordered.Skip(start).Take(columns))
            {
                cells.Add((id, x, y, bounds));
                x += bounds.Width + CardGap;
                rowHeight = Math.Max(rowHeight, bounds.Height);
            }

            maxRowWidth = Math.Max(maxRowWidth, x - CardGap + Padding);
            y += rowHeight + CardGap;
        }

        double width = Math.Max(320, maxRowWidth);
        double height = y - CardGap + Padding;
        return (width, height, cells);
    }
}
