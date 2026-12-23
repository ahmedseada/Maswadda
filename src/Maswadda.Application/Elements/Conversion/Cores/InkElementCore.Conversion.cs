using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of Ink: a drawing has no text, so it neither converts nor is converted into.</summary>
public sealed partial class InkElementCore : IConvertibleElementCore<InkElementCore>
{
    public const string ConversionBlockReason = "Drawings have no text to convert.";

    public static InkElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new() { Omissions = [ConversionBlockReason] };

    public static ContentImport<InkElementCore> FromContent(ElementContent content, ElementConversionContext context) =>
        ContentImport<InkElementCore>.Reject("Drawings are made with the pen, not from text.");
}
