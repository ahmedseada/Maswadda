using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Board geometry shared by split, combine and selection conversions: reading order of cards and neat placement of new
/// cards next to their source.
/// </summary>
// WAVE2-MERGE: M2's narrated board tour needs the same reading order; reuse CardLayout.ReadingOrder rather than adding a
// second one.
public static class CardLayout
{
    public const double Gap = 24;
    public const double ColumnGap = 40;
    public const double OffsetFromSource = 80;
    public const int MaxPerColumn = 6;

    /// <summary>
    /// Indexes of <paramref name="bounds"/> in reading order: rows from top to bottom (cards whose vertical centres fall
    /// inside the row's first card belong to that row), each row left to right.
    /// </summary>
    public static IReadOnlyList<int> ReadingOrder(IReadOnlyList<CanvasRect> bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var remaining = Enumerable.Range(0, bounds.Count).OrderBy(i => bounds[i].Y).ThenBy(i => bounds[i].X).ToList();
        var order = new List<int>(bounds.Count);
        while (remaining.Count > 0)
        {
            CanvasRect anchor = bounds[remaining[0]];
            List<int> row = remaining.Where(i => bounds[i].CenterY >= anchor.Y && bounds[i].CenterY <= anchor.Bottom).ToList();
            if (!row.Contains(remaining[0]))
            {
                row.Insert(0, remaining[0]);
            }

            order.AddRange(row.OrderBy(i => bounds[i].X));
            remaining.RemoveAll(row.Contains);
        }

        return order;
    }

    /// <summary>
    /// Positions for new cards of the given sizes: columns of up to <see cref="MaxPerColumn"/> cards starting
    /// <see cref="OffsetFromSource"/> to the right of <paramref name="source"/> (or at its top-left when
    /// <paramref name="replaceSource"/> is set), top-aligned with it.
    /// </summary>
    public static IReadOnlyList<CanvasRect> BesideSource(CanvasRect source, IReadOnlyList<(double Width, double Height)> sizes, bool replaceSource = false)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        var result = new List<CanvasRect>(sizes.Count);
        double x = replaceSource ? source.X : source.Right + OffsetFromSource;
        double y = source.Y;
        double columnWidth = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            if (i > 0 && i % MaxPerColumn == 0)
            {
                x += columnWidth + ColumnGap;
                y = source.Y;
                columnWidth = 0;
            }

            (double width, double height) = sizes[i];
            result.Add(CanvasRect.Create(Math.Round(x), Math.Round(y), width, height));
            y += height + Gap;
            columnWidth = Math.Max(columnWidth, width);
        }

        return result;
    }

    /// <summary>The smallest rectangle around every rectangle.</summary>
    public static CanvasRect Union(IReadOnlyList<CanvasRect> bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        if (bounds.Count == 0)
        {
            throw new ArgumentException("At least one rectangle is needed.", nameof(bounds));
        }

        double left = bounds.Min(b => b.X);
        double top = bounds.Min(b => b.Y);
        return CanvasRect.Create(left, top, bounds.Max(b => b.Right) - left, bounds.Max(b => b.Bottom) - top);
    }
}
