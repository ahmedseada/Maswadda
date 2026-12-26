using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// Fallback for element types that no definition registers yet (e.g. a newer enum value from a branch that is not
/// merged): the card still loads, shows its title and text, and stays editable. Not discovered by the registry.
/// </summary>
public sealed class GenericElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => (CanvasItemType)(-1);
    public override string DisplayName => "Element";
    public override bool ShowInSlider => false;

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction;

    public override string? ResourceDictionaryPath => "Elements/GenericElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new GenericElementViewModel(this, model, services);
}

public sealed class GenericElementViewModel : CanvasItemViewModel
{
    public GenericElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>What this card is, is not known, so its content is left alone.</summary>
    public override bool CanClear => false;

    /// <summary>Shows the stored type name, since no definition describes it.</summary>
    public override string TypeBadge => ItemType.ToString().ToUpperInvariant();
}
