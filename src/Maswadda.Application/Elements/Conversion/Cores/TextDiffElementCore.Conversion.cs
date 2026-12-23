using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of TextDiff: two headed sections (left label + text, right label + text). Content with exactly two
/// sections or two blocks — e.g. two cards combined — becomes a comparison.
/// </summary>
public sealed partial class TextDiffElementCore : IConvertibleElementCore<TextDiffElementCore>
{
    public static TextDiffElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new(
    [
        new HeadingBlock(LeftLabel, 2),
        new CodeBlock(ContentText.Normalize(Left), CodeLanguageDetector.PlainText),
        new HeadingBlock(RightLabel, 2),
        new CodeBlock(ContentText.Normalize(Right), CodeLanguageDetector.PlainText)
    ]);

    public static ContentImport<TextDiffElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<TextDiffElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var sections = new List<(string? Label, List<ContentBlock> Blocks)>();
        foreach (ContentBlock block in content.Blocks)
        {
            if (block is HeadingBlock heading)
            {
                sections.Add((heading.Text, []));
            }
            else if (sections.Count == 0)
            {
                sections.Add((null, [block]));
            }
            else
            {
                sections[^1].Blocks.Add(block);
            }
        }

        // Without headings, two blocks are the two sides.
        if (sections.Count == 1 && sections[0].Label is null && sections[0].Blocks.Count == 2)
        {
            sections = [(null, [sections[0].Blocks[0]]), (null, [sections[0].Blocks[1]])];
        }

        if (sections.Count != 2)
        {
            return ContentImport<TextDiffElementCore>.Reject("Needs exactly two texts to compare: select two cards and use Combine.");
        }

        string left = SectionText(sections[0].Blocks);
        string right = SectionText(sections[1].Blocks);
        TextDiffElementCore core = FromTexts(sections[0].Label ?? DefaultLeftLabel, left, sections[1].Label ?? DefaultRightLabel, right);
        return ContentImport<TextDiffElementCore>.Accept(core, suggestedTitle: content.Title);
    }

    private static string SectionText(List<ContentBlock> blocks) =>
        blocks.Count == 1 && blocks[0] is CodeBlock or ParagraphBlock
            ? string.Join('\n', blocks[0].PlainLines())
            : ContentTextWriter.Write(new ElementContent(blocks));
}
