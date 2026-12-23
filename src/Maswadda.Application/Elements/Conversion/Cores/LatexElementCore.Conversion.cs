using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>Conversion of LaTeX: the formula as a "latex" code block; one formula-like text becomes a formula.</summary>
public sealed partial class LatexElementCore : IConvertibleElementCore<LatexElementCore>
{
    public static LatexElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent() => new([new CodeBlock(Data.Source ?? string.Empty, "latex")]);

    public static ContentImport<LatexElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<LatexElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        if (content.IsEmpty)
        {
            return ContentImport<LatexElementCore>.Reject(ConversionMessages.EmptyRefused);
        }

        if (!ContentShaping.IsSingleText(content) && content.SourceText is null)
        {
            return ContentImport<LatexElementCore>.Reject("Only one formula can become a LaTeX card.");
        }

        (string body, bool? display) = StripDelimiters(ContentShaping.SingleText(content));
        bool isLatexBlock = content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock { Language: "latex" or "tex" or "math" };
        if (!isLatexBlock && !LooksLikeFormula(body))
        {
            return ContentImport<LatexElementCore>.Reject("This doesn't look like a formula.");
        }

        var core = new LatexElementCore(new LatexElementData { Source = body, IsDisplayMode = display ?? true });
        var losses = new ConversionLosses();
        if (core.Validate().FirstOrDefault() is { } problem)
        {
            losses.Add($"Check the formula: {problem.Message}");
        }

        return ContentImport<LatexElementCore>.Accept(core, losses, content.Title);
    }

    /// <summary>A short text (at most three lines, no statement semicolons) with a LaTeX command, ^, _ or =.</summary>
    private static bool LooksLikeFormula(string text) =>
        text.Length > 0 && text.Length <= 600 && ContentText.Lines(text).Count <= 3 && !text.Contains(';') && FormulaSignal().IsMatch(text);

    [GeneratedRegex(@"\\[A-Za-z]+|[\^_=]")]
    private static partial Regex FormulaSignal();
}
