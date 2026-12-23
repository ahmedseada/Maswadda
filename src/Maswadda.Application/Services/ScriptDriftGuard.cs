using System.Text;

namespace Maswadda.Application.Services;

/// <summary>Aggregated Unicode writing-system letter counts for a piece of text (L1.04).</summary>
public sealed record ScriptAnalysis(
    int TotalLetters,
    string? DominantScript,
    IReadOnlyDictionary<string, int> CountsByScript);

/// <summary>Result of checking an AI reply for unexpected writing-system / script drift (L1.04).</summary>
public sealed record ScriptDriftReport(
    bool HasUnexpectedDrift,
    string? UnexpectedScript,
    string? DominantReplyScript,
    string? ExpectedScript,
    string? WarningMessage);

/// <summary>
/// Pure-.NET writing-system and script drift guard inspired by Idrak's <c>ReplyScripts</c> (L1.04).
/// Counts Unicode letter ranges in prose (ignoring fenced code blocks and inline code) to detect
/// unexpected script shifts (e.g., stray CJK/Cyrillic characters in Arabic/English outputs).
/// </summary>
public static class ScriptDriftGuard
{
    private const int MinLettersForVerdict = 16;

    private static readonly string[] ScriptNames =
    [
        "Latin", "Greek", "Cyrillic", "Armenian", "Hebrew", "Arabic", "Syriac", "Thaana",
        "Devanagari", "Bengali", "Gurmukhi", "Gujarati", "Oriya", "Tamil", "Telugu", "Kannada",
        "Malayalam", "Sinhala", "Thai", "Lao", "Tibetan", "Myanmar", "Georgian", "Hangul",
        "Ethiopic", "Khmer", "Hiragana", "Katakana", "Bopomofo", "Han"
    ];

    private static readonly int[] Starts =
    [
        0x0041, 0x00C0, 0x0370, 0x0400, 0x0530, 0x0590, 0x0600, 0x0700, 0x0750, 0x0780, 0x08A0, 0x0900,
        0x0980, 0x0A00, 0x0A80, 0x0B00, 0x0B80, 0x0C00, 0x0C80, 0x0D00, 0x0D80, 0x0E00, 0x0E80, 0x0F00,
        0x1000, 0x10A0, 0x1100, 0x1200, 0x1780, 0x1E00, 0x1F00, 0x2C60, 0x3040, 0x30A0, 0x3100, 0x3130,
        0x31F0, 0x3400, 0x4E00, 0xA720, 0xAC00, 0xF900, 0xFB50, 0xFE70, 0xFF21, 0xFF41, 0xFF66, 0x20000
    ];

    private static readonly int[] Ends =
    [
        0x007A, 0x024F, 0x03FF, 0x052F, 0x058F, 0x05FF, 0x06FF, 0x074F, 0x077F, 0x07BF, 0x08FF, 0x097F,
        0x09FF, 0x0A7F, 0x0AFF, 0x0B7F, 0x0BFF, 0x0C7F, 0x0CFF, 0x0D7F, 0x0DFF, 0x0E7F, 0x0EFF, 0x0FFF,
        0x109F, 0x10FF, 0x11FF, 0x139F, 0x17FF, 0x1EFF, 0x1FFF, 0x2C7F, 0x309F, 0x30FF, 0x312F, 0x318F,
        0x31FF, 0x4DBF, 0x9FFF, 0xA7FF, 0xD7AF, 0xFAFF, 0xFDFF, 0xFEFF, 0xFF3A, 0xFF5A, 0xFF9F, 0x2FA1F
    ];

    private static readonly byte[] ScriptIds =
    [
        0, 0, 1, 2, 3, 4, 5, 6, 5, 7, 5, 8,
        9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
        21, 22, 23, 24, 25, 0, 1, 0, 26, 27, 28, 23,
        27, 29, 29, 0, 23, 29, 5, 5, 0, 0, 27, 29
    ];

    /// <summary>Analyzes Unicode script distribution across <paramref name="text"/>.</summary>
    public static ScriptAnalysis Analyze(string? text, bool ignoreCodeBlocks = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ScriptAnalysis(0, null, new Dictionary<string, int>(StringComparer.Ordinal));
        }

        Span<int> counts = stackalloc int[ScriptNames.Length];
        int total = 0;

        if (ignoreCodeBlocks)
        {
            foreach ((int start, int length) in GetProseRanges(text))
            {
                total += CountLetters(text.AsSpan(start, length), counts);
            }
        }
        else
        {
            total = CountLetters(text.AsSpan(), counts);
        }

        var dict = new Dictionary<string, int>(StringComparer.Ordinal);
        string? dominant = null;
        int best = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] > 0)
            {
                dict[ScriptNames[i]] = counts[i];
                if (counts[i] > best)
                {
                    best = counts[i];
                    dominant = ScriptNames[i];
                }
            }
        }

        return new ScriptAnalysis(total, dominant, dict);
    }

    /// <summary>Returns <c>true</c> when <paramref name="text"/> is primarily Arabic script.</summary>
    public static bool IsPrimarilyArabic(string? text)
    {
        ScriptAnalysis analysis = Analyze(text, ignoreCodeBlocks: false);
        if (analysis.TotalLetters == 0)
        {
            return false;
        }

        analysis.CountsByScript.TryGetValue("Arabic", out int arabicCount);
        return string.Equals(analysis.DominantScript, "Arabic", StringComparison.Ordinal)
            || arabicCount * 2 >= analysis.TotalLetters;
    }

    /// <summary>
    /// Checks whether <paramref name="reply"/> drifted into an unexpected script relative to
    /// <paramref name="referenceText"/> or an explicit <paramref name="expectedScript"/> (e.g. "Arabic" or "Latin").
    /// </summary>
    public static ScriptDriftReport CheckDrift(
        string? reply,
        string? referenceText = null,
        string? expectedScript = null,
        bool allowCodeBlocks = true)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return new ScriptDriftReport(false, null, null, expectedScript, null);
        }

        ScriptAnalysis replyAnalysis = Analyze(reply, allowCodeBlocks);
        if (replyAnalysis.TotalLetters < MinLettersForVerdict)
        {
            // Even for short replies, flag obvious stray Han/Hiragana/Katakana if reference has none.
            return CheckStrayCjkArtifacts(replyAnalysis, referenceText, expectedScript);
        }

        ScriptAnalysis? refAnalysis = string.IsNullOrWhiteSpace(referenceText)
            ? null
            : Analyze(referenceText, allowCodeBlocks);

        string? resolvedExpected = expectedScript ?? refAnalysis?.DominantScript;

        // 1. Majority foreign script drift (matching ReplyScripts.Foreign logic)
        if (!string.IsNullOrWhiteSpace(replyAnalysis.DominantScript)
            && replyAnalysis.CountsByScript.TryGetValue(replyAnalysis.DominantScript, out int topCount)
            && topCount * 2 > replyAnalysis.TotalLetters)
        {
            bool allowedByExpected = string.Equals(replyAnalysis.DominantScript, resolvedExpected, StringComparison.OrdinalIgnoreCase);
            bool allowedByReference = refAnalysis is not null
                && refAnalysis.CountsByScript.TryGetValue(replyAnalysis.DominantScript, out int refCount)
                && refCount > 0;

            if (!allowedByExpected && !allowedByReference && (refAnalysis?.TotalLetters > 0 || !string.IsNullOrWhiteSpace(expectedScript)))
            {
                return new ScriptDriftReport(
                    true,
                    replyAnalysis.DominantScript,
                    replyAnalysis.DominantScript,
                    resolvedExpected,
                    $"Unexpected script drift: reply shifted to {replyAnalysis.DominantScript} instead of {resolvedExpected ?? "expected script"}.");
            }
        }

        // 2. Stray CJK / Hangul / Cyrillic characters injected into Arabic or English prose
        return CheckStrayCjkArtifacts(replyAnalysis, referenceText, resolvedExpected);
    }

    /// <summary>Strips isolated stray CJK characters when unexpected in Arabic/Latin prose.</summary>
    public static string StripUnexpectedScriptRuns(string text, ScriptDriftReport report)
    {
        if (string.IsNullOrEmpty(text) || !report.HasUnexpectedDrift || string.IsNullOrWhiteSpace(report.UnexpectedScript))
        {
            return text;
        }

        if (report.UnexpectedScript is not ("Han" or "Hiragana" or "Katakana" or "Hangul" or "Bopomofo"))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            int idx = ScriptOf(rune.Value);
            if (idx >= 0 && ScriptNames[idx] is "Han" or "Hiragana" or "Katakana" or "Hangul" or "Bopomofo")
            {
                continue;
            }

            sb.Append(rune.ToString());
        }

        return sb.ToString().Trim();
    }

    private static ScriptDriftReport CheckStrayCjkArtifacts(
        ScriptAnalysis replyAnalysis,
        string? referenceText,
        string? expectedScript)
    {
        ScriptAnalysis? refAnalysis = string.IsNullOrWhiteSpace(referenceText)
            ? null
            : Analyze(referenceText, ignoreCodeBlocks: true);

        foreach (string cjk in new[] { "Han", "Hiragana", "Katakana", "Hangul" })
        {
            if (replyAnalysis.CountsByScript.TryGetValue(cjk, out int count) && count >= 2)
            {
                int refCount = refAnalysis is not null && refAnalysis.CountsByScript.TryGetValue(cjk, out int rc) ? rc : 0;
                if (refCount == 0 && !string.Equals(expectedScript, cjk, StringComparison.OrdinalIgnoreCase))
                {
                    return new ScriptDriftReport(
                        true,
                        cjk,
                        replyAnalysis.DominantScript,
                        expectedScript,
                        $"Detected unexpected {cjk} script characters ({count}) in reply.");
                }
            }
        }

        return new ScriptDriftReport(false, null, replyAnalysis.DominantScript, expectedScript, null);
    }

    private static int CountLetters(ReadOnlySpan<char> span, Span<int> counts)
    {
        int total = 0;
        foreach (Rune rune in span.EnumerateRunes())
        {
            if (rune.Value < 0x41 || !Rune.IsLetter(rune))
            {
                continue;
            }

            int script = ScriptOf(rune.Value);
            if (script >= 0)
            {
                counts[script]++;
                total++;
            }
        }

        return total;
    }

    private static int ScriptOf(int code)
    {
        int lo = 0;
        int hi = Starts.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (code < Starts[mid])
            {
                hi = mid - 1;
            }
            else if (code > Ends[mid])
            {
                lo = mid + 1;
            }
            else
            {
                return ScriptIds[mid];
            }
        }

        return -1;
    }

    private static List<(int Start, int Length)> GetProseRanges(string text)
    {
        var ranges = new List<(int Start, int Length)>();
        int start = 0;
        for (int i = 0; i < text.Length;)
        {
            int skip = -1;
            if (string.CompareOrdinal(text, i, "```", 0, 3) == 0)
            {
                int close = text.IndexOf("```", i + 3, StringComparison.Ordinal);
                skip = close < 0 ? text.Length : close + 3;
            }
            else if (text[i] == '`')
            {
                int close = text.IndexOf('`', i + 1);
                if (close >= 0)
                {
                    skip = close + 1;
                }
            }

            if (skip >= 0)
            {
                if (i > start)
                {
                    ranges.Add((start, i - start));
                }

                i = skip;
                start = i;
            }
            else
            {
                i++;
            }
        }

        if (text.Length > start)
        {
            ranges.Add((start, text.Length - start));
        }

        return ranges;
    }
}
