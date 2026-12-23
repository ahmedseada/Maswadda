using System.IO;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>PDF document: file card with caption; the preview shows the PDF in WebView2; OCR action.</summary>
public sealed class PdfElementDefinition : FileElementDefinition
{
    public override string? ResourceDictionaryPath => "Elements/Files/PdfElement.xaml";

    public override CanvasItemType Type => CanvasItemType.Pdf;
    public override string DisplayName => "PDF";
    public override string BadgeColor => "#DC2626";
    public override string IconKey => "IconAttach";
    public override int SliderOrder => 30;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new PdfElementViewModel(this, model, services);
}

/// <summary>
/// PDF card: first-page thumbnail (D27) from the Windows Shell thumbnail of the file when Windows has a PDF thumbnail
/// handler (no extra package); otherwise the name, size and caption as before.
/// </summary>
public sealed class PdfElementViewModel : FileElementViewModel
{
    private const int PageThumbnailWidth = 420;

    public PdfElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The preview shows the document in WebView2.</summary>
    public override bool UsesSpecializedPreview => true;

    protected override bool LoadsThumbnail => true;

    protected override ImageSource? DecodeThumbnail(string path) =>
        File.Exists(path) ? VideoThumbnailExtractor.TryExtractThumbnailOnly(path, PageThumbnailWidth, 560) : null;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("ai.ocr", "OCR / Extract Caption (Idrak)", context.Board.OcrPrimaryItemCommand, ActionGroups.Ai, 0,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, requiresAi: true);
    }
}
