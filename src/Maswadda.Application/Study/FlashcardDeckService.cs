using System.Text.RegularExpressions;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Study;

/// <summary>What "Make flashcards" did.</summary>
/// <param name="Total">Flashcards now in the deck for those cards.</param>
/// <param name="Added">New flashcards.</param>
/// <param name="Generated">Of those, written by the AI.</param>
/// <param name="CardsWithoutStructure">Cards with no Q/A structure (and no AI questions).</param>
/// <param name="Notes">Messages for the user (e.g. why the AI could not write questions).</param>
public sealed record FlashcardBuildResult(int Total, int Added, int Generated, int CardsWithoutStructure, IReadOnlyList<string> Notes);

/// <summary>The prompts the voice experiences send to the tiny chat model (through <see cref="IAiTextAssistant.RewriteAsync"/>).</summary>
public static partial class VoicePrompts
{
    public const int GeneratedCardsPerNote = 4;

    public static string GenerateFlashcards(int count = GeneratedCardsPerNote) =>
        $"Write {count} short question-and-answer flashcards that test the key facts in this note. Use the note's own language (Arabic or English). " +
        "Format every flashcard as two lines: 'Q: question' then 'A: answer'. Return nothing else.";

    public const string OneLineSummary =
        "Summarise this note in one short spoken sentence of at most 25 words, in the note's own language (Arabic or English). Return only the sentence.";

    public const string JudgeAnswer =
        "Grade the student's answer to the flashcard. Reply with exactly one line: CORRECT, PARTIAL or WRONG, then a dash and a reason of at most 15 words.";

    public static string JudgeInput(string question, string expected, string given) =>
        $"Question: {question}\nExpected answer: {expected}\nStudent answer: {given}";

    /// <summary>Reads the judge's reply: the verdict word and the reason after it; null when the reply has no verdict.</summary>
    public static (AnswerVerdict Verdict, string Reason)? ParseJudge(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        Match m = JudgeLine().Match(reply);
        if (!m.Success)
        {
            return null;
        }

        AnswerVerdict verdict = m.Groups["v"].Value.ToUpperInvariant() switch
        {
            "CORRECT" => AnswerVerdict.Correct,
            "PARTIAL" or "PARTLY" => AnswerVerdict.Partial,
            _ => AnswerVerdict.Incorrect
        };
        return (verdict, m.Groups["r"].Value.Trim().TrimStart('-', '—', ':', ' ').Trim());
    }

    [GeneratedRegex(@"\b(?<v>CORRECT|PARTIAL|PARTLY|WRONG|INCORRECT)\b(?<r>[^\n]*)", RegexOptions.IgnoreCase)]
    private static partial Regex JudgeLine();
}

/// <summary>
/// The flashcard deck (L4.13): makes flashcards from cards (structure first, the tiny chat model on request), loads quiz
/// sessions (a pad, a selection, or cards due across pads), marks answers (by Idrak's similarity, optional AI judge)
/// and schedules reviews with SM-2. Secret cards never enter the deck or reach a model.
/// </summary>
public sealed class FlashcardDeckService
{
    private readonly IFlashcardStore _store;
    private readonly IDateTimeProvider _clock;
    private readonly IAiTextAssistant? _chat;
    private readonly ITextEmbeddingPort? _embeddings;
    private readonly IVectorSearchPort? _vectorSearch;
    private readonly IVoiceStudyReadinessPort? _readiness;
    private readonly ILogger _logger;

    public FlashcardDeckService(
        IFlashcardStore store,
        IDateTimeProvider clock,
        IAiTextAssistant? chat = null,
        ITextEmbeddingPort? embeddings = null,
        IVectorSearchPort? vectorSearch = null,
        IVoiceStudyReadinessPort? readiness = null,
        ILogger<FlashcardDeckService>? logger = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _chat = chat;
        _embeddings = embeddings;
        _vectorSearch = vectorSearch;
        _readiness = readiness;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Makes (or refreshes) the flashcards of <paramref name="cards"/> and saves them; existing review state is kept.</summary>
    public async Task<FlashcardBuildResult> BuildAsync(IReadOnlyList<CardContent> cards, bool generateWithAi, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cards);
        List<CardContent> eligible = cards.Where(c => !c.IsSecret).ToList();
        if (eligible.Count == 0)
        {
            return new FlashcardBuildResult(0, 0, 0, 0, ["Nothing to study: Secret cards are never turned into flashcards."]);
        }

        IReadOnlyList<StudyFlashcard> existing = await _store.GetByItemsAsync(eligible.Select(c => c.Id).ToList(), ct).ConfigureAwait(false);
        var existingKeys = existing.Select(e => e.Card.Key).ToHashSet(StringComparer.Ordinal);
        var notes = new List<string>();
        var toSave = new List<Flashcard>();
        var staleKeys = new List<string>();
        int withoutStructure = 0;
        int generated = 0;
        string? aiBlocked = null;

        foreach (CardContent card in eligible)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<Flashcard> found = FlashcardExtractor.Extract(card);
            List<StudyFlashcard> previous = existing.Where(e => e.Card.ItemId == card.Id).ToList();

            if (found.Count == 0)
            {
                bool hasGenerated = previous.Any(p => p.Card.Origin == FlashcardOrigin.Generated);
                if (generateWithAi && !hasGenerated && aiBlocked is null)
                {
                    (IReadOnlyList<Flashcard> made, string? problem) = await GenerateAsync(card, ct).ConfigureAwait(false);
                    if (problem is not null)
                    {
                        aiBlocked = problem;
                    }

                    found = made;
                    generated += made.Count;
                }
                else if (hasGenerated)
                {
                    continue; // keep the AI questions made earlier
                }

                if (found.Count == 0)
                {
                    withoutStructure++;
                }
            }

            toSave.AddRange(found);
            var foundKeys = found.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
            staleKeys.AddRange(previous.Where(p => p.Card.Origin != FlashcardOrigin.Generated && !foundKeys.Contains(p.Card.Key)).Select(p => p.Card.Key));
        }

        if (toSave.Count > 0)
        {
            await _store.UpsertAsync(toSave, ct).ConfigureAwait(false);
        }

        if (staleKeys.Count > 0)
        {
            await _store.DeleteAsync(staleKeys, ct).ConfigureAwait(false);
        }

        if (aiBlocked is not null)
        {
            notes.Add(aiBlocked);
        }
        else if (withoutStructure > 0 && !generateWithAi)
        {
            notes.Add($"{withoutStructure} card(s) have no Q/A structure (\"Q: … / A: …\", \"term — definition\", a two-column table). Turn on \"Write questions with AI\" to make questions for them.");
        }

        int added = toSave.Count(f => !existingKeys.Contains(f.Key));
        IReadOnlyList<StudyFlashcard> after = await _store.GetByItemsAsync(eligible.Select(c => c.Id).ToList(), ct).ConfigureAwait(false);
        return new FlashcardBuildResult(after.Count, added, generated, withoutStructure, notes);
    }

    /// <summary>The flashcards of a quiz, due cards first (oldest due first), then the rest.</summary>
    /// <param name="scope">Pad, cards, or due across pads.</param>
    /// <param name="liveItemIds">When given, cards whose source card no longer exists are left out.</param>
    public async Task<IReadOnlyList<StudyFlashcard>> LoadSessionAsync(StudyScope scope, IReadOnlySet<Guid>? liveItemIds = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        DateTimeOffset now = _clock.UtcNow;
        IReadOnlyList<StudyFlashcard> cards = scope.Kind switch
        {
            StudyScopeKind.Pad when scope.BoardId is { } board => await _store.GetByBoardAsync(board, ct).ConfigureAwait(false),
            StudyScopeKind.Cards when scope.ItemIds is { Count: > 0 } ids => await _store.GetByItemsAsync(ids.ToList(), ct).ConfigureAwait(false),
            StudyScopeKind.DueAcrossPads => await _store.GetDueAsync(SpacedRepetition.EndOfLocalDay(now), 200, ct).ConfigureAwait(false),
            _ => []
        };

        return cards
            .Where(c => liveItemIds is null || scope.Kind == StudyScopeKind.DueAcrossPads || liveItemIds.Contains(c.Card.ItemId))
            .OrderByDescending(c => SpacedRepetition.IsDue(c.State, now))
            .ThenBy(c => c.State.DueUtc ?? DateTimeOffset.MinValue)
            .ToList();
    }

    /// <summary>
    /// Marks an answer by its similarity to the right one (Idrak's), or by the AI judge when asked for and able to run.
    /// When neither can run the answer stays unmarked, with the reason, and the user marks it.
    /// </summary>
    public async Task<AnswerScore> ScoreAsync(Flashcard card, string? answer, bool useJudge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        double? similarity = null;
        string? problem = null;
        if (_embeddings is not null && _vectorSearch is not null && !string.IsNullOrWhiteSpace(answer))
        {
            try
            {
                AiResult<TextEmbeddings> vectors = await _embeddings.EmbedAsync([card.Answer, answer], ct).ConfigureAwait(false);
                if (vectors.IsSuccess && vectors.Value is { Vectors: [float[] expected, float[] given] })
                {
                    similarity = _vectorSearch.Index([expected])(given, 1)[0].Score;
                }
                else
                {
                    problem = vectors.Message;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Comparing the answer failed; it stays unmarked.");
                problem = ex.Message;
            }
        }

        AnswerScore score = AnswerScorer.Score(card.Answer, answer, similarity, card.Language, problem);
        if (!useJudge || _chat is null || string.IsNullOrWhiteSpace(answer) || (_readiness?.Check(VoiceStudyCapability.AnswerJudge).CanRun == false))
        {
            return score;
        }

        try
        {
            AiResult<string> reply = await _chat.RewriteAsync(
                VoicePrompts.JudgeInput(FlashcardExtractor.PromptFor(card), card.Answer, answer),
                VoicePrompts.JudgeAnswer,
                ct).ConfigureAwait(false);
            if (reply.IsSuccess && VoicePrompts.ParseJudge(reply.Value) is { } judged)
            {
                return AnswerScorer.WithJudge(score, judged.Verdict, judged.Reason, card.Language);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "AI judge failed; keeping the mark without it.");
        }

        return score;
    }

    /// <summary>Records a review graded <paramref name="quality"/> (0–5) and returns the new schedule.</summary>
    public async Task<FlashcardReviewState> RecordAsync(StudyFlashcard card, int quality, double? score, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        FlashcardReviewState next = SpacedRepetition.Review(card.State, quality, _clock.UtcNow, score);
        await _store.SaveStateAsync(card.Card.Key, next, ct).ConfigureAwait(false);
        return next;
    }

    public async Task<DeckSummary> GetSummaryAsync(Guid? boardId, CancellationToken ct = default)
    {
        IReadOnlyList<FlashcardReviewState> states = await _store.GetStatesAsync(boardId, ct).ConfigureAwait(false);
        return DeckSummary.From(states, SpacedRepetition.EndOfLocalDay(_clock.UtcNow));
    }

    private async Task<(IReadOnlyList<Flashcard> Cards, string? Problem)> GenerateAsync(CardContent card, CancellationToken ct)
    {
        CapabilityReadiness? ready = _readiness?.Check(VoiceStudyCapability.QuestionWriter);
        if (_chat is null || ready is { CanRun: false })
        {
            return ([], ready is null ? "AI question writer can't run: no chat model service." : $"AI question writer can't run: {ready.Tooltip}");
        }

        string text = $"{card.Title}\n{CardStructure.PlainText(card)}".Trim();
        if (text.Length < 12)
        {
            return ([], null);
        }

        try
        {
            AiResult<string> reply = await _chat.RewriteAsync(text, VoicePrompts.GenerateFlashcards(), ct).ConfigureAwait(false);
            if (!reply.IsSuccess)
            {
                return ([], $"AI question writer can't run: {reply.Message}");
            }

            IReadOnlyList<QuestionAnswerPair> pairs = FlashcardExtractor.ParseGenerated(reply.Value);
            return (FlashcardExtractor.Bind(card, pairs, FlashcardOrigin.Generated), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Flashcard generation failed for {Card}.", card.Id);
            return ([], $"AI question writer failed: {ex.Message}");
        }
    }
}
