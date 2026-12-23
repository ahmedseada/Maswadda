using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Voice;

/// <summary>How well an action's label or one of its phrases matches what was said (0 to 1).</summary>
public sealed record VoiceActionMatch(VoiceActionCandidate Action, double Score, string MatchedPhrase);

/// <summary>
/// Exact and fuzzy matching of a spoken command against action labels and their phrases. Polite filler ("please",
/// "can you", "من فضلك") is ignored, words are compared after Arabic folding with small spelling slips tolerated
/// (Whisper's "exports" for "export"), and every word of the action must be present for a top score.
/// </summary>
public static class VoiceActionMatcher
{
    /// <summary>At or above this an action runs straight away.</summary>
    public const double RunThreshold = 0.86;

    /// <summary>At or above this (and below <see cref="RunThreshold"/>) the app asks "Did you mean …?".</summary>
    public const double SuggestThreshold = 0.6;

    private const double WordMatchThreshold = 0.75;

    private static readonly string[] FillerPhrases = ["من فضلك", "لو سمحت", "can you", "could you", "would you", "i want to", "i'd like to", "go ahead and"];

    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
    {
        "please", "kindly", "hey", "just", "now", "the", "a", "an", "me", "for", "us", "maswadda",
        "رجاء", "الرجاء", "ممكن", "يا", "مسوده", "عايز", "اريد", "ابغي"
    };

    // Verbs said in place of the one in the label.
    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.Ordinal)
    {
        ["create"] = "new",
        ["make"] = "new",
        ["add"] = "new",
        ["insert"] = "new",
        ["launch"] = "open",
        ["show"] = "open",
        ["display"] = "open"
    };

    /// <summary>The words that matter in <paramref name="text"/>: normalized, filler removed, synonyms mapped.</summary>
    public static string[] Keywords(string? text)
    {
        string normalized = $" {VoiceTextNormalizer.Normalize(text)} ";
        foreach (string filler in FillerPhrases)
        {
            normalized = normalized.Replace($" {filler} ", " ", StringComparison.Ordinal);
        }

        return VoiceTextNormalizer.Words(normalized)
            .Where(w => !FillerWords.Contains(w))
            .Select(w => Synonyms.GetValueOrDefault(w, w))
            .ToArray();
    }

    /// <summary>The actions ranked by score, best first (only those above zero).</summary>
    public static IReadOnlyList<VoiceActionMatch> Rank(string utterance, IEnumerable<VoiceActionCandidate> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        string[] spoken = Keywords(utterance);
        if (spoken.Length == 0)
        {
            return [];
        }

        var matches = new List<VoiceActionMatch>();
        foreach (VoiceActionCandidate action in actions)
        {
            VoiceActionMatch? best = null;
            foreach (string phrase in action.Phrases.Prepend(action.Label))
            {
                double score = Score(spoken, Keywords(phrase));
                if (best is null || score > best.Score)
                {
                    best = new VoiceActionMatch(action, score, phrase);
                }
            }

            if (best is { Score: > 0 })
            {
                matches.Add(best);
            }
        }

        return matches.OrderByDescending(m => m.Score).ToList();
    }

    /// <summary>
    /// Scores <paramref name="spoken"/> words against an action phrase's words: 1 when they are the same; otherwise mostly
    /// how many of the phrase's words were said (recall), a little how many said words belong to it (precision).
    /// </summary>
    public static double Score(IReadOnlyList<string> spoken, IReadOnlyList<string> phrase)
    {
        if (spoken.Count == 0 || phrase.Count == 0)
        {
            return 0;
        }

        if (spoken.SequenceEqual(phrase, StringComparer.Ordinal))
        {
            return 1;
        }

        bool[] used = new bool[spoken.Count];
        double recall = 0;
        int matched = 0;
        foreach (string word in phrase)
        {
            double best = 0;
            int bestIndex = -1;
            for (int i = 0; i < spoken.Count; i++)
            {
                if (used[i])
                {
                    continue;
                }

                double similarity = WordSimilarity(word, spoken[i]);
                if (similarity > best)
                {
                    best = similarity;
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0 && best >= WordMatchThreshold)
            {
                used[bestIndex] = true;
                recall += best;
                matched++;
            }
        }

        if (matched == 0)
        {
            return 0;
        }

        double score = (0.8 * (recall / phrase.Count)) + (0.2 * ((double)matched / spoken.Count));
        return Math.Round(Math.Min(score, 0.99), 4); // only an exact match scores 1
    }

    /// <summary>1 for the same word, less for small differences; short words must match exactly.</summary>
    public static double WordSimilarity(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return 1;
        }

        int shorter = Math.Min(a.Length, b.Length);
        if (shorter <= 3)
        {
            return 0;
        }

        if (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
        {
            return 0.9; // "export" / "exporting", "ملاحظه" / "ملاحظات"
        }

        int distance = Levenshtein(a, b);
        return Math.Max(0, 1 - ((double)distance / Math.Max(a.Length, b.Length)));
    }

    private static int Levenshtein(string a, string b)
    {
        int[] previous = new int[b.Length + 1];
        int[] current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
