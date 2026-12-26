namespace Maswadda.Application.Elements;

/// <summary>
/// Cuts the Markdown of <see cref="WebPageReader"/> into short parts, each complete in itself, so that a card lays out only
/// those on screen: a long text laid out as one takes a second and more.
/// </summary>
public static class ReaderParts
{
    /// <summary>A part ends after the block that reaches this length.</summary>
    public const int Characters = 1_800;

    /// <summary>The most rows of a table, or items of a list, in one part.</summary>
    public const int Rows = 20;

    public static IReadOnlyList<string> Of(string? markdown)
    {
        var parts = new List<string>();
        var part = new List<string>();
        int length = 0;
        foreach (string piece in Blocks((markdown ?? string.Empty).Split('\n')).SelectMany(Pieces))
        {
            part.Add(piece);
            length += piece.Length;
            if (length >= Characters)
            {
                End();
            }
        }

        End();
        return parts;

        void End()
        {
            if (part.Count > 0)
            {
                parts.Add(string.Join("\n\n", part));
            }

            part.Clear();
            length = 0;
        }
    }

    /// <summary>The blocks between empty lines; code keeps its empty lines, and what is indented stays with the line above.</summary>
    private static IEnumerable<List<string>> Blocks(string[] lines)
    {
        var block = new List<string>();
        string? fence = null;
        foreach (string raw in lines)
        {
            string line = raw.TrimEnd('\r');
            string text = line.TrimStart();
            if (fence is null && block.Count > 0 && block[^1].Length == 0 && line.Length > 0 && line[0] is not (' ' or '\t'))
            {
                yield return Trimmed(block);
                block = [];
            }

            if (fence is not null)
            {
                fence = text.TrimEnd() == fence ? null : fence;
            }
            else if (text.StartsWith("```", StringComparison.Ordinal))
            {
                fence = text[..text.TakeWhile(c => c == '`').Count()];
            }

            if (line.Length > 0 || block.Count > 0)
            {
                block.Add(line);
            }
        }

        if (Trimmed(block) is { Count: > 0 } last)
        {
            yield return last;
        }
    }

    private static List<string> Trimmed(List<string> block) => block.GetRange(0, block.FindLastIndex(l => l.Length > 0) + 1);

    /// <summary>A long table or list in more than one piece; other blocks as they are.</summary>
    private static IEnumerable<string> Pieces(List<string> block)
    {
        if (block.Count > Rows + 2 && block[0].StartsWith('|') && block[1].StartsWith("|--", StringComparison.Ordinal))
        {
            string noHead = string.Concat(Enumerable.Repeat("|  ", block[1].Count(c => c == '|') - 1)) + "|";
            return block.Skip(2).Chunk(Rows).Select((rows, i) => string.Join('\n', [i == 0 ? block[0] : noHead, block[1], .. rows]));
        }

        List<int> items = IsItem(block[0]) ? [.. Enumerable.Range(0, block.Count).Where(i => IsItem(block[i]))] : [];
        if (items.Count <= Rows)
        {
            return [string.Join('\n', block)];
        }

        return items.Chunk(Rows).Select(few =>
        {
            int next = items.IndexOf(few[^1]) + 1;
            return string.Join('\n', Trimmed(block.GetRange(few[0], (next < items.Count ? items[next] : block.Count) - few[0])));
        });
    }

    private static bool IsItem(string line) =>
        line.StartsWith("- ", StringComparison.Ordinal) || (line.IndexOf(". ", StringComparison.Ordinal) is > 0 and < 7 and int dot && line.AsSpan(0, dot).IndexOfAnyExceptInRange('0', '9') < 0);
}
