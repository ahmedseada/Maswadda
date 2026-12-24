using Maswadda.Application.Study;

namespace Maswadda.Application.Proposals;

/// <summary>
/// Whether a name, a number or a date the model gave is really in the text it read. Capitals, punctuation, Arabic letter
/// forms and digits do not matter; whole words do.
/// </summary>
public sealed class NoteWords(string? text)
{
    // Written onto the next word: "وسارة", "لعمر", "بالخميس".
    private const string ArabicPrefixes = "وفبكل";

    // Words that say nothing about what a sentence is about.
    private static readonly HashSet<string> Fillers =
        ["the", "and", "for", "with", "from", "this", "that", "all", "any", "our", "your", "his", "her", "its", "will", "must", "should", "need", "علي", "الي", "مع", "هذا", "هذه", "التي", "الذي", "يجب"];

    private readonly string _text = $" {StudyText.Normalize(text)} ";
    private readonly string _digits = Digits(text);

    public bool Has(string? phrase)
    {
        string wanted = StudyText.Normalize(phrase);
        if (wanted.Length == 0)
        {
            return false;
        }

        bool arabic = wanted[0] is >= '\u0600' and <= '\u06FF';
        for (int at = _text.IndexOf(wanted, StringComparison.Ordinal); at >= 0; at = _text.IndexOf(wanted, at + 1, StringComparison.Ordinal))
        {
            int start = at;
            while (arabic && at - start < 2 && ArabicPrefixes.Contains(_text[start - 1], StringComparison.Ordinal))
            {
                start--;
            }

            if (_text[start - 1] == ' ' && _text[at + wanted.Length] == ' ')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether at least one real word of <paramref name="phrase"/> (three letters or more, no filler) is there.</summary>
    public bool HasAWordOf(string? phrase) =>
        StudyText.Normalize(phrase).Split(' ')
            .Select(w => w.Length > 4 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : w)
            .Any(w => w.Length >= 3 && !Fillers.Contains(w) && (Has(w) || Has("ال" + w) || Has("لل" + w)));

    /// <summary>The same for a phone number, however its digits are grouped.</summary>
    public bool HasNumber(string? number)
    {
        string digits = Digits(number);
        return digits.Length >= 5 && _digits.Contains(digits, StringComparison.Ordinal);
    }

    // Digits with what separates numbers from other text, so two numbers never run together.
    private static string Digits(string? text)
    {
        IEnumerable<char> kept = (text ?? string.Empty).Where(c => char.IsAsciiLetterOrDigit(c) || char.IsLetterOrDigit(c) || c is '\n' or ',' or ';');
        return string.Concat(kept.Select(c => char.IsDigit(c) ? ((int)char.GetNumericValue(c)).ToString(System.Globalization.CultureInfo.InvariantCulture) : " ")).Trim();
    }
}
