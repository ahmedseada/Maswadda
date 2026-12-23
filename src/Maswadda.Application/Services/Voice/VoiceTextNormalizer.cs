using System.Text;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// Folds a short spoken phrase for comparison: lower case, Arabic diacritics and tatweel removed, alef/hamza forms,
/// taa marbuta and alef maqsura unified, punctuation turned into spaces. Pure, so voice commands and confirmations work
/// the same with or without the Idrak text tools.
/// </summary>
public static class VoiceTextNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        bool lastWasSpace = true;
        foreach (char raw in text.Normalize(NormalizationForm.FormKC))
        {
            char c = char.ToLowerInvariant(raw);
            if (c is (>= '\u064B' and <= '\u065F') or '\u0670' or '\u0640')
            {
                continue; // harakat, superscript alef, tatweel
            }

            c = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                'ؤ' => 'و',
                'ئ' => 'ي',
                '’' => '\'',
                _ => c
            };

            if (char.IsLetterOrDigit(c) || c == '\'')
            {
                sb.Append(c);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>The normalized words; the Arabic article "ال" is dropped from longer words so "الملاحظه" meets "ملاحظه".</summary>
    public static string[] Words(string? text) =>
        Normalize(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length > 4 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : w)
            .ToArray();
}
