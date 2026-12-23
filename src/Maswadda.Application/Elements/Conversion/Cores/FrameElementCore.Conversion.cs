using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of Frame: its description is free text (the cards inside the frame are not part of it).</summary>
public sealed partial class FrameElementCore : IConvertibleElementCore<FrameElementCore>
{
    public static FrameElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => string.IsNullOrWhiteSpace(Description)
        ? ElementContent.Empty
        : ContentTextParser.Parse(Description);

    /// <summary>Any text becomes the frame's description (verbatim when it came from free text).</summary>
    public static ContentImport<FrameElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<FrameElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var losses = new ConversionLosses();
        string description = content.SourceText is { } source && !string.IsNullOrWhiteSpace(source)
            ? ContentText.Normalize(source).Trim()
            : ContentTextWriter.Write(content, losses);
        return ContentImport<FrameElementCore>.Accept(new FrameElementCore(FromLegacySectionText(description)), losses, content.Title);
    }
}
