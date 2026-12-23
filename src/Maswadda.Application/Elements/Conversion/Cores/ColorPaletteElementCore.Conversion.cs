using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of ColorPalette: one "Name: #HEX" row per named swatch (a "#HEX" row when unnamed). Any content with
/// colour codes becomes a palette ("Name: colour" rows keep their names).
/// </summary>
public sealed partial class ColorPaletteElementCore : IConvertibleElementCore<ColorPaletteElementCore>
{
    public static ColorPaletteElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new(Data.Swatches.Select(s => string.IsNullOrWhiteSpace(s.Name)
        ? (ContentBlock)new ListItemBlock(s.Hex)
        : new KeyValueBlock(s.Name!, s.Hex)));

    public static ContentImport<ColorPaletteElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<ColorPaletteElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var core = new ColorPaletteElementCore(new ColorPaletteElementData());
        var losses = new ConversionLosses();
        int rowsWithoutColour = 0;
        foreach (OutlineItem item in ContentShaping.ToOutline(content))
        {
            if (ContentShaping.TrySplitKeyValue(item.Text, out string name, out string value) && core.Add(value, name) is not null)
            {
                continue;
            }

            if (core.AddMany(item.Text) == 0)
            {
                rowsWithoutColour++;
            }
        }

        if (core.Data.Swatches.Count == 0)
        {
            return ContentImport<ColorPaletteElementCore>.Reject("No colours found (use codes such as #3B82F6 or rgb(59, 130, 246)).");
        }

        if (rowsWithoutColour > 0)
        {
            losses.Add($"{rowsWithoutColour} row(s) without a colour are dropped.");
        }

        return ContentImport<ColorPaletteElementCore>.Accept(core, losses, content.Title);
    }
}
