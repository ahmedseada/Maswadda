namespace Maswadda.Application.Elements;

/// <summary>A named one-click colour preset an element can apply to its card (accent bar, border, background).</summary>
public sealed record ElementStylePreset(string Key, string Label, string? AccentColor, string? BorderColor, string? BackgroundColor);

/// <summary>The single list of card style presets; the Text element offers them and legacy migration reuses them.</summary>
public static class ElementStylePresets
{
    /// <summary>Amber callout (replaces the old Callout element type).</summary>
    public static readonly ElementStylePreset Callout = new("Callout", "Callout (amber)", "#F59E0B", "#F59E0B", "#FEF3C7");

    /// <summary>Indigo banner, the look of the old Section header.</summary>
    public static readonly ElementStylePreset Banner = new("Banner", "Banner (indigo)", "#6366F1", "#6366F1", "#E0E7FF");

    /// <summary>Removes every preset colour so the card follows the theme again.</summary>
    public static readonly ElementStylePreset Plain = new("Plain", "Plain (theme colours)", null, null, null);

    public static IReadOnlyList<ElementStylePreset> All { get; } = [Callout, Banner, Plain];

    public static ElementStylePreset? Find(string? key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
}
