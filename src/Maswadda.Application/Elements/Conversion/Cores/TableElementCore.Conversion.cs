using System.Text.Json;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Table: rows as table-row blocks. From other content: tables as they are, JSON arrays of objects as
/// rows, task rows as Task/Done columns, "key: value" rows as two columns, "a | b | c" rows as cells, other rows as one
/// column; an outline of row nodes with "Header: value" children (Table → Tree) comes back as the same grid.
/// </summary>
public sealed partial class TableElementCore : IConvertibleElementCore<TableElementCore>
{
    public static TableElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() =>
        new(Data.Cells.Select((row, r) => (ContentBlock)new TableRowBlock(row.ToList(), IsHeader: r == 0 && HasHeaderRow)));

    public static ContentImport<TableElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<TableElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var losses = new ConversionLosses();
        List<List<string>> rows;
        bool hasHeader;
        if (ContentShaping.TryGetTable(content, out rows, out hasHeader, out bool other))
        {
            if (other)
            {
                losses.Add(ConversionMessages.TextOutsideTableDropped);
            }
        }
        else if (TryRowsFromJson(content, out rows))
        {
            hasHeader = true;
        }
        else if (ContentShaping.TryGetQuestionAnswerPairs(content, out List<(string Question, string Answer)> pairs))
        {
            // Flashcard material: a Question | Answer grid.
            rows = [["Question", "Answer"], .. pairs.Select(p => new List<string> { p.Question, p.Answer })];
            hasHeader = true;
        }
        else
        {
            IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses);
            if (items.Count == 0)
            {
                return ContentImport<TableElementCore>.Reject(content.IsEmpty ? ConversionMessages.EmptyRefused : ConversionMessages.NoTextRefused);
            }

            (rows, hasHeader) = RowsFromOutline(items, losses);
        }

        if (rows.Count > MaxRows || rows.Any(r => r.Count > MaxColumns))
        {
            losses.Add($"Only the first {MaxRows} rows and {MaxColumns} columns are kept.");
        }

        var data = new TableElementData
        {
            HasHeaderRow = hasHeader,
            Cells = rows.Take(MaxRows).Select(r => r.Take(MaxColumns).ToList()).ToList()
        };
        return ContentImport<TableElementCore>.Accept(new TableElementCore(data), losses, content.Title);
    }

    private static (List<List<string>> Rows, bool HasHeader) RowsFromOutline(IReadOnlyList<OutlineItem> items, ConversionLosses losses)
    {
        // Row nodes with "Header: value" children (what Table → Tree writes) become one row per node.
        List<OutlineItem> roots = items.Where(i => i.Level == 0).ToList();
        if (roots.Count > 0 && items.Max(i => i.Level) == 1 && items[0].Level == 0 &&
            items.Where(i => i.Level == 1).All(i => ContentShaping.TrySplitKeyValue(i.Text, out _, out _)) &&
            items.Zip(items.Skip(1)).Any(p => p.First.Level == 0 && p.Second.Level == 1))
        {
            var keys = new List<string>();
            var grid = new List<Dictionary<string, string>>();
            var names = new List<string>();
            foreach (OutlineItem item in items)
            {
                if (item.Level == 0)
                {
                    names.Add(item.Text);
                    grid.Add(new Dictionary<string, string>(StringComparer.Ordinal));
                }
                else if (ContentShaping.TrySplitKeyValue(item.Text, out string key, out string value))
                {
                    if (!keys.Contains(key, StringComparer.Ordinal))
                    {
                        keys.Add(key);
                    }

                    grid[^1][key] = value;
                }
            }

            var rows = new List<List<string>> { new List<string> { "Item" }.Concat(keys).ToList() };
            rows.AddRange(names.Select((name, r) => new List<string> { name }.Concat(keys.Select(k => grid[r].GetValueOrDefault(k, string.Empty))).ToList()));
            return (rows, true);
        }

        if (items.Any(i => i.Level > 0))
        {
            losses.Add(ConversionMessages.NestingFlattened);
        }

        if (items.Any(i => i.Checked is not null))
        {
            List<List<string>> taskRows = [["Task", "Done"]];
            taskRows.AddRange(items.Select(i => new List<string> { i.Text, i.Checked == true ? "✓" : string.Empty }));
            return (taskRows, true);
        }

        int keyed = items.Count(i => ContentShaping.TrySplitKeyValue(i.Text, out _, out _));
        if (keyed > 0 && keyed * 2 >= items.Count)
        {
            return (items.Select(i => ContentShaping.TrySplitKeyValue(i.Text, out string k, out string v) ? [k, v] : new List<string> { i.Text, string.Empty }).ToList(), false);
        }

        if (items.Any(i => i.Text.Contains(" | ", StringComparison.Ordinal)))
        {
            return (items.Select(i => i.Text.Split(" | ").Select(c => c.Trim()).ToList()).ToList(), false);
        }

        return (items.Select(i => new List<string> { i.Text }).ToList(), false);
    }

    /// <summary>A JSON array of flat objects becomes a header of keys plus one row per object.</summary>
    private static bool TryRowsFromJson(ElementContent content, out List<List<string>> rows)
    {
        rows = [];
        if (content.Blocks.Count != 1 || content.Blocks[0] is not CodeBlock code || !ContentShaping.TryParseData(code, out DataNode? root) ||
            root.Kind != DataNodeKind.Array || root.Children.Count == 0 ||
            !root.Children.All(c => c.Kind == DataNodeKind.Object && c.Children.All(v => !v.IsContainer)))
        {
            return false;
        }

        var keys = new List<string>();
        foreach (DataNode field in root.Children.SelectMany(c => c.Children))
        {
            if (field.Key is not null && !keys.Contains(field.Key, StringComparer.Ordinal))
            {
                keys.Add(field.Key);
            }
        }

        rows.Add(keys);
        foreach (DataNode obj in root.Children)
        {
            rows.Add(keys.Select(k => obj.Children.FirstOrDefault(c => c.Key == k) is { } v ? CellText(v) : string.Empty).ToList());
        }

        return true;
    }

    private static string CellText(DataNode value) => value.Kind == DataNodeKind.Null ? string.Empty : value.Scalar ?? string.Empty;

    /// <summary>The grid as a JSON array (of objects keyed by the header, or of arrays without one), for Table → Data viewer.</summary>
    internal string ToJsonArray()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, IndentSize = 2 };
        if (HasHeaderRow)
        {
            List<string> header = Data.Cells[0];
            var objects = GetBodyRows()
                .Select(row => header.Select((h, c) => (Key: string.IsNullOrWhiteSpace(h) ? MarkdownBlocks.ColumnLetter(c) : h, Value: c < row.Count ? row[c] : string.Empty))
                    .GroupBy(p => p.Key)
                    .ToDictionary(g => g.Key, g => OutlineData.ParseScalar(g.First().Value)))
                .ToList();
            return JsonSerializer.Serialize(objects, options).Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        return JsonSerializer.Serialize(Data.Cells, options).Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
