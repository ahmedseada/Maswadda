using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>PDF document: file card with caption; the preview shows the PDF in WebView2; OCR action.</summary>
public sealed class PdfElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Pdf;
    public override string DisplayName => "PDF";
    public override string BadgeColor => "#DC2626";
    public override string IconKey => "IconAttach";
    public override int SliderOrder => 30;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new PdfElementViewModel(this, model, services);
}

public sealed class PdfElementViewModel : FileElementViewModel
{
    public PdfElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The preview shows the document in WebView2.</summary>
    public override bool UsesSpecializedPreview => true;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("ai.ocr", "OCR / Extract Caption (Idrak)", context.Board.OcrPrimaryItemCommand, ActionGroups.Ai, 0,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, requiresAi: true);
    }
}
