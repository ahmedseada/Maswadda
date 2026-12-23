using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of Counter: its display text ("12 km" or "45 / 100 km (45%)"); a number line becomes a counter.</summary>
public sealed partial class CounterElementCore : IConvertibleElementCore<CounterElementCore>
{
    public static CounterElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new([new ParagraphBlock(DisplayText)]);

    public static ContentImport<CounterElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<CounterElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        IReadOnlyList<string> lines = content.PlainLines();
        Match match = lines.Count == 1 ? CounterLine().Match(lines[0].Trim()) : Match.Empty;
        if (!match.Success || !InvariantNumber.TryParse(match.Groups["value"].Value, out decimal value))
        {
            return ContentImport<CounterElementCore>.Reject("Needs one number, such as \"12\" or \"45 / 100 km\".");
        }

        var data = new CounterElementData { Value = value, Unit = match.Groups["unit"].Success ? match.Groups["unit"].Value.Trim() : null };
        if (match.Groups["target"].Success && InvariantNumber.TryParse(match.Groups["target"].Value, out decimal target) && target > 0)
        {
            data.Mode = CounterMode.Progress;
            data.Target = target;
        }

        return ContentImport<CounterElementCore>.Accept(new CounterElementCore(data), suggestedTitle: content.Title);
    }

    [GeneratedRegex(@"^(?<value>-?\d+(?:\.\d+)?)(?:\s*/\s*(?<target>\d+(?:\.\d+)?))?(?:\s+(?<unit>[^\d(][^(]{0,23}?))?(?:\s*\(\d+(?:\.\d+)?%\))?$")]
    private static partial Regex CounterLine();
}
