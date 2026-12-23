using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of DataViewer: the document as a json/yaml code block (list-like targets expand it into its key/value
/// tree). From other content: JSON/YAML text as is, tables as an array of row objects, outlines as nested JSON.
/// </summary>
public sealed partial class DataViewerElementCore : IConvertibleElementCore<DataViewerElementCore>
{
    public static DataViewerElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() =>
        new([new CodeBlock(Data.Source ?? string.Empty, Data.Format == DataFormat.Yaml ? "yaml" : "json")]);

    public static ContentImport<DataViewerElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<DataViewerElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var losses = new ConversionLosses();

        // JSON or YAML text (a code block, a note holding a document) keeps its exact source.
        if (content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock code && ContentShaping.TryParseData(code, out _))
        {
            DataFormat format = CodeLanguageDetector.Normalize(code.Language) == "yaml" ? DataFormat.Yaml : DataFormat.Json;
            return Accept(code.Text, format);
        }

        // Broken JSON/YAML, and other code (C#, Mermaid, LaTeX…), is not data.
        if (content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock { Language: { } language } && !CodeLanguageDetector.IsPlain(language))
        {
            return ContentImport<DataViewerElementCore>.Reject(CodeLanguageDetector.Normalize(language) is "json" or "yaml"
                ? $"The {language.ToUpperInvariant()} can't be read: fix its errors first."
                : "Only JSON, YAML or structured text can become a data viewer.");
        }

        if (content.SourceText is { } source && DataDocumentParser.DetectFormat(source) is var detected &&
            DataDocumentParser.Parse(source, detected) is { IsValid: true, Root.IsContainer: true })
        {
            return Accept(source.Trim(), detected);
        }

        if (ContentShaping.TryGetTable(content, out _, out _, out bool other))
        {
            if (other)
            {
                losses.Add(ConversionMessages.TextOutsideTableDropped);
            }

            TableElementCore table = TableElementCore.FromContent(content, context).Core!;
            return Accept(table.ToJsonArray(), DataFormat.Json);
        }

        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses);
        if (items.Count == 0)
        {
            return ContentImport<DataViewerElementCore>.Reject(content.IsEmpty ? ConversionMessages.EmptyRefused : ConversionMessages.NoTextRefused);
        }

        if (items.Any(i => i.Checked is not null))
        {
            losses.Add(ConversionMessages.CheckboxesDropped);
        }

        (string json, bool coerced) = OutlineData.ToJson(items);
        if (coerced)
        {
            losses.Add("Rows mixed with \"key: value\" rows become keys with empty values.");
        }

        return Accept(json, DataFormat.Json);

        ContentImport<DataViewerElementCore> Accept(string text, DataFormat format) =>
            ContentImport<DataViewerElementCore>.Accept(
                new DataViewerElementCore(new DataViewerElementData { Source = text, Format = format }),
                losses,
                content.Title);
    }
}
