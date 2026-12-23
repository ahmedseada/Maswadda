using System.Globalization;
using System.Text;

namespace Maswadda.Application.Giphy;

/// <summary>
/// No-model fallback for the GIF suggestion: finds a mood from a small English/Arabic lexicon (and emoji) and the most
/// frequent meaningful words, then builds two or three short search phrases. Pure and deterministic.
/// </summary>
public static class GiphyKeywordExtractor
{
    public const int MaxPhrases = 3;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // English
        "a", "about", "above", "after", "again", "against", "all", "also", "am", "an", "and", "any", "are", "as", "at",
        "be", "because", "been", "before", "being", "below", "between", "both", "but", "by", "can", "could", "did", "do",
        "does", "doing", "done", "down", "during", "each", "few", "for", "from", "further", "get", "got", "had", "has",
        "have", "having", "he", "her", "here", "hers", "herself", "him", "himself", "his", "how", "i", "if", "in", "into",
        "is", "it", "its", "itself", "just", "let", "like", "make", "me", "more", "most", "my", "myself", "need", "no",
        "nor", "not", "now", "of", "off", "on", "once", "only", "or", "other", "our", "ours", "ourselves", "out", "over",
        "own", "same", "she", "should", "so", "some", "still", "such", "than", "that", "the", "their", "theirs", "them",
        "themselves", "then", "there", "these", "they", "thing", "things", "this", "those", "through", "to", "too",
        "under", "until", "up", "use", "very", "was", "we", "were", "what", "when", "where", "which", "while", "who",
        "whom", "why", "will", "with", "would", "you", "your", "yours", "yourself", "yourselves", "todo", "note", "notes",
        "card", "cards", "new", "one", "two", "three", "day", "days", "today", "tomorrow", "yesterday", "really", "much",
        "many", "lot", "lots", "every", "even", "ever", "yet", "may", "might", "must", "shall", "via", "etc", "ok", "okay",
        // Arabic
        "في", "من", "على", "إلى", "الى", "عن", "مع", "هذا", "هذه", "ذلك", "تلك", "التي", "الذي", "الذين", "هو", "هي",
        "هم", "نحن", "أنا", "انا", "أنت", "انت", "كان", "كانت", "يكون", "تكون", "لم", "لن", "لا", "ما", "ماذا", "متى",
        "أين", "اين", "كيف", "لماذا", "قد", "لقد", "ثم", "أو", "او", "و", "يا", "كل", "بعض", "غير", "بين", "عند", "حتى",
        "إذا", "اذا", "إن", "ان", "أن", "لكن", "بل", "هناك", "هنا", "الآن", "الان", "اليوم", "بعد", "قبل", "جدا", "جداً",
        "فقط", "أيضا", "ايضا", "أي", "اي", "به", "بها", "له", "لها", "فيه", "فيها", "منه", "منها", "عليه", "عليها"
    };

    /// <summary>Mood → the phrase that finds good reaction GIFs for it.</summary>
    private static readonly (string Mood, string Phrase, string[] Cues)[] Moods =
    [
        ("laughing", "laughing", ["😂", "🤣", "lol", "lmao", "haha", "hahaha", "funny", "hilarious", "joke", "ههه", "هههه", "ضحك", "مضحك"]),
        ("celebrating", "celebration", ["🎉", "🥳", "celebrate", "celebration", "party", "launch", "launched", "shipped", "released", "win", "won", "victory", "congrats", "congratulations", "مبروك", "احتفال", "نجاح", "فوز"]),
        ("happy", "happy dance", ["😀", "😄", "😊", "🙂", "happy", "glad", "yay", "awesome", "great", "amazing", "excited", "سعيد", "فرحان", "رائع", "ممتاز"]),
        ("love", "love", ["❤", "❤️", "😍", "🥰", "love", "loving", "heart", "حب", "أحب", "احب"]),
        ("thankful", "thank you", ["🙏", "thanks", "thank", "grateful", "appreciate", "شكرا", "شكراً", "ممنون"]),
        ("sad", "sad", ["😢", "😭", "☹", "🙁", "sad", "cry", "crying", "sorry", "miss", "حزين", "زعلان", "آسف", "اسف"]),
        ("angry", "angry", ["😠", "😡", "🤬", "angry", "mad", "furious", "annoyed", "hate", "rage", "غاضب", "زعلان", "معصب"]),
        ("tired", "tired", ["😴", "🥱", "tired", "exhausted", "sleepy", "sleep", "burnout", "monday", "تعبان", "نعسان", "مرهق"]),
        ("surprised", "mind blown", ["😮", "😲", "🤯", "wow", "whoa", "surprise", "surprised", "shocked", "omg", "unbelievable", "واو", "مفاجأة", "صدمة"]),
        ("confused", "confused", ["🤔", "😕", "confused", "confusing", "why", "huh", "weird", "strange", "محتار", "غريب"]),
        ("stressed", "this is fine", ["😬", "😰", "deadline", "stress", "stressed", "panic", "urgent", "asap", "bug", "bugs", "broken", "crash", "error", "failed", "ضغط", "مستعجل", "خطأ"]),
        ("relieved", "finally", ["😌", "finally", "relief", "relieved", "fixed", "solved", "done", "أخيرا", "اخيرا", "تم", "انحلت"]),
        ("thinking", "thinking", ["idea", "ideas", "plan", "planning", "brainstorm", "think", "thinking", "فكرة", "خطة", "تفكير"]),
        ("coffee", "coffee", ["☕", "coffee", "caffeine", "قهوة"])
    ];

    /// <summary>Builds 2–3 short phrases and a mood from free text, without any model.</summary>
    public static GiphySuggestion Extract(string? text, string? notice = null)
    {
        string source = text ?? string.Empty;
        List<string> tokens = Tokenize(source);
        (string? mood, string? moodPhrase, string[] moodCues) = DetectMood(source, tokens);
        List<string> keywords = RankKeywords(tokens, moodCues);

        var phrases = new List<string>();
        if (moodPhrase is not null)
        {
            phrases.Add(moodPhrase);
        }

        int next = 0;
        if (keywords.Count >= 2)
        {
            phrases.Add($"{keywords[0]} {keywords[1]}");
            next = 2;
        }

        foreach (string keyword in keywords.Skip(next))
        {
            if (phrases.Count >= MaxPhrases)
            {
                break;
            }

            phrases.Add(keyword);
        }

        if (phrases.Count == 0)
        {
            phrases.Add("reaction");
        }

        List<string> clean = GiphySuggestionParser.Sanitize(phrases);
        return new GiphySuggestion(clean, mood, FromModel: false, notice);
    }

    internal static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || rune.Value == '\'')
            {
                current.Append(rune.ToString());
                continue;
            }

            Flush();
            if (IsEmoji(rune))
            {
                tokens.Add(rune.ToString());
            }
        }

        Flush();
        return tokens;

        void Flush()
        {
            if (current.Length == 0)
            {
                return;
            }

            string token = current.ToString().Trim('\'').ToLower(CultureInfo.InvariantCulture);
            current.Clear();
            if (token.Length > 0)
            {
                tokens.Add(StripArabicDefiniteArticle(token));
            }
        }
    }

    private static (string? Mood, string? Phrase, string[] Cues) DetectMood(string raw, List<string> tokens)
    {
        var tokenSet = new HashSet<string>(tokens, StringComparer.OrdinalIgnoreCase);
        string? bestMood = null;
        string? bestPhrase = null;
        string[] bestCues = [];
        int bestScore = 0;
        foreach ((string mood, string phrase, string[] cues) in Moods)
        {
            int score = 0;
            foreach (string cue in cues)
            {
                if (tokenSet.Contains(cue) || (IsEmojiToken(cue) && raw.Contains(cue, StringComparison.Ordinal)))
                {
                    score++;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestMood = mood;
                bestPhrase = phrase;
                bestCues = cues;
            }
        }

        return (bestMood, bestPhrase, bestCues);
    }

    /// <summary>Most frequent meaningful words; the detected mood's own cue words are left to the mood phrase.</summary>
    private static List<string> RankKeywords(List<string> tokens, string[] moodCues)
    {
        var cues = new HashSet<string>(moodCues, StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, (int Count, int First)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (token.Length < 3 || StopWords.Contains(token) || IsEmojiToken(token) || cues.Contains(token))
            {
                continue;
            }

            counts[token] = counts.TryGetValue(token, out var entry) ? (entry.Count + 1, entry.First) : (1, i);
        }

        return counts
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Value.First)
            .Select(kv => kv.Key)
            .Take(4)
            .ToList();
    }

    private static string StripArabicDefiniteArticle(string token) =>
        token.Length > 4 && token.StartsWith("ال", StringComparison.Ordinal) ? token[2..] : token;

    private static bool IsEmojiToken(string token) => token.EnumerateRunes().Any(IsEmoji);

    private static bool IsEmoji(Rune rune) =>
        rune.Value is >= 0x1F300 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF;
}
