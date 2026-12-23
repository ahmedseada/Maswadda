using System.Globalization;
using Maswadda.Application.Voice;

namespace Maswadda.Application.Study;

/// <summary>How an answer was judged.</summary>
public enum AnswerVerdict
{
    Incorrect = 0,
    Partial = 1,
    Correct = 2
}

/// <summary>An answer's score and why.</summary>
/// <param name="Score">0–1.</param>
/// <param name="Verdict">Correct (≥ <see cref="AnswerScorer.CorrectThreshold"/>), partly correct (≥ <see cref="AnswerScorer.PartialThreshold"/>) or not.</param>
/// <param name="KeywordRecall">Share of the expected answer's key words found in the answer.</param>
/// <param name="Meaning">Calibrated embedding similarity (0–1), or null when no embedding model could run.</param>
/// <param name="Matched">Key words found.</param>
/// <param name="Missed">Key words missing.</param>
/// <param name="Explanation">One or two sentences for the user, in the card's language.</param>
/// <param name="JudgeNote">The AI judge's reason, when it ran.</param>
public sealed record AnswerScore(
    double Score,
    AnswerVerdict Verdict,
    double KeywordRecall,
    double? Meaning,
    IReadOnlyList<string> Matched,
    IReadOnlyList<string> Missed,
    string Explanation,
    string? JudgeNote = null)
{
    public int Percent => (int)Math.Round(Score * 100);
}

/// <summary>
/// Scores a spoken or typed answer against the expected one (L4.13): meaning similarity from the multilingual MiniLM
/// embeddings plus key-word overlap (Arabic- and English-aware normalisation, light stemming, typo tolerance), and an
/// exact match shortcut. Without an embedding model it scores on key words alone.
/// </summary>
public static class AnswerScorer
{
    public const double CorrectThreshold = 0.75;
    public const double PartialThreshold = 0.5;

    /// <summary>Weight of meaning similarity when embeddings ran (the rest is key-word recall).</summary>
    public const double MeaningWeight = 0.55;

    /// <summary>Cosine similarity at or below this counts as unrelated (0); at or above <see cref="CosineHigh"/> as the same meaning (1).</summary>
    public const double CosineLow = 0.35;

    public const double CosineHigh = 0.85;

    /// <summary>Scores <paramref name="given"/> against <paramref name="expected"/>.</summary>
    /// <param name="expected">The flashcard's answer.</param>
    /// <param name="given">What the user said or typed.</param>
    /// <param name="cosineSimilarity">The embeddings' cosine similarity of the two, or null when it could not be computed.</param>
    /// <param name="language">"ar" or "en": the explanation's language.</param>
    public static AnswerScore Score(string expected, string? given, double? cosineSimilarity, string language)
    {
        ArgumentNullException.ThrowIfNull(expected);
        bool arabic = SpokenLanguage.IsArabic(language);
        string normExpected = StudyText.Normalize(expected);
        string normGiven = StudyText.Normalize(given);

        if (normGiven.Length == 0)
        {
            return new AnswerScore(0, AnswerVerdict.Incorrect, 0, null, [], StudyText.Keywords(expected), arabic ? "لم تصل إجابة." : "No answer was given.");
        }

        IReadOnlyList<string> expectedKeys = StudyText.Keywords(expected);
        IReadOnlyList<string> givenKeys = StudyText.Keywords(given);
        var matched = new List<string>();
        var missed = new List<string>();
        foreach (string key in expectedKeys)
        {
            (givenKeys.Any(g => StudyText.FuzzyEquals(key, g)) ? matched : missed).Add(key);
        }

        double recall = expectedKeys.Count == 0
            ? (normExpected == normGiven ? 1.0 : 0.0)
            : matched.Count / (double)expectedKeys.Count;

        double? meaning = cosineSimilarity is { } cos && double.IsFinite(cos) ? CalibrateCosine(cos) : null;
        double score = meaning is { } m ? (MeaningWeight * m) + ((1 - MeaningWeight) * recall) : recall;

        if (normExpected == normGiven || (expectedKeys.Count > 0 && missed.Count == 0))
        {
            // Every key word present (or an exact match) is right, however the meaning model rates the wording.
            score = Math.Max(score, normExpected == normGiven ? 1.0 : 0.85);
        }

        score = Math.Clamp(score, 0, 1);
        AnswerVerdict verdict = Verdict(score);
        return new AnswerScore(score, verdict, recall, meaning, matched, missed, Explain(verdict, matched, missed, meaning, arabic));
    }

    /// <summary>Maps a cosine similarity onto 0–1 between <see cref="CosineLow"/> and <see cref="CosineHigh"/>.</summary>
    public static double CalibrateCosine(double cosine) =>
        Math.Clamp((cosine - CosineLow) / (CosineHigh - CosineLow), 0, 1);

    public static AnswerVerdict Verdict(double score) =>
        score >= CorrectThreshold ? AnswerVerdict.Correct
        : score >= PartialThreshold ? AnswerVerdict.Partial
        : AnswerVerdict.Incorrect;

    /// <summary>The SM-2 quality grade (0–5) of a score.</summary>
    public static int ToQuality(double score) => score switch
    {
        >= 0.95 => 5,
        >= CorrectThreshold => 4,
        >= 0.6 => 3,
        >= 0.4 => 2,
        >= 0.2 => 1,
        _ => 0
    };

    /// <summary>Cosine similarity of two vectors (0 when either is empty or zero).</summary>
    public static double Cosine(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int n = Math.Min(a.Count, b.Count);
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < n; i++)
        {
            dot += a[i] * (double)b[i];
            na += a[i] * (double)a[i];
            nb += b[i] * (double)b[i];
        }

        return na <= 0 || nb <= 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    /// <summary>Blends the AI judge's verdict into a score: the judge moves the score halfway to its own grade.</summary>
    public static AnswerScore WithJudge(AnswerScore score, AnswerVerdict judged, string? reason)
    {
        ArgumentNullException.ThrowIfNull(score);
        double judgeScore = judged switch
        {
            AnswerVerdict.Correct => 1.0,
            AnswerVerdict.Partial => 0.6,
            _ => 0.1
        };
        double blended = Math.Clamp((score.Score + judgeScore) / 2, 0, 1);
        return score with { Score = blended, Verdict = Verdict(blended), JudgeNote = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() };
    }

    private static string Explain(AnswerVerdict verdict, List<string> matched, List<string> missed, double? meaning, bool arabic)
    {
        var parts = new List<string>();
        if (arabic)
        {
            parts.Add(verdict switch
            {
                AnswerVerdict.Correct => "إجابة صحيحة.",
                AnswerVerdict.Partial => "إجابة صحيحة جزئيًا.",
                _ => "ليست الإجابة المطلوبة."
            });
            if (matched.Count > 0)
            {
                parts.Add($"ذكرتَ: {string.Join("، ", matched)}.");
            }

            if (missed.Count > 0)
            {
                parts.Add($"ينقصك: {string.Join("، ", missed)}.");
            }

            if (meaning is { } m)
            {
                parts.Add($"تطابق المعنى {Math.Round(m * 100).ToString(CultureInfo.InvariantCulture)}٪.");
            }
        }
        else
        {
            parts.Add(verdict switch
            {
                AnswerVerdict.Correct => "Correct.",
                AnswerVerdict.Partial => "Partly correct.",
                _ => "Not quite."
            });
            if (matched.Count > 0)
            {
                parts.Add($"You mentioned: {string.Join(", ", matched)}.");
            }

            if (missed.Count > 0)
            {
                parts.Add($"Missing: {string.Join(", ", missed)}.");
            }

            if (meaning is { } m)
            {
                parts.Add($"Meaning match {Math.Round(m * 100).ToString(CultureInfo.InvariantCulture)}%.");
            }
        }

        return string.Join(' ', parts);
    }
}

/// <summary>SM-2 spaced repetition (SuperMemo 2): intervals 1, 6, then × ease; a wrong answer starts the card again.</summary>
public static class SpacedRepetition
{
    public const double InitialEase = 2.5;
    public const double MinimumEase = 1.3;

    /// <summary>A card whose interval reached this many days counts as mastered.</summary>
    public const int MasteredIntervalDays = 21;

    /// <summary>The state after a review graded <paramref name="quality"/> (0–5; 3 and up is a pass).</summary>
    public static FlashcardReviewState Review(FlashcardReviewState state, int quality, DateTimeOffset now, double? score = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        int q = Math.Clamp(quality, 0, 5);
        int repetitions;
        int interval;
        int lapses = state.Lapses;

        if (q >= 3)
        {
            repetitions = state.Repetitions + 1;
            interval = state.Repetitions switch
            {
                0 => 1,
                1 => 6,
                _ => Math.Max(1, (int)Math.Round(state.IntervalDays * state.Ease))
            };
        }
        else
        {
            if (state.Repetitions > 0)
            {
                lapses++;
            }

            repetitions = 0;
            interval = 1;
        }

        double ease = Math.Max(MinimumEase, state.Ease + (0.1 - ((5 - q) * (0.08 + ((5 - q) * 0.02)))));
        return new FlashcardReviewState(ease, interval, repetitions, lapses, now.AddDays(interval), now, score ?? state.LastScore);
    }

    public static bool IsDue(FlashcardReviewState state, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.DueUtc is null || state.DueUtc <= asOf;
    }

    public static bool IsMastered(FlashcardReviewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IntervalDays >= MasteredIntervalDays;
    }

    /// <summary>The end of the local day containing <paramref name="now"/> (cards due before it are "due today").</summary>
    public static DateTimeOffset EndOfLocalDay(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        TimeZoneInfo tz = zone ?? TimeZoneInfo.Local;
        DateTimeOffset local = TimeZoneInfo.ConvertTime(now, tz);
        DateTime midnight = local.Date.AddDays(1);
        return new DateTimeOffset(midnight, tz.GetUtcOffset(midnight)).ToUniversalTime();
    }
}
