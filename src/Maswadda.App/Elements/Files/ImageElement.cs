using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Image with caption; zoom, filters and the interactive OCR overlay live in the preview.</summary>
public sealed class ImageElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Image;
    public override string DisplayName => "Image";
    public override string BadgeColor => "#059669";
    public override string IconKey => "IconPreview";
    public override int SliderOrder => 0;
    public override string? ResourceDictionaryPath => "Elements/Files/ImageElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new ImageElementViewModel(this, model, services);
}

/// <summary>Image element: thumbnail decoded off the UI thread plus the Level 1/2 vision actions.</summary>
public sealed class ImageElementViewModel : FileElementViewModel
{
    private const int ThumbnailDecodeWidth = 480;

    public ImageElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The preview offers zoom, enhancement filters and the OCR overlay.</summary>
    public override bool UsesSpecializedPreview => true;

    protected override bool LoadsThumbnail => true;

    protected override bool ReportsThumbnailErrors => true;

    protected override ImageSource? DecodeThumbnail(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bitmap.DecodePixelWidth = ThumbnailDecodeWidth;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add("ai.ocr", "OCR / Extract Caption (Idrak)", b.OcrPrimaryItemCommand, ActionGroups.Ai, 0, Everywhere, requiresAi: true);

        // B2's Pad ▾ command, offered on the card it applies to (structural, so in the context menu).
        if (b.SetCardImageAsBackgroundCommand is { } setBackground)
        {
            actions.Add("image.setBackground", "Set as Pad Background", setBackground, ActionGroups.Open, 60,
                ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, parameter: this,
                toolTip: "Use this image as the pad's background (Pad ▾ adjusts fill, dim and blur)");
        }
        actions.Add("image.optimize", "Optimize Vault Image Size (Idrak)", b.CompactPrimaryImageCommand, ActionGroups.Ai, 10, Everywhere,
            toolTip: "Compact image to optimized JPEG in vault (Idrak.Imaging)");
        actions.Add(new ActionDescriptor("image.vision", "Image Spatial Workflows (Idrak)")
        {
            Group = ActionGroups.Ai,
            Order = 20,
            Placement = Everywhere,
            RequiresAi = true,
            ToolTip = "Level 2 Spatial Vision Workflows (L2.05–L2.11)",
            Children =
            [
                new ActionDescriptor("image.vision.deskew", "Flatten Photo / Deskew", b.RectifyPrimaryImageCommand),
                new ActionDescriptor("image.vision.isolateInk", "Isolate Sketch / Ink PNG", b.IsolatePrimaryInkCommand),
                new ActionDescriptor("image.vision.splitRegions", "Split Screenshot into UI Regions", b.SplitPrimaryImageRegionsCommand),
                new ActionDescriptor("image.vision.cutout", "Subject Cutout Mask PNG", b.CutoutPrimarySubjectCommand),
                new ActionDescriptor("image.vision.classifyGrid", "Classify Handwritten Grid / Checkboxes", b.ClassifyPrimaryImageGridCommand),
                new ActionDescriptor("image.vision.palette", "Sample & Apply Palette Harmony", b.ApplyPrimaryImagePaletteCommand),
                new ActionDescriptor("image.vision.normalizeScan", "Normalize Scan Lighting & Shadows", b.NormalizePrimaryScanCommand)
            ]
        });
    }
}
