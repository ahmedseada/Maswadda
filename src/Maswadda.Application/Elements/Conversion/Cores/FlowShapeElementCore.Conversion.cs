using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of FlowShape: its label as a paragraph; a short text becomes a process box (a question a decision).</summary>
public sealed partial class FlowShapeElementCore : IConvertibleElementCore<FlowShapeElementCore>
{
    /// <summary>The longest label that still fits a shape.</summary>
    public const int MaxConvertedLabelLength = 240;

    public static FlowShapeElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => string.IsNullOrWhiteSpace(Data.Text)
        ? ElementContent.Empty
        : new ElementContent([new ParagraphBlock(Data.Text.Trim())]);

    public static ContentImport<FlowShapeElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<FlowShapeElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        IReadOnlyList<string> lines = content.PlainLines();
        if (lines.Count == 0)
        {
            return ContentImport<FlowShapeElementCore>.Reject(ConversionMessages.EmptyRefused);
        }

        var losses = new ConversionLosses();
        string text = ContentShaping.IsSingleText(content) && content.Blocks[0] is ParagraphBlock paragraph
            ? paragraph.Text.Trim()
            : string.Join(' ', lines.Select(l => l.Trim()));
        if (!ContentShaping.IsSingleText(content))
        {
            losses.Add(ConversionMessages.JoinedIntoOne);
        }

        if (text.Length > MaxConvertedLabelLength)
        {
            return ContentImport<FlowShapeElementCore>.Reject($"Too long for a flow shape (over {MaxConvertedLabelLength} characters). Use Split first.");
        }

        FlowShapeKind kind = text.TrimEnd().EndsWith('?') ? FlowShapeKind.Decision : FlowShapeKind.Process;
        return ContentImport<FlowShapeElementCore>.Accept(new FlowShapeElementCore(new FlowShapeElementData { Shape = kind, Text = text }), losses, ContentText.Shorten(text, 48));
    }
}
