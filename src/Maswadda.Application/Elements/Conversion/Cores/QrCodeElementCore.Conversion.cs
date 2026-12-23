using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of QrCode: a link block for URLs, a paragraph for other text. A link or a short text becomes a code.</summary>
public sealed partial class QrCodeElementCore : IConvertibleElementCore<QrCodeElementCore>
{
    /// <summary>Longest text offered for a QR code (larger codes stop scanning reliably).</summary>
    public const int MaxConvertedLength = 1200;

    public static QrCodeElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent()
    {
        string content = Data.Content.Trim();
        if (content.Length == 0)
        {
            return ElementContent.Empty;
        }

        return new ElementContent([TryGetUrl(out Uri? url) ? new LinkBlock(url.OriginalString) : new ParagraphBlock(content)])
        {
            Omissions = Data.DarkColor != "#000000" || Data.LightColor != "#FFFFFF" ? ["The QR code colours are not kept."] : []
        };
    }

    public static ContentImport<QrCodeElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (content.IsSensitive)
        {
            return ContentImport<QrCodeElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        if (content.IsEmpty)
        {
            return ContentImport<QrCodeElementCore>.Reject(ConversionMessages.EmptyRefused);
        }

        var losses = new ConversionLosses();
        IReadOnlyList<LinkBlock> links = ContentShaping.ExtractLinks(content);
        string text;
        if (links.Count == 1 && ContentShaping.TextWithoutLinks(content) is var rest && (rest.Length == 0 || rest == links[0].Title))
        {
            text = links[0].Url;
        }
        else
        {
            text = ContentShaping.SingleText(content);
            if (!ContentShaping.IsSingleText(content) && content.SourceText is null)
            {
                losses.Add(ConversionMessages.JoinedIntoOne);
            }
        }

        if (text.Length > MaxConvertedLength)
        {
            return ContentImport<QrCodeElementCore>.Reject($"Too long for a QR code (over {MaxConvertedLength} characters).");
        }

        QrCodeElementCore core = FromLink(text, links.Count == 1 ? context.SourceItemId : null);
        return ContentImport<QrCodeElementCore>.Accept(core, losses, content.Title);
    }
}
