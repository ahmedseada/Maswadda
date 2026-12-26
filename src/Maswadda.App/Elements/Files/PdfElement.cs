using System.IO;
using System.Windows.Media;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>PDF document: file card with caption; the preview shows the PDF in WebView2.</summary>
public sealed class PdfElementDefinition : FileElementDefinition
{
    public override string? ResourceDictionaryPath => "Elements/Files/PdfElement.xaml";

    public override CanvasItemType Type => CanvasItemType.Pdf;
    public override string DisplayName => "PDF";
    public override IReadOnlyList<string> OtherNames => ["document", "مستند", "ملف"];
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

    /// <summary>The text kept with the card ("Read text"), page by page; empty when it was not read.</summary>
    public IReadOnlyList<PdfPageText> Pages => PdfCardText.Read(Metadata);

    /// <summary>Keeps <paramref name="pages"/> with the card, as one undo step.</summary>
    public Task KeepPagesAsync(IReadOnlyList<PdfPageText> pages) => UpdateMetadataAsync(m => PdfCardText.With(m, pages));

    public override string SearchText => string.Join('\n', new[] { base.SearchText, PdfCardText.SearchText(Pages) }.Where(s => s.Length > 0));

    protected override string ContentName => Pages.Count == 0 ? base.ContentName : string.IsNullOrWhiteSpace(TextContent) ? "the text read from it" : "its caption and the text read from it";

    protected override bool HasOwnContent => base.HasOwnContent || Pages.Count > 0;

    protected override void ResetContent(DateTimeOffset now)
    {
        base.ResetContent(now);
        Model.SetMetadata(PdfCardText.Without(Metadata).ToJson(), now);
    }

    protected override bool LoadsThumbnail => true;

    protected override ImageSource? DecodeThumbnail(string path) =>
        File.Exists(path) ? VideoThumbnailExtractor.TryExtractThumbnailOnly(path, PageThumbnailWidth, 560) : null;
}
