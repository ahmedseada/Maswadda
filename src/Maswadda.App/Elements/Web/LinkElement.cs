using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Web link (URL in <c>text_content</c>); the preview browses it in WebView2. Also hosts migrated Browser cards.</summary>
public sealed class LinkElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Link;
    public override string DisplayName => "Web Link";
    public override string Description => "Web link card; browse it in the popup viewer";
    public override string BadgeText => "LINK";
    public override string BadgeColor => "#0284C7";
    public override string IconKey => "IconGlobe";
    public override ElementCategory Category => ElementCategory.Web;
    public override int SliderOrder => 0;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/Web/LinkElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new LinkElementViewModel(this, model, services);

    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? url = await context.Services.PromptAsync(
            "Add Web Link",
            "Enter webpage URL to pin onto the board:",
            initialValue: "https://",
            placeholder: "https://example.com");

        if (string.IsNullOrWhiteSpace(url) || string.Equals(url.Trim(), "https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return await context.Board.CreateLinkAtAsync(origin.X, origin.Y, url.Trim());
    }
}

public sealed class LinkElementViewModel : CanvasItemViewModel
{
    public LinkElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The URL (stored in TextContent).</summary>
    public string Url => TextContent ?? string.Empty;

    public override bool CanOpenLink => !string.IsNullOrWhiteSpace(TextContent);

    /// <summary>The preview is a live WebView2 browser.</summary>
    public override bool UsesSpecializedPreview => true;

    public override string ToMarkdown() =>
        string.IsNullOrWhiteSpace(Url) ? MarkdownBlocks.Heading(Title) : $"[{MarkdownBlocks.EscapeInline(Title)}]({Url.Trim()})";

    public override string ToPlainText() => string.IsNullOrWhiteSpace(Url) ? Title : $"{Title} {Url}";

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Browse in Popup Viewer", context.Board.PreviewPrimaryCommand);
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        OnPropertyChanged(nameof(Url));
        OnPropertyChanged(nameof(CanOpenLink));
    }
}
