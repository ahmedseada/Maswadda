using System.Globalization;
using System.Text;

namespace Maswadda.Application.Study;

/// <summary>
/// Text normalisation for comparing answers in Arabic and English: case, Arabic diacritics and tatweel, alef/ya/ta-marbuta
/// forms, Arabic-Indic digits and punctuation are folded; tokens lose common clitics and plural/verb endings.
/// </summary>
public static class StudyText
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        // English
        "a", "an", "the", "of", "to", "in", "on", "at", "by", "for", "with", "and", "or", "is", "are", "was", "were",
        "be", "been", "it", "its", "this", "that", "these", "those", "as", "from", "into", "than", "then", "so", "do",
        "does", "did", "i", "you", "he", "she", "we", "they", "my", "your", "his", "her", "our", "their", "not", "no",
        "yes", "very", "also", "just", "about", "which", "who", "what", "when", "where", "how", "can", "will", "would",
        "um", "uh", "er",
        // Arabic (normalised forms)
        "في", "من", "علي", "الي", "عن", "و", "او", "ام", "ثم", "هو", "هي", "هم", "انا", "انت", "نحن", "ما", "ماذا",
        "لماذا", "كيف", "متي", "اين", "ان", "هذا", "هذه", "ذلك", "تلك", "التي", "الذي", "الذين", "مع", "قد", "لقد",
        "كان", "كانت", "يكون", "لا", "لم", "لن", "نعم", "كل", "بعض", "اي", "عند", "بين", "حتي", "اذا", "هل", "به", "بها",
        "له", "لها", "فيه", "فيها", "يا"
    };

    /// <summary>Lower case, folded Arabic letter forms, no diacritics, ASCII digits, punctuation as spaces, single spaces.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        foreach (char raw in text.Normalize(NormalizationForm.FormKC))
        {
            char ch = char.ToLowerInvariant(raw);
            switch (ch)
            {
                case >= '\u064B' and <= '\u0652':
                case '\u0670':
                case '\u0640':
                    continue; // harakat, superscript alef, tatweel
                case 'أ' or 'إ' or 'آ' or 'ٱ':
                    ch = 'ا';
                    break;
                case 'ى':
                    ch = 'ي';
                    break;
                case 'ة':
                    ch = 'ه';
                    break;
                case 'ؤ':
                    ch = 'و';
                    break;
                case 'ئ':
                    ch = 'ي';
                    break;
                case >= '\u0660' and <= '\u0669':
                    ch = (char)('0' + (ch - '\u0660'));
                    break;
                case >= '\u06F0' and <= '\u06F9':
                    ch = (char)('0' + (ch - '\u06F0'));
                    break;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                // Latin accents after FormKC are rare; drop stray marks.
            }
            else
            {
                sb.Append(' ');
            }
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Normalised tokens, stopwords removed, each reduced to a stem for matching.</summary>
    public static IReadOnlyList<string> Keywords(string? text) =>
        Normalize(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !Stopwords.Contains(t))
            .Select(Stem)
            .Where(t => t.Length > 0 && !Stopwords.Contains(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>A light stem: Arabic clitics (و, ال, بال, لل …) and English endings (-s, -es, -ing, -ed) removed.</summary>
    public static string Stem(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return string.Empty;
        }

        if (IsArabicToken(token))
        {
            string t = token;
            if (t.Length > 3 && t[0] == 'و')
            {
                t = t[1..]; // the conjunction "and"
            }

            foreach (string prefix in (string[])["بال", "فال", "كال", "لل", "ال"])
            {
                if (t.Length - prefix.Length >= 2 && t.StartsWith(prefix, StringComparison.Ordinal))
                {
                    t = t[prefix.Length..];
                    break;
                }
            }

            foreach (string suffix in (string[])["ات", "ون", "ين", "ها", "هم"])
            {
                if (t.Length - suffix.Length >= 3 && t.EndsWith(suffix, StringComparison.Ordinal))
                {
                    t = t[..^suffix.Length];
                    break;
                }
            }

            return t;
        }

        if (token.All(char.IsDigit))
        {
            return token;
        }

        foreach (string suffix in (string[])["ing", "ies", "ed", "es", "s"])
        {
            if (token.Length - suffix.Length >= 3 && token.EndsWith(suffix, StringComparison.Ordinal))
            {
                return suffix == "ies" ? token[..^3] + "y" : token[..^suffix.Length];
            }
        }

        return token;
    }

    /// <summary>True when two stems are the same word allowing a small typo (1 edit from 4 letters, 2 from 8; numbers exact).</summary>
    public static bool FuzzyEquals(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }

        if (a.All(char.IsDigit) || b.All(char.IsDigit))
        {
            return false;
        }

        int shorter = Math.Min(a.Length, b.Length);
        int allowed = shorter >= 8 ? 2 : shorter >= 4 ? 1 : 0;
        return allowed > 0 && Math.Abs(a.Length - b.Length) <= allowed && Levenshtein(a, b, allowed) <= allowed;
    }

    /// <summary>Edit distance, stopping early once it exceeds <paramref name="max"/>.</summary>
    public static int Levenshtein(string a, string b, int max = int.MaxValue)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            int rowMin = current[0];
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                rowMin = Math.Min(rowMin, current[j]);
            }

            if (rowMin > max)
            {
                return rowMin;
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static bool IsArabicToken(string token) => token.Any(c => c is >= '\u0600' and <= '\u06FF');
}
