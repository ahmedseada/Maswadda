using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>Writes an outline as a Mermaid <c>mindmap</c> and reads a mind map back into outline rows.</summary>
public static partial class MermaidMindmap
{
    /// <summary>True when the source's first meaningful line is <c>mindmap</c>.</summary>
    public static bool IsMindmap(string? source) =>
        ContentText.Lines(source).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("%%", StringComparison.Ordinal)) is "mindmap";

    /// <summary>
    /// A mind map of the rows. A single top-level row is the root; otherwise <paramref name="rootText"/> (the card title)
    /// becomes the root. Brackets inside row text are softened so Mermaid does not read them as node shapes.
    /// </summary>
    public static string FromOutline(IReadOnlyList<OutlineItem> items, string? rootText, out bool simplifiedText)
    {
        ArgumentNullException.ThrowIfNull(items);
        simplifiedText = false;
        var sb = new StringBuilder("mindmap\n");
        bool singleRoot = items.Count > 0 && items.Count(i => i.Level == 0) == 1 && items[0].Level == 0;
        int shift;
        if (singleRoot)
        {
            shift = 0;
        }
        else
        {
            sb.Append("  root((").Append(Clean(string.IsNullOrWhiteSpace(rootText) ? "Mind map" : rootText!, ref simplifiedText)).Append("))\n");
            shift = 1;
        }

        for (int i = 0; i < items.Count; i++)
        {
            OutlineItem item = items[i];
            string text = Clean(item.Text, ref simplifiedText);
            int depth = item.Level + shift;
            sb.Append(new string(' ', 2 + (depth * 2)));
            sb.Append(singleRoot && i == 0 ? $"root(({text}))" : text);
            sb.Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Rows of a mind map. A root equal to <paramref name="title"/> is dropped (it was added on the way in).</summary>
    public static IReadOnlyList<OutlineItem> ToOutline(string source, string? title)
    {
        var raw = new List<(int Columns, string Text)>();
        bool started = false;
        foreach (string line in ContentText.Lines(source))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal) || trimmed.StartsWith("::", StringComparison.Ordinal))
            {
                continue;
            }

            if (!started)
            {
                started = trimmed == "mindmap";
                continue;
            }

            int columns = line.Length - line.TrimStart().Length;
            raw.Add((columns, NodeText(trimmed)));
        }

        if (raw.Count == 0)
        {
            return [];
        }

        // Levels come from the distinct indentation widths in order of appearance under each parent.
        var levels = new List<int>();
        var stack = new List<int>();
        foreach ((int columns, _) in raw)
        {
            while (stack.Count > 0 && stack[^1] >= columns)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            levels.Add(stack.Count);
            stack.Add(columns);
        }

        var items = raw.Select((r, i) => new OutlineItem(r.Text, levels[i])).ToList();
        bool singleRoot = items.Count(i => i.Level == 0) == 1;
        bool syntheticRoot = singleRoot && items.Count > 1 &&
                             (string.Equals(items[0].Text, title?.Trim(), StringComparison.Ordinal) || items[0].Text == "Mind map");
        return syntheticRoot
            ? items.Skip(1).Select(i => i with { Level = i.Level - 1 }).ToList()
            : items;
    }

    private static string NodeText(string trimmed)
    {
        string text = ClassSuffix().Replace(trimmed, string.Empty);
        Match shaped = ShapedNode().Match(text);
        return shaped.Success ? shaped.Groups["text"].Value.Trim().Trim('"').Trim('`') : text.Trim();
    }

    private static string Clean(string text, ref bool simplified)
    {
        string one = ElementText.OneLine(text);
        string cleaned = Brackets().Replace(one, " ").Replace("  ", " ", StringComparison.Ordinal).Trim();
        if (!string.Equals(cleaned, one, StringComparison.Ordinal))
        {
            simplified = true;
        }

        return cleaned.Length == 0 ? "…" : cleaned;
    }

    [GeneratedRegex(@"^[\w-]*\s*(\(\(|\)\)|\(|\[|\{\{|\))(?<text>.*?)(\)\)|\(\(|\)|\]|\}\}|\()$")]
    private static partial Regex ShapedNode();

    [GeneratedRegex(@"\s*:::\s*[\w\s-]+$")]
    private static partial Regex ClassSuffix();

    [GeneratedRegex(@"[()\[\]{}]")]
    private static partial Regex Brackets();
}
