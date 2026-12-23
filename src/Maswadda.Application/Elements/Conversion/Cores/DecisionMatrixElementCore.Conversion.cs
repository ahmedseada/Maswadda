using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of DecisionMatrix: a table with header "Option | Cost (×3) | … | Total" and one row per option, so it
/// becomes a Table and comes back unchanged. From a table: the first column is the options, the other columns are the
/// criteria (weights read from "(×3)"), numbers are scores. From an outline: option rows with "criterion: score"
/// children, or a flat list of options to score.
/// </summary>
public sealed partial class DecisionMatrixElementCore : IConvertibleElementCore<DecisionMatrixElementCore>
{
    private const string TotalHeader = "Total";

    public static DecisionMatrixElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent()
    {
        DecisionMatrixResult result = Compute();
        var blocks = new List<ContentBlock> { new TableRowBlock(HeaderCells(bold: false), IsHeader: true) };
        blocks.AddRange(result.Options.Select(row => new TableRowBlock(RowCells(row, bold: false))));
        return new ElementContent(blocks);
    }

    public static ContentImport<DecisionMatrixElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<DecisionMatrixElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var losses = new ConversionLosses();
        var core = new DecisionMatrixElementCore(new DecisionMatrixElementData());
        var scores = new List<(string Option, string Criterion, string Value)>();
        if (ContentShaping.TryGetTable(content, out List<List<string>> rows, out bool hasHeader, out bool other))
        {
            if (other)
            {
                losses.Add(ConversionMessages.TextOutsideTableDropped);
            }

            int columns = rows.Max(r => r.Count);
            List<string> header = hasHeader ? rows[0] : Enumerable.Range(0, columns).Select(c => c == 0 ? "Option" : $"Criterion {c}").ToList();
            int lastCriterion = columns - 1;
            if (lastCriterion >= 1 && lastCriterion < header.Count && string.Equals(StripBold(header[lastCriterion]), TotalHeader, StringComparison.OrdinalIgnoreCase))
            {
                lastCriterion--;
            }

            var criterionIds = new List<string>();
            for (int c = 1; c <= lastCriterion; c++)
            {
                (string name, decimal weight) = ParseCriterion(c < header.Count ? header[c] : $"Criterion {c}");
                criterionIds.Add(core.AddCriterion(name, weight).Id);
            }

            foreach (List<string> row in rows.Skip(hasHeader ? 1 : 0))
            {
                DecisionOption option = core.AddOption(StripBold(row.Count > 0 ? row[0] : string.Empty).TrimEnd('✓').Trim());
                for (int c = 1; c <= lastCriterion && c < row.Count; c++)
                {
                    scores.Add((option.Id, criterionIds[c - 1], row[c]));
                }
            }
        }
        else
        {
            IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses);
            if (items.Count == 0)
            {
                return ContentImport<DecisionMatrixElementCore>.Reject("Needs options to compare: a table, or a list of options.");
            }

            var criteria = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DecisionOption? current = null;
            foreach (OutlineItem item in items)
            {
                if (item.Level == 0)
                {
                    current = core.AddOption(item.Text);
                }
                else if (current is not null && ContentShaping.TrySplitKeyValue(item.Text, out string key, out string value))
                {
                    if (!criteria.TryGetValue(key, out string? id))
                    {
                        (string name, decimal weight) = ParseCriterion(key);
                        id = core.AddCriterion(name, weight).Id;
                        criteria[key] = id;
                    }

                    scores.Add((current.Id, id, value));
                }
                else
                {
                    losses.Add("Nested rows that are not \"criterion: score\" are dropped.");
                }
            }

        }

        if (core.Data.Options.Count == 0)
        {
            return ContentImport<DecisionMatrixElementCore>.Reject("Needs at least one option row.");
        }

        if (core.Data.Criteria.Count == 0)
        {
            core.AddCriterion("Score", 1);
            losses.Add("Scores start at 0: fill them in on the matrix.");
        }

        decimal max = DefaultMaxScore;
        var parsed = new List<(string Option, string Criterion, decimal Score)>();
        int notNumbers = 0;
        foreach ((string optionId, string criterionId, string value) in scores)
        {
            if (InvariantNumber.TryParse(StripBold(value).Trim(), out decimal score))
            {
                parsed.Add((optionId, criterionId, score));
                max = Math.Max(max, Math.Ceiling(score));
            }
            else if (!string.IsNullOrWhiteSpace(value))
            {
                notNumbers++;
            }
        }

        if (notNumbers > 0)
        {
            losses.Add($"{notNumbers} cell(s) that are not numbers become 0.");
        }

        core.SetMaxScore(max);
        foreach ((string optionId, string criterionId, decimal score) in parsed)
        {
            core.SetScore(optionId, criterionId, Math.Max(0, score));
        }

        return ContentImport<DecisionMatrixElementCore>.Accept(core, losses, content.Title);
    }

    /// <summary>"Cost (×3)", "Cost (x3)" or "Cost (w=3)" → ("Cost", 3); anything else has weight 1.</summary>
    private static (string Name, decimal Weight) ParseCriterion(string header)
    {
        string text = StripBold(header).Trim();
        Match weighted = WeightSuffix().Match(text);
        if (weighted.Success && decimal.TryParse(weighted.Groups["w"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal weight))
        {
            return (text[..weighted.Index].Trim(), weight);
        }

        return (text.Length == 0 ? "Criterion" : text, 1);
    }

    private static string StripBold(string text) => text.Replace("**", string.Empty, StringComparison.Ordinal).Trim();

    [GeneratedRegex(@"\s*\((?:×|x|\*|w\s*=\s*)\s*(?<w>\d+(?:\.\d+)?)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WeightSuffix();
}
