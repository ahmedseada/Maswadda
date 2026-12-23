namespace Maswadda.App.Elements;

/// <summary>The option lists behind the common Format actions (one place, used by every element's menus).</summary>
public static class CardStylePalettes
{
    public static IReadOnlyList<(string Label, string Value)> FontFamilies { get; } =
    [
        ("Default UI Font", "Default"),
        ("Segoe UI", "Segoe UI"),
        ("Tahoma", "Tahoma"),
        ("Arial", "Arial"),
        ("Georgia", "Georgia"),
        ("Consolas (Code)", "Consolas")
    ];

    public static IReadOnlyList<(string Label, string Value)> FontSizes { get; } =
    [
        ("Auto", "Auto"),
        ("11 pt", "11"),
        ("13 pt", "13"),
        ("15 pt", "15"),
        ("18 pt", "18"),
        ("22 pt", "22"),
        ("28 pt", "28")
    ];

    public static IReadOnlyList<(string Label, string Value)> BorderColors { get; } =
    [
        ("Theme Default", ""),
        ("Blue (#3B82F6)", "#3B82F6"),
        ("Emerald (#10B981)", "#10B981"),
        ("Amber (#F59E0B)", "#F59E0B"),
        ("Rose (#F43F5E)", "#F43F5E"),
        ("Violet (#8B5CF6)", "#8B5CF6")
    ];

    public static IReadOnlyList<(string Label, string Value)> TextColors { get; } =
    [
        ("Theme Default (automatic contrast)", ""),
        ("Light Ink (#F8FAFC)", "#F8FAFC"),
        ("Dark Ink (#1E293B)", "#1E293B"),
        ("Sky Blue (#60A5FA)", "#60A5FA"),
        ("Emerald (#34D399)", "#34D399"),
        ("Amber (#FBBF24)", "#FBBF24"),
        ("Coral (#F87171)", "#F87171")
    ];

    public static IReadOnlyList<(string Label, string Value)> BackgroundColors { get; } =
    [
        ("Theme Default", ""),
        ("Warm Sticky (#FEF3C7)", "#FEF3C7"),
        ("Soft Sky (#DBEAFE)", "#DBEAFE"),
        ("Soft Mint (#DCFCE7)", "#DCFCE7"),
        ("Soft Rose (#FCE7F3)", "#FCE7F3"),
        ("Deep Slate (#1E293B)", "#1E293B"),
        ("Dracula Panel (#282A36)", "#282A36"),
        ("Deep Indigo (#312E81)", "#312E81")
    ];
}
