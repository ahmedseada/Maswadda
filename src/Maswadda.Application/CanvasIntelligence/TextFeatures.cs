using System.Globalization;
using System.Text;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>
/// Model-free text features shared by the canvas-intelligence features: word tokens (English and Arabic, stop words
/// removed), word shingles with Jaccard overlap for near-duplicate checks, TF-IDF keywords for group labels, and a
/// hashed bag-of-words vector used as the keyword fallback when no embedding model can run.
/// </summary>
public static class TextFeatures
{
    /// <summary>Dimensions of <see cref="KeywordVector"/>.</summary>
    public const int KeywordVectorDimensions = 1024;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        // English
        "a", "an", "and", "are", "as", "at", "be", "been", "but", "by", "can", "could", "did", "do", "does", "for",
        "from", "had", "has", "have", "he", "her", "his", "how", "i", "if", "in", "into", "is", "it", "its", "just",
        "me", "more", "my", "no", "not", "of", "on", "or", "our", "out", "she", "so", "some", "than", "that", "the",
        "their", "them", "then", "there", "these", "they", "this", "to", "too", "up", "us", "was", "we", "were",
        "what", "when", "where", "which", "who", "why", "will", "with", "would", "you", "your", "also", "about",
        "all", "any", "each", "may", "should", "via", "per", "vs", "etc", "untitled", "new", "note", "card",
        "http", "https", "www", "com",
        // Arabic
        "في", "من", "على", "إلى", "الى", "عن", "مع", "هذا", "هذه", "ذلك", "تلك", "التي", "الذي", "الذين", "ما", "لا",
        "لم", "لن", "أن", "ان", "إن", "كان", "كانت", "يكون", "قد", "كل", "أو", "او", "ثم", "هو", "هي", "هم", "نحن",
        "أنا", "انا", "بين", "عند", "حتى", "إذا", "اذا", "لكن", "بعد", "قبل", "غير", "أي", "اي", "و", "يا"
    };

    /// <summary>Lower-cased word tokens of 2+ letters/digits, stop words removed, Arabic diacritics stripped.</summary>
    public static IReadOnlyList<string> Tokenize(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return tokens;
        }

        var sb = new StringBuilder();
        foreach (char raw in text)
        {
            char ch = char.ToLowerInvariant(raw);
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark || ch == '\u0640')
            {
                continue; // Arabic harakat and tatweel
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                continue;
            }

            Flush(sb, tokens);
        }

        Flush(sb, tokens);
        return tokens;
    }

    /// <summary>Hashed word shingles of <paramref name="size"/> consecutive tokens (single tokens for short texts).</summary>
    public static IReadOnlySet<ulong> Shingles(string? text, int size = 2)
    {
        IReadOnlyList<string> tokens = Tokenize(text);
        var set = new HashSet<ulong>();
        if (tokens.Count == 0)
        {
            return set;
        }

        int width = tokens.Count < size ? 1 : size;
        for (int i = 0; i + width <= tokens.Count; i++)
        {
            ulong hash = 14695981039346656037UL;
            for (int j = 0; j < width; j++)
            {
                hash = Fnv(hash, tokens[i + j]);
                hash = (hash ^ 0x1F) * 1099511628211UL;
            }

            set.Add(hash);
        }

        return set;
    }

    /// <summary>Jaccard overlap |A∩B| / |A∪B| in [0, 1] (0 when both are empty).</summary>
    public static double Jaccard(IReadOnlySet<ulong> a, IReadOnlySet<ulong> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count == 0 && b.Count == 0)
        {
            return 0;
        }

        IReadOnlySet<ulong> small = a.Count <= b.Count ? a : b;
        IReadOnlySet<ulong> large = ReferenceEquals(small, a) ? b : a;
        int intersection = small.Count(large.Contains);
        int union = a.Count + b.Count - intersection;
        return union == 0 ? 0 : (double)intersection / union;
    }

    /// <summary>
    /// Top <paramref name="count"/> TF-IDF keywords of <paramref name="groupTexts"/> against the whole
    /// <paramref name="corpus"/> (words frequent in the group but rare elsewhere).
    /// </summary>
    public static IReadOnlyList<string> TopKeywords(IReadOnlyList<string> groupTexts, IReadOnlyList<string> corpus, int count = 3)
    {
        ArgumentNullException.ThrowIfNull(groupTexts);
        ArgumentNullException.ThrowIfNull(corpus);
        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string doc in corpus)
        {
            foreach (string token in Tokenize(doc).Distinct())
            {
                documentFrequency[token] = documentFrequency.GetValueOrDefault(token) + 1;
            }
        }

        var termFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        var groupDocs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string doc in groupTexts)
        {
            IReadOnlyList<string> tokens = Tokenize(doc);
            foreach (string token in tokens)
            {
                termFrequency[token] = termFrequency.GetValueOrDefault(token) + 1;
            }

            foreach (string token in tokens.Distinct())
            {
                groupDocs[token] = groupDocs.GetValueOrDefault(token) + 1;
            }
        }

        int n = Math.Max(1, corpus.Count);
        return termFrequency
            .Where(kv => kv.Key.Length > 2 && !kv.Key.All(char.IsDigit))
            .Select(kv =>
            {
                double idf = Math.Log((1.0 + n) / (1.0 + documentFrequency.GetValueOrDefault(kv.Key))) + 1.0;
                double spread = (double)groupDocs[kv.Key] / Math.Max(1, groupTexts.Count);
                return (Word: kv.Key, Score: (1.0 + Math.Log(kv.Value)) * idf * (0.5 + spread));
            })
            .OrderByDescending(t => t.Score)
            .ThenBy(t => t.Word, StringComparer.Ordinal)
            .Take(Math.Max(0, count))
            .Select(t => t.Word)
            .ToList();
    }

    /// <summary>
    /// Unit-length hashed bag-of-words vector (sub-linear term frequency) for keyword-mode similarity when no
    /// embedding model can run. Texts sharing words get a positive cosine; unrelated texts score near 0.
    /// </summary>
    public static float[] KeywordVector(string? text)
    {
        var vector = new float[KeywordVectorDimensions];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string token in Tokenize(text))
        {
            counts[token] = counts.GetValueOrDefault(token) + 1;
        }

        foreach ((string token, int count) in counts)
        {
            ulong hash = Fnv(14695981039346656037UL, token);
            int bucket = (int)(hash % KeywordVectorDimensions);
            vector[bucket] += (float)(1.0 + Math.Log(count));
        }

        return SimilarityMath.Normalize(vector);
    }

    private static void Flush(StringBuilder sb, List<string> tokens)
    {
        if (sb.Length >= 2)
        {
            string token = sb.ToString();
            if (!StopWords.Contains(token))
            {
                tokens.Add(token);
            }
        }

        sb.Clear();
    }

    private static ulong Fnv(ulong hash, string text)
    {
        foreach (char ch in text)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
