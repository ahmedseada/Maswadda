namespace Maswadda.Application.Ports;

/// <summary>
/// The cards behind a Ctrl+C, as Maswadda's own clipboard format keeps them: only ids. The clipboard is readable by every
/// program, so nothing of a card's content goes with them; a paste reads the cards as they are at that moment.
/// </summary>
/// <param name="PadId">The pad they were copied on.</param>
/// <param name="CardIds">The cards.</param>
public sealed record ClipboardCards(Guid PadId, IReadOnlyList<Guid> CardIds)
{
    /// <summary>The name of the clipboard format.</summary>
    public const string Format = "Maswadda.Cards";

    /// <summary>More than any real selection; a longer text is not ours.</summary>
    public const int MaxLength = 1_000_000;

    /// <summary>The pad's id, then one card id per line.</summary>
    public string Write() => string.Join('\n', CardIds.Prepend(PadId).Select(id => id.ToString("D")));

    /// <summary>Reads what <see cref="Write"/> wrote; null for anything else (any program can put this format there).</summary>
    public static ClipboardCards? Read(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return null;
        }

        var ids = new List<Guid>();
        foreach (string line in text.Split('\n'))
        {
            if (!Guid.TryParseExact(line, "D", out Guid id))
            {
                return null;
            }

            ids.Add(id);
        }

        return ids.Count > 1 ? new ClipboardCards(ids[0], ids[1..]) : null;
    }
}
