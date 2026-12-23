namespace Maswadda.Application.Elements.Shared;

/// <summary>Reordering of rows inside an element's data lists (swatches, options, criteria).</summary>
public static class ListReorder
{
    /// <summary>Moves the first item matching <paramref name="match"/> to <paramref name="newIndex"/> (clamped). False when none matches.</summary>
    public static bool Move<T>(List<T> list, Predicate<T> match, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(list);
        int index = list.FindIndex(match);
        if (index < 0)
        {
            return false;
        }

        T item = list[index];
        list.RemoveAt(index);
        list.Insert(Math.Clamp(newIndex, 0, list.Count), item);
        return true;
    }
}
