using Maswadda.Application.Voice;

namespace Maswadda.Application.Study;

/// <summary>How an answer was marked.</summary>
public enum AnswerVerdict
{
    Incorrect = 0,
    Partial = 1,
    Correct = 2,

    /// <summary>No model could compare the answer: the user marks it.</summary>
    Unmarked = 3
}

/// <summary>An answer's mark and why.</summary>
/// <param name="Verdict">The AI judge's mark when it ran, else the one for <paramref name="Similarity"/>.</param>
/// <param name="Similarity">How close the answer is to the expected one (Idrak's cosine), or null when nothing compared them.</param>
/// <param name="Explanation">One or two sentences for the user, in the card's language.</param>
/// <param name="JudgeNote">The AI judge's reason, when it ran.</param>
public sealed record AnswerScore(AnswerVerdict Verdict, double? Similarity, string Explanation, string? JudgeNote = null);

/// <summary>The mark for an answer (L4.13), from the similarity Idrak found or the AI judge's word; the same text is always right.</summary>
public static class AnswerScorer
{
    /// <summary>Similarity a correct answer needs.</summary>
    public const double CorrectThreshold = 0.75;

    /// <summary>Similarity a partly correct answer needs.</summary>
    public const double PartialThreshold = 0.5;

    /// <param name="expected">The flashcard's answer.</param>
    /// <param name="given">What the user said or typed; empty means no answer.</param>
    /// <param name="similarity">Idrak's similarity of the two, or null when the search model cannot run.</param>
    /// <param name="language">"ar" or "en": the explanation's language.</param>
    /// <param name="problem">Why there is no similarity.</param>
    public static AnswerScore Score(string expected, string? given, double? similarity, string language, string? problem = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        bool arabic = SpokenLanguage.IsArabic(language);
        if (string.IsNullOrWhiteSpace(given))
        {
            return new AnswerScore(AnswerVerdict.Incorrect, null, arabic ? "لم تصل إجابة." : "No answer was given.");
        }

        if (similarity is not { } close)
        {
            string text = arabic
                ? "لم تُصحَّح إجابتك لأن نموذج البحث لا يعمل. قارنها بالإجابة الصحيحة وصحّحها بنفسك."
                : "Your answer was not marked, because the search model cannot run. Compare it with the correct answer and mark it yourself.";
            return new AnswerScore(AnswerVerdict.Unmarked, null, string.IsNullOrWhiteSpace(problem) ? text : $"{text} ({problem.Trim()})");
        }

        bool same = StudyText.Normalize(expected) == StudyText.Normalize(given);
        AnswerVerdict verdict = same || close >= CorrectThreshold ? AnswerVerdict.Correct
            : close >= PartialThreshold ? AnswerVerdict.Partial
            : AnswerVerdict.Incorrect;
        return new AnswerScore(verdict, close, Explain(verdict, arabic));
    }

    /// <summary>The AI judge's mark takes the place of the one from the similarity.</summary>
    public static AnswerScore WithJudge(AnswerScore score, AnswerVerdict judged, string? reason, string language)
    {
        ArgumentNullException.ThrowIfNull(score);
        return score with
        {
            Verdict = judged,
            Explanation = Explain(judged, SpokenLanguage.IsArabic(language)),
            JudgeNote = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
        };
    }

    /// <summary>The SM-2 quality grade (0–5) of a mark, the same when the user or a model gave it.</summary>
    public static int ToQuality(AnswerVerdict verdict) => verdict switch
    {
        AnswerVerdict.Correct => 4,
        AnswerVerdict.Partial => 3,
        AnswerVerdict.Incorrect => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "An unmarked answer has no grade.")
    };

    private static string Explain(AnswerVerdict verdict, bool arabic) => verdict switch
    {
        AnswerVerdict.Correct => arabic ? "إجابة صحيحة." : "Correct.",
        AnswerVerdict.Partial => arabic ? "إجابة صحيحة جزئيًا." : "Partly correct.",
        _ => arabic ? "ليست الإجابة المطلوبة." : "Not quite."
    };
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
