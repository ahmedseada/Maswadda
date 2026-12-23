namespace Maswadda.Application.Elements.Shared;

/// <summary>Short, stable identifiers for rows inside an element's data (swatches, options, criteria).</summary>
public static class ElementIds
{
    /// <summary>Returns a new 12-character lowercase hex id.</summary>
    public static string New() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>Returns <paramref name="id"/> when it is usable, otherwise a new id.</summary>
    public static string Ensure(string? id) => string.IsNullOrWhiteSpace(id) ? New() : id.Trim();

    /// <summary>Gives every item a non-empty id that is unique within <paramref name="items"/>, keeping existing ids where possible.</summary>
    public static void EnsureUnique<T>(IEnumerable<T> items, Func<T, string?> getId, Action<T, string> setId)
    {
        ArgumentNullException.ThrowIfNull(items);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (T item in items)
        {
            string id = Ensure(getId(item));
            while (!seen.Add(id))
            {
                id = New();
            }

            setId(item, id);
        }
    }
}
