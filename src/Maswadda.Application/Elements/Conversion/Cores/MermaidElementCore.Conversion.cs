using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Mermaid: the source as a "mermaid" code block. From other content: diagram source as is, and any
/// outline (bullets, tree, headings) as a mind map — which reads back into the same outline.
/// </summary>
public sealed partial class MermaidElementCore : IConvertibleElementCore<MermaidElementCore>
{
    public static MermaidElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new([new CodeBlock(Data.Source ?? string.Empty, "mermaid")]);

    public static ContentImport<MermaidElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<MermaidElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        string text = ContentShaping.SingleText(content);
        bool singleCode = content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock;
        if (singleCode || content.SourceText is not null)
        {
            var probe = new MermaidElementCore(new MermaidElementData { Source = text });
            if (probe.DetectDiagramType() is { } keyword && KnownDiagramTypes.Contains(keyword, StringComparer.Ordinal))
            {
                return ContentImport<MermaidElementCore>.Accept(probe, suggestedTitle: content.Title);
            }
        }

        var losses = new ConversionLosses();
        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses, OutlineTableMode.RowsAsSubtrees);
        if (items.Count == 0)
        {
            return ContentImport<MermaidElementCore>.Reject("Needs diagram source or a list to draw as a mind map.");
        }

        if (items.Any(i => i.Checked is not null))
        {
            losses.Add(ConversionMessages.CheckboxesDropped);
        }

        string source = MermaidMindmap.FromOutline(items, content.Title, out bool simplified);
        if (simplified)
        {
            losses.Add("Brackets in the text are removed (Mermaid reads them as shapes).");
        }

        return ContentImport<MermaidElementCore>.Accept(new MermaidElementCore(new MermaidElementData { Source = source }), losses, content.Title);
    }
}
