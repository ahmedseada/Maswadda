using System.Text.RegularExpressions;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// Tidies a Whisper phrase for insertion: drops sound annotations ("[BLANK_AUDIO]", "(music)", "♪") and the stock
/// phrases tiny Whisper models invent over silence or noise ("Thank you.", "ترجمة نانسي قنقر"), and collapses spaces.
/// </summary>
public static partial class TranscriptCleanup
{
    // Whole-phrase hallucinations of small Whisper models on silence/noise (compared after VoiceTextNormalizer.Normalize).
    private static readonly HashSet<string> Hallucinations = new(StringComparer.Ordinal)
    {
        "you",
        "thank you",
        "thank you very much",
        "thanks for watching",
        "thank you for watching",
        "please subscribe",
        "subscribe",
        "شكرا لكم",
        "شكرا للمشاهده",
        "شكرا على المشاهده",
        "اشتركوا في القناه",
        "اشترك في القناه",
        "ترجمه نانسي قنقر",
        "نانسي قنقر",
        "موسيقى",
        "music"
    };

    /// <summary>The phrase ready to insert, or an empty string when nothing real was said.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string cleaned = BracketedAnnotation().Replace(text, " ");
        cleaned = cleaned.Replace('♪', ' ').Replace('♫', ' ');
        if (WholeParenthetical().IsMatch(cleaned))
        {
            cleaned = string.Empty;
        }

        cleaned = Spaces().Replace(cleaned, " ").Trim();
        if (cleaned.Length == 0 || IsOnlyPunctuation(cleaned))
        {
            return string.Empty;
        }

        return Hallucinations.Contains(VoiceTextNormalizer.Normalize(cleaned)) ? string.Empty : cleaned;
    }

    private static bool IsOnlyPunctuation(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\*[^*]*\*")]
    private static partial Regex BracketedAnnotation();

    [GeneratedRegex(@"^\s*\([^)]*\)\s*$")]
    private static partial Regex WholeParenthetical();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
