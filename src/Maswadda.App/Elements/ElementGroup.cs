namespace Maswadda.App.Elements;

/// <summary>A category of the grouped elements toolbar: one button that opens the list of its elements.</summary>
public sealed record ElementGroup(ElementCategory Category, IReadOnlyList<ElementDefinition> Elements)
{
    public string DisplayName => Category.ToString();

    /// <summary>The icon of its first element, so a new category needs no icon of its own.</summary>
    public string IconKey => Elements[0].IconKey;

    public string ToolTip => string.Join(", ", Elements.Select(e => e.DisplayName));
}
