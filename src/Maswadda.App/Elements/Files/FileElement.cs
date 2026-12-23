using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Any other file: name, size, missing flag and caption; opens in its default app.</summary>
public sealed class GenericFileElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.File;
    public override string DisplayName => "File";
    public override string IconKey => "IconAttach";
    public override int SliderOrder => 40;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new GenericFileElementViewModel(this, model, services);
}

public sealed class GenericFileElementViewModel : FileElementViewModel
{
    public GenericFileElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }
}
