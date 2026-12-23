using System.Security.Cryptography;
using System.Text;

namespace Maswadda.Application.Study;

/// <summary>Where a flashcard's question and answer came from.</summary>
public enum FlashcardOrigin
{
    /// <summary>"Q: … / A: …" lines (or "س: … / ج: …"), or "question? answer" on one line.</summary>
    QuestionAnswer = 0,

    /// <summary>"term — definition", "term: definition", "term = definition".</summary>
    TermDefinition = 1,

    /// <summary>A table row: first column → another column.</summary>
    TableRow = 2,

    /// <summary>A tree outline node → its children.</summary>
    Outline = 3,

    /// <summary>Written by the tiny chat model from a card without Q/A structure.</summary>
    Generated = 4
}

/// <summary>A question and its answer, taken from (or generated for) one card.</summary>
/// <param name="Key">Stable identity: the card plus the normalised question.</param>
/// <param name="BoardId">The pad of the source card.</param>
/// <param name="ItemId">The source card.</param>
/// <param name="Question">The prompt shown and read aloud.</param>
/// <param name="Answer">The expected answer.</param>
/// <param name="Language">"ar" or "en": the voice that reads the question.</param>
/// <param name="Origin">How it was made.</param>
/// <param name="SourceTitle">The source card's title, shown under the question.</param>
public sealed record Flashcard(
    string Key,
    Guid BoardId,
    Guid ItemId,
    string Question,
    string Answer,
    string Language,
    FlashcardOrigin Origin,
    string? SourceTitle = null)
{
    /// <summary>The key of a question on a card: the card id plus a hash of the normalised question.</summary>
    public static string MakeKey(Guid itemId, string question)
    {
        string normalized = StudyText.Normalize(question);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"{itemId:N}:{Convert.ToHexString(hash, 0, 8).ToLowerInvariant()}";
    }
}

/// <summary>A card's spaced-repetition state (SM-2).</summary>
/// <param name="Ease">Ease factor (≥ 1.3; 2.5 for a new card).</param>
/// <param name="IntervalDays">Days until the next review after the last one.</param>
/// <param name="Repetitions">Correct answers in a row.</param>
/// <param name="Lapses">Times it was forgotten after being learnt.</param>
/// <param name="DueUtc">When it is due; null for a new card (due now).</param>
/// <param name="LastReviewedUtc">The last review.</param>
/// <param name="LastScore">The last answer's score (0–1).</param>
public sealed record FlashcardReviewState(
    double Ease = SpacedRepetition.InitialEase,
    int IntervalDays = 0,
    int Repetitions = 0,
    int Lapses = 0,
    DateTimeOffset? DueUtc = null,
    DateTimeOffset? LastReviewedUtc = null,
    double? LastScore = null)
{
    public static FlashcardReviewState New { get; } = new();

    public bool IsNew => LastReviewedUtc is null;
}

/// <summary>A flashcard with its review state, as a quiz session uses it.</summary>
public sealed record StudyFlashcard(Flashcard Card, FlashcardReviewState State);

/// <summary>The deck at a glance: the quiz panel's summary chips.</summary>
public sealed record DeckSummary(int Total, int DueToday, int Mastered, int New)
{
    public static DeckSummary Empty { get; } = new(0, 0, 0, 0);

    public static DeckSummary From(IEnumerable<FlashcardReviewState> states, DateTimeOffset endOfToday)
    {
        ArgumentNullException.ThrowIfNull(states);
        int total = 0, due = 0, mastered = 0, fresh = 0;
        foreach (FlashcardReviewState s in states)
        {
            total++;
            if (SpacedRepetition.IsDue(s, endOfToday))
            {
                due++;
            }

            if (SpacedRepetition.IsMastered(s))
            {
                mastered++;
            }

            if (s.IsNew)
            {
                fresh++;
            }
        }

        return new DeckSummary(total, due, mastered, fresh);
    }
}

/// <summary>Which cards a quiz covers.</summary>
public enum StudyScopeKind
{
    /// <summary>Every flashcard of one pad.</summary>
    Pad = 0,

    /// <summary>The selected cards (or one card from the popup).</summary>
    Cards = 1,

    /// <summary>Cards due today across every pad.</summary>
    DueAcrossPads = 2
}

/// <summary>A quiz's scope.</summary>
public sealed record StudyScope(StudyScopeKind Kind, Guid? BoardId = null, IReadOnlyList<Guid>? ItemIds = null)
{
    public static StudyScope Pad(Guid boardId) => new(StudyScopeKind.Pad, boardId);

    public static StudyScope Cards(Guid boardId, IReadOnlyList<Guid> itemIds) => new(StudyScopeKind.Cards, boardId, itemIds);

    public static StudyScope DueEverywhere { get; } = new(StudyScopeKind.DueAcrossPads);
}
