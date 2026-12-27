using System.Text.RegularExpressions;
using Maswadda.Application.Proposals;

namespace Maswadda.Application.Slides;

/// <summary>What is on some cards, to check by plain rules that a line of a slide comes from them.</summary>
public sealed partial class CardFacts(string text)
{
    private readonly NoteWords _words = new(text);
    private readonly HashSet<string> _numbers = [.. NumbersOf(text)];

    /// <summary>Whether the line shares a word with the cards, and has no number that is not on them.</summary>
    /// <param name="isTranslated">The line is in another language than the cards, so only its numbers can be compared.</param>
    public bool Has(string line, bool isTranslated) => (isTranslated || SharesAWord(line)) && NumbersOf(line).All(_numbers.Contains);

    public bool SharesAWord(string line) => _words.HasAWordOf(line);

    // "1,500", "1500" and "١٥٠٠" are the same number.
    private static IEnumerable<string> NumbersOf(string text) =>
        Number().Matches(text).Select(m => string.Concat(m.Value.Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c is '.' or '٫' ? '.' : ' ')).Replace(" ", string.Empty, StringComparison.Ordinal));

    [GeneratedRegex(@"\d+(?:[,٬]\d{3})*(?:[.٫]\d+)?")]
    private static partial Regex Number();
}
