using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// Placeholder for the Frame element (its UI is built by the new-elements work). It keeps cards migrated from the
/// legacy SectionHeader type loading and rendering as a titled container showing the frame description, using the
/// real <see cref="FrameElementCore"/> for the data so the stored format already matches the final element.
/// A real Frame definition for <see cref="CanvasItemType.Frame"/> replaces this one automatically
/// (see <see cref="IsPlaceholder"/>); delete this file then.
/// </summary>
public sealed class FramePlaceholderElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Frame;
    public override string DisplayName => "Frame";
    public override string Description => "Titled container";
    public override string BadgeText => "FRAME";
    public override string BadgeColor => "#6366F1";
    public override string IconKey => "IconSection";
    public override ElementCategory Category => ElementCategory.Structure;
    public override bool ShowInSlider => false;
    public override bool IsPlaceholder => true;
    public override Size DefaultSize => new(FrameElementCore.DefaultWidth, FrameElementCore.DefaultHeight);

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction;

    public override string? ResourceDictionaryPath => "Elements/Structure/FramePlaceholderElement.xaml";

    /// <summary>Plain text (a migrated SectionHeader body) loads as the frame description.</summary>
    public override IPersistedElementCore? LoadCore(string? storedText) => FrameElementCore.Load(storedText);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new FramePlaceholderElementViewModel(this, model, services);
}

/// <summary>Frame placeholder: edits the frame description through its <see cref="FrameElementCore"/>.</summary>
public sealed class FramePlaceholderElementViewModel : CanvasItemViewModel
{
    private string? _frameDescription;

    public FramePlaceholderElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The frame's description (a migrated SectionHeader's banner text).</summary>
    public string? FrameDescription
    {
        get => _frameDescription;
        set => SetProperty(ref _frameDescription, value);
    }

    private FrameElementCore? Frame => PersistedCore as FrameElementCore;

    protected override void LoadElementData() => FrameDescription = Frame?.Description;

    protected override void WriteElementData()
    {
        Frame?.SetDescription(FrameDescription);
        base.WriteElementData();
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        FrameDescription = Frame?.Description;
    }
}
