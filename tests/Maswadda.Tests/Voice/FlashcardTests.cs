using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Maswadda.Application.Study;
using Maswadda.Application.Voice;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Maswadda.Tests.Voice;

[Trait("Category", "Voice")]
public sealed class FlashcardExtractionTests
{
    private static readonly Guid Board = Guid.NewGuid();

    private static CardContent Card(CanvasItemType type, string? text, string title = "Card", string? language = null) =>
        new(Guid.NewGuid(), Board, type, title, text, new CanvasRect(0, 0, 200, 100), language);

    [Fact]
    public void Note_QaLines_InEnglishAndArabic_IncludingMultiLineAnswers()
    {
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.Text,
            "Q: What is the capital of France?\nA: Paris\n\nQ: Why is the sky blue?\nA: Rayleigh scattering\nof sunlight\nس: ما عاصمة مصر؟\nج: القاهرة"));

        Assert.Equal(3, cards.Count);
        Assert.Equal("What is the capital of France?", cards[0].Question);
        Assert.Equal("Paris", cards[0].Answer);
        Assert.Equal("Rayleigh scattering of sunlight", cards[1].Answer);
        Assert.Equal("القاهرة", cards[2].Answer);
        Assert.Equal(SpokenLanguage.Arabic, cards[2].Language);
        Assert.All(cards, c => Assert.Equal(FlashcardOrigin.QuestionAnswer, c.Origin));
    }

    [Fact]
    public void Note_InlineAnswer_AndQuestionMarkLines()
    {
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.Text, "Q: 2 + 2? A: 4\nLargest planet? Jupiter"));

        Assert.Equal(2, cards.Count);
        Assert.Equal("2 + 2?", cards[0].Question);
        Assert.Equal("4", cards[0].Answer);
        Assert.Equal("Largest planet?", cards[1].Question);
        Assert.Equal("Jupiter", cards[1].Answer);
    }

    [Fact]
    public void Note_SingleLabelLine_IsProse_ButAGlossaryCounts()
    {
        Assert.Empty(FlashcardExtractor.Extract(Card(CanvasItemType.Text, "Note: remember to call the bank tomorrow.")));

        IReadOnlyList<Flashcard> glossary = FlashcardExtractor.Extract(Card(CanvasItemType.Text, "Latency — time to first byte\nThroughput — requests per second"));
        Assert.Equal(2, glossary.Count);
        Assert.All(glossary, c => Assert.Equal(FlashcardOrigin.TermDefinition, c.Origin));
        Assert.Equal("What is Latency?", FlashcardExtractor.PromptFor(glossary[0]));
    }

    [Fact]
    public void Bullets_TermDefinitionRows_WithEachSeparator()
    {
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.BulletList,
            "- Mitochondria — powerhouse of the cell\n• Ribosome: makes proteins\nNucleus - holds DNA\nATP = energy currency\nMeeting at 10:30"));

        Assert.Equal(["Mitochondria", "Ribosome", "Nucleus", "ATP"], cards.Select(c => c.Question));
        Assert.Equal("powerhouse of the cell", cards[0].Answer);
        Assert.Equal("energy currency", cards[3].Answer);
    }

    [Fact]
    public void Tasks_StripTheirCheckboxes()
    {
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.TaskList, "[x] HTTP 404 — not found\n[ ] HTTP 500 — server error\n[ ] Buy milk"));

        Assert.Equal(["HTTP 404", "HTTP 500"], cards.Select(c => c.Question));
        Assert.Equal("server error", cards[1].Answer);
    }

    [Fact]
    public void Tree_NodesWithChildren_BecomeCards()
    {
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.TreeView, "Photosynthesis\n  Light reactions\n  Calvin cycle\nRespiration\n  Glycolysis"));

        Assert.Equal(2, cards.Count);
        Assert.Equal("Photosynthesis", cards[0].Question);
        Assert.Equal("Light reactions; Calvin cycle", cards[0].Answer);
        Assert.Equal(FlashcardOrigin.Outline, cards[0].Origin);
        Assert.Equal("What belongs under “Photosynthesis”?", FlashcardExtractor.PromptFor(cards[0]));
    }

    [Fact]
    public void Table_TwoColumns_FromD1Json_AndFromMarkdown()
    {
        string json = """{"hasHeaderRow":true,"cells":[["Country","Capital"],["France","Paris"],["Japan","Tokyo"]]}""";
        IReadOnlyList<Flashcard> fromJson = FlashcardExtractor.Extract(Card(CanvasItemType.Table, json));
        Assert.Equal(["France — Capital?", "Japan — Capital?"], fromJson.Select(c => c.Question));
        Assert.Equal(["Paris", "Tokyo"], fromJson.Select(c => c.Answer));
        Assert.All(fromJson, c => Assert.Equal(FlashcardOrigin.TableRow, c.Origin));

        IReadOnlyList<Flashcard> fromMarkdown = FlashcardExtractor.Extract(Card(CanvasItemType.Table, "| Word | Meaning |\n|---|---|\n| كتاب | book |"));
        Flashcard only = Assert.Single(fromMarkdown);
        Assert.Equal("book", only.Answer);
    }

    [Fact]
    public void Table_MoreColumns_MakeOneCardPerColumn_AndNoJsonFlagReadsAllRows()
    {
        string json = """{"hasHeaderRow":true,"cells":[["Element","Symbol","Number"],["Iron","Fe","26"]]}""";
        IReadOnlyList<Flashcard> cards = FlashcardExtractor.Extract(Card(CanvasItemType.Table, json));
        Assert.Equal(["Iron — Symbol?", "Iron — Number?"], cards.Select(c => c.Question));

        string noHeader = """{"hasHeaderRow":false,"cells":[["cat","قطة"],["dog","كلب"]]}""";
        Assert.Equal(["cat", "dog"], FlashcardExtractor.Extract(Card(CanvasItemType.Table, noHeader)).Select(c => c.Question));
    }

    [Fact]
    public void SecretAndCode_NeverProduceFlashcards_AndKeysAreStable()
    {
        Assert.Empty(FlashcardExtractor.Extract(Card(CanvasItemType.Secret, "Q: pin? A: 1234")));
        Assert.Empty(FlashcardExtractor.Extract(Card(CanvasItemType.Code, "Q: x? A: y", language: "python")));

        CardContent card = Card(CanvasItemType.Text, "Q: Capital of Italy? A: Rome");
        Assert.Equal(FlashcardExtractor.Extract(card)[0].Key, FlashcardExtractor.Extract(card)[0].Key);
        Assert.Equal(Flashcard.MakeKey(card.Id, "capital of italy"), Flashcard.MakeKey(card.Id, "Capital of Italy?"));
    }

    [Fact]
    public void GeneratedReply_IsParsedAsGeneratedQaPairs()
    {
        IReadOnlyList<QuestionAnswerPair> pairs = FlashcardExtractor.ParseGenerated("Here you go:\nQ: What is DNS?\nA: The internet's phone book\nQ: What port does HTTPS use?\nA: 443");
        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, p => Assert.Equal(FlashcardOrigin.Generated, p.Origin));
    }
}

[Trait("Category", "Voice")]
public sealed class AnswerScoringTests
{
    [Fact]
    public void English_ExactAndParaphrasedAnswers()
    {
        Assert.Equal(AnswerVerdict.Correct, AnswerScorer.Score("Paris", "paris.", null, "en").Verdict);
        Assert.Equal(1.0, AnswerScorer.Score("Paris", "Paris", null, "en").Score);

        // All key words present with a typo and plural → correct even without embeddings.
        AnswerScore typo = AnswerScorer.Score("Rayleigh scattering of sunlight", "rayleigh scatering of the sunlights", null, "en");
        Assert.Equal(AnswerVerdict.Correct, typo.Verdict);
        Assert.Empty(typo.Missed);

        // Half the key words, middling meaning → partly correct.
        AnswerScore partial = AnswerScorer.Score("Rayleigh scattering of sunlight", "scattering", 0.75, "en");
        Assert.Equal(AnswerVerdict.Partial, partial.Verdict);
        Assert.Contains("sunlight", partial.Missed);
        Assert.Contains("Missing:", partial.Explanation, StringComparison.Ordinal);

        // Paraphrase with no shared key words but the same meaning → correct through embeddings.
        AnswerScore paraphrase = AnswerScorer.Score("the powerhouse of the cell", "it generates energy for cells", 0.93, "en");
        Assert.True(paraphrase.Score >= AnswerScorer.PartialThreshold);

        // Wrong answer.
        AnswerScore wrong = AnswerScorer.Score("Paris", "Berlin", 0.30, "en");
        Assert.Equal(AnswerVerdict.Incorrect, wrong.Verdict);
        Assert.StartsWith("Not quite.", wrong.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Arabic_FoldsLetterFormsDiacriticsAndClitics()
    {
        // Hamza/alef, ta marbuta and harakat differences still match.
        AnswerScore same = AnswerScorer.Score("القاهرة", "القاهره", null, "ar");
        Assert.Equal(AnswerVerdict.Correct, same.Verdict);

        AnswerScore clitic = AnswerScorer.Score("الطاقة الشمسية", "وبالطاقة الشمسيّة", null, "ar");
        Assert.Equal(AnswerVerdict.Correct, clitic.Verdict);

        AnswerScore partial = AnswerScorer.Score("التمثيل الضوئي في النبات", "التمثيل", 0.8, "ar");
        Assert.Equal(AnswerVerdict.Partial, partial.Verdict);
        Assert.Contains("ينقصك", partial.Explanation, StringComparison.Ordinal);

        AnswerScore wrong = AnswerScorer.Score("القاهرة", "الإسكندرية", 0.2, "ar");
        Assert.Equal(AnswerVerdict.Incorrect, wrong.Verdict);
        Assert.StartsWith("ليست", wrong.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void NumbersMustMatchExactly_AndEmptyAnswersScoreZero()
    {
        Assert.Equal(AnswerVerdict.Incorrect, AnswerScorer.Score("1945", "1946", null, "en").Verdict);
        Assert.Equal(AnswerVerdict.Correct, AnswerScorer.Score("1945", "١٩٤٥", null, "ar").Verdict);
        Assert.Equal(0, AnswerScorer.Score("Paris", "  ", 0.9, "en").Score);
    }

    [Fact]
    public void Thresholds_CosineCalibration_QualityAndJudgeBlend()
    {
        Assert.Equal(AnswerVerdict.Correct, AnswerScorer.Verdict(0.75));
        Assert.Equal(AnswerVerdict.Partial, AnswerScorer.Verdict(0.5));
        Assert.Equal(AnswerVerdict.Incorrect, AnswerScorer.Verdict(0.49));
        Assert.Equal(0, AnswerScorer.CalibrateCosine(0.2));
        Assert.Equal(1, AnswerScorer.CalibrateCosine(0.9));
        Assert.Equal(0.5, AnswerScorer.CalibrateCosine(0.6), 3);
        Assert.Equal(5, AnswerScorer.ToQuality(1.0));
        Assert.Equal(3, AnswerScorer.ToQuality(0.65));
        Assert.Equal(0, AnswerScorer.ToQuality(0.1));
        Assert.Equal(1.0, AnswerScorer.Cosine([1f, 0f], [2f, 0f]), 6);

        AnswerScore weak = AnswerScorer.Score("Paris", "the capital of France", 0.5, "en");
        AnswerScore judged = AnswerScorer.WithJudge(weak, AnswerVerdict.Correct, "Same city, described");
        Assert.True(judged.Score > weak.Score);
        Assert.Equal("Same city, described", judged.JudgeNote);

        Assert.Equal((AnswerVerdict.Partial, "missing the year"), VoicePrompts.ParseJudge("PARTIAL - missing the year")!.Value);
        Assert.Null(VoicePrompts.ParseJudge("I think so"));
    }
}

[Trait("Category", "Voice")]
public sealed class SpacedRepetitionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Sm2_Intervals_GrowOneSixThenByEase()
    {
        FlashcardReviewState s1 = SpacedRepetition.Review(FlashcardReviewState.New, 4, Now);
        Assert.Equal(1, s1.IntervalDays);
        Assert.Equal(Now.AddDays(1), s1.DueUtc);
        Assert.Equal(2.5, s1.Ease, 3);

        FlashcardReviewState s2 = SpacedRepetition.Review(s1, 4, Now.AddDays(1));
        Assert.Equal(6, s2.IntervalDays);

        FlashcardReviewState s3 = SpacedRepetition.Review(s2, 5, Now.AddDays(7));
        Assert.Equal(15, s3.IntervalDays); // round(6 × 2.5)
        Assert.Equal(2.6, s3.Ease, 3);
        Assert.Equal(3, s3.Repetitions);

        FlashcardReviewState s4 = SpacedRepetition.Review(s3, 5, Now.AddDays(22));
        Assert.True(SpacedRepetition.IsMastered(s4));
    }

    [Fact]
    public void Sm2_Failure_RestartsTheCard_CountsALapse_AndLowersEaseToTheFloor()
    {
        FlashcardReviewState learnt = new(2.5, 15, 3, 0, Now, Now.AddDays(-15));
        FlashcardReviewState failed = SpacedRepetition.Review(learnt, 1, Now);
        Assert.Equal(1, failed.IntervalDays);
        Assert.Equal(0, failed.Repetitions);
        Assert.Equal(1, failed.Lapses);
        Assert.True(failed.Ease < 2.5);

        FlashcardReviewState floor = learnt;
        for (int i = 0; i < 10; i++)
        {
            floor = SpacedRepetition.Review(floor, 0, Now);
        }

        Assert.Equal(SpacedRepetition.MinimumEase, floor.Ease, 3);
    }

    [Fact]
    public void Due_NewCardsAreDue_AndDeckSummaryCounts()
    {
        Assert.True(SpacedRepetition.IsDue(FlashcardReviewState.New, Now));
        var states = new[]
        {
            FlashcardReviewState.New,
            new FlashcardReviewState(2.5, 1, 1, 0, Now.AddHours(3), Now),
            new FlashcardReviewState(2.6, 30, 5, 0, Now.AddDays(30), Now)
        };

        DeckSummary summary = DeckSummary.From(states, Now.AddHours(12));
        Assert.Equal(3, summary.Total);
        Assert.Equal(2, summary.DueToday);
        Assert.Equal(1, summary.Mastered);
        Assert.Equal(1, summary.New);
    }
}

/// <summary>Records chat requests and returns a scripted reply.</summary>
internal sealed class ScriptedChat(Func<string, string, AiResult<string>> reply) : IAiTextAssistant
{
    public List<string> Instructions { get; } = [];

    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Fail("not used"));

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default)
    {
        Instructions.Add(instruction);
        return Task.FromResult(reply(text, instruction));
    }
}

/// <summary>Embedding double: cosine set by the test.</summary>
internal sealed class FixedEmbeddings(double cosine) : ITextEmbeddingPort
{
    public Task<AiResult<TextEmbeddings>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        double angle = Math.Acos(Math.Clamp(cosine, -1, 1));
        float[] a = [1f, 0f];
        float[] b = [(float)Math.Cos(angle), (float)Math.Sin(angle)];
        return Task.FromResult(AiResult<TextEmbeddings>.Ok(new TextEmbeddings([a, b], "fake-minilm")));
    }
}

/// <summary>Readiness double: every capability can run unless listed.</summary>
internal sealed class FakeReadiness(params VoiceStudyCapability[] blocked) : IVoiceStudyReadinessPort
{
    public CapabilityReadiness Check(VoiceStudyCapability capability) =>
        blocked.Contains(capability)
            ? new CapabilityReadiness(capability, false, VoiceStudyReadinessText.Label(capability), $"{VoiceStudyReadinessText.Label(capability)} can't run: model not installed.", "Download it.")
            : new CapabilityReadiness(capability, true, VoiceStudyReadinessText.Label(capability), "can run");
}

[Trait("Category", "Voice")]
public sealed class FlashcardDeckAndStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaVoiceTests_{Guid.NewGuid():N}");
    private readonly SqliteFlashcardStore _store;
    private readonly FakeDateTimeProvider _clock = new(Now);
    private readonly Guid _board = Guid.NewGuid();

    public FlashcardDeckAndStoreTests()
    {
        _store = new SqliteFlashcardStore(new SqliteConnectionFactory(new MaswaddaStorageOptions { DataDirectory = _root }));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private CardContent Card(CanvasItemType type, string? text, string title = "Card") =>
        new(Guid.NewGuid(), _board, type, title, text, new CanvasRect(0, 0, 200, 100));

    [Fact]
    public async Task Build_PersistsExtractedCards_RefreshKeepsState_AndDropsStaleQuestions()
    {
        var deck = new FlashcardDeckService(_store, _clock);
        CardContent note = Card(CanvasItemType.Text, "Q: Capital of Spain? A: Madrid\nQ: Capital of Peru? A: Lima");
        FlashcardBuildResult first = await deck.BuildAsync([note], generateWithAi: false);
        Assert.Equal(2, first.Total);
        Assert.Equal(2, first.Added);

        IReadOnlyList<StudyFlashcard> session = await deck.LoadSessionAsync(StudyScope.Pad(_board));
        Assert.Equal(2, session.Count);
        FlashcardReviewState reviewed = await deck.RecordAsync(session.Single(s => s.Card.Answer == "Madrid"), 4, 0.9);
        Assert.Equal(1, reviewed.IntervalDays);

        // Edit the card: one question stays (state kept), one is replaced.
        CardContent edited = note with { Text = "Q: Capital of Spain? A: Madrid\nQ: Capital of Chile? A: Santiago" };
        FlashcardBuildResult second = await deck.BuildAsync([edited], generateWithAi: false);
        Assert.Equal(2, second.Total);
        Assert.Equal(1, second.Added);

        IReadOnlyList<StudyFlashcard> after = await _store.GetByItemsAsync([note.Id]);
        Assert.DoesNotContain(after, c => c.Card.Answer == "Lima");
        StudyFlashcard spain = after.Single(c => c.Card.Answer == "Madrid");
        Assert.Equal(1, spain.State.IntervalDays);
        Assert.Equal(Now.AddDays(1), spain.State.DueUtc);
    }

    [Fact]
    public async Task Sessions_DueFirst_AcrossPads_AndSummary()
    {
        var deck = new FlashcardDeckService(_store, _clock);
        CardContent here = Card(CanvasItemType.BulletList, "Alpha — first letter\nOmega — last letter");
        CardContent elsewhere = new(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Text, "Other pad", "Q: 3 × 3? A: 9", new CanvasRect(0, 0, 100, 100));
        await deck.BuildAsync([here], false);
        await deck.BuildAsync([elsewhere], false);

        IReadOnlyList<StudyFlashcard> pad = await deck.LoadSessionAsync(StudyScope.Pad(_board));
        await deck.RecordAsync(pad[0], 5, 1.0); // now due tomorrow

        IReadOnlyList<StudyFlashcard> reordered = await deck.LoadSessionAsync(StudyScope.Pad(_board));
        Assert.Equal(pad[1].Card.Key, reordered[0].Card.Key); // the still-due card comes first

        IReadOnlyList<StudyFlashcard> due = await deck.LoadSessionAsync(StudyScope.DueEverywhere);
        Assert.Equal(2, due.Count); // one on this pad, one on the other pad
        Assert.Contains(due, d => d.Card.BoardId != _board);

        DeckSummary summary = await deck.GetSummaryAsync(_board);
        Assert.Equal(2, summary.Total);
        Assert.Equal(1, summary.New);

        IReadOnlyList<StudyFlashcard> live = await deck.LoadSessionAsync(StudyScope.Pad(_board), new HashSet<Guid>());
        Assert.Empty(live); // source cards deleted → left out
    }

    [Fact]
    public async Task Build_SecretIsRefused_AndAiQuestionsOnlyWhenAskedAndAbleToRun()
    {
        var chat = new ScriptedChat((_, _) => AiResult<string>.Ok("Q: Who wrote Hamlet?\nA: Shakespeare"));
        var deck = new FlashcardDeckService(_store, _clock, chat, readiness: new FakeReadiness());

        FlashcardBuildResult secret = await deck.BuildAsync([Card(CanvasItemType.Secret, "Q: pin? A: 1234")], true);
        Assert.Equal(0, secret.Total);
        Assert.Empty(chat.Instructions);

        CardContent prose = Card(CanvasItemType.Text, "Hamlet is a tragedy written by William Shakespeare around 1600.", "Hamlet");
        FlashcardBuildResult withoutAi = await deck.BuildAsync([prose], false);
        Assert.Equal(1, withoutAi.CardsWithoutStructure);
        Assert.Contains(withoutAi.Notes, n => n.Contains("Write questions with AI", StringComparison.Ordinal));

        FlashcardBuildResult withAi = await deck.BuildAsync([prose], true);
        Assert.Equal(1, withAi.Generated);
        StudyFlashcard generated = Assert.Single(await _store.GetByItemsAsync([prose.Id]));
        Assert.Equal(FlashcardOrigin.Generated, generated.Card.Origin);

        // A second build keeps the AI questions instead of asking again.
        await deck.BuildAsync([prose], true);
        Assert.Single(chat.Instructions);
    }

    [Fact]
    public async Task CantRunFallbacks_QuestionWriterBlocked_NoEmbeddings_JudgeBlocked()
    {
        var chat = new ScriptedChat((_, _) => AiResult<string>.Ok("CORRECT - same answer"));
        var blocked = new FakeReadiness(VoiceStudyCapability.QuestionWriter, VoiceStudyCapability.AnswerJudge);
        var deck = new FlashcardDeckService(_store, _clock, chat, new NoOpTextEmbeddingService(), blocked);

        FlashcardBuildResult result = await deck.BuildAsync([Card(CanvasItemType.Text, "Plain prose without any structure at all.")], true);
        Assert.Equal(0, result.Total);
        Assert.Contains(result.Notes, n => n.StartsWith("AI question writer can't run", StringComparison.Ordinal));
        Assert.Empty(chat.Instructions);

        var card = new Flashcard("k", _board, Guid.NewGuid(), "Capital of France?", "Paris", "en", FlashcardOrigin.QuestionAnswer);
        AnswerScore keywordsOnly = await deck.ScoreAsync(card, "paris", useJudge: true);
        Assert.Null(keywordsOnly.Meaning);           // NoOp embeddings → key words only
        Assert.Null(keywordsOnly.JudgeNote);         // judge can't run → not asked
        Assert.Equal(AnswerVerdict.Correct, keywordsOnly.Verdict);
        Assert.Empty(chat.Instructions);
    }

    [Fact]
    public async Task Score_UsesEmbeddings_AndTheJudgeWhenItCanRun()
    {
        var chat = new ScriptedChat((_, _) => AiResult<string>.Ok("CORRECT - describes the same organelle"));
        var deck = new FlashcardDeckService(_store, _clock, chat, new FixedEmbeddings(0.9), new FakeReadiness());
        var card = new Flashcard("k", _board, Guid.NewGuid(), "Mitochondria", "powerhouse of the cell", "en", FlashcardOrigin.TermDefinition);

        AnswerScore score = await deck.ScoreAsync(card, "it makes the cell's energy", useJudge: true);

        Assert.NotNull(score.Meaning);
        Assert.Equal("describes the same organelle", score.JudgeNote);
        Assert.Equal(AnswerVerdict.Correct, score.Verdict);
        Assert.Single(chat.Instructions);
    }

    [Fact]
    public void NoOpReadiness_ExplainsEveryCapabilityWithAFallback()
    {
        IVoiceStudyReadinessPort readiness = new NoOpVoiceStudyReadiness();
        IReadOnlyList<CapabilityReadiness> all = readiness.CheckAll();
        Assert.Equal(Enum.GetValues<VoiceStudyCapability>().Length, all.Count);
        Assert.All(all, r =>
        {
            Assert.False(r.CanRun);
            Assert.Contains("can't run", r.Message, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(r.Fix));
        });
    }

    [Fact]
    public async Task QuizVoiceInput_UsesTheSharedVoiceService_AndReportsWhyItCannotListen()
    {
        var voice = new FakeVoiceService(new VoiceReadiness(true, "Ready."), "  Paris ");
        var input = new VoiceServiceStudyInput(voice);

        Assert.True(input.CheckAvailability().CanListen);
        await input.StartAsync();
        Assert.True(input.IsListening);
        Assert.Equal(VoiceSessionPurpose.Dictation, voice.LastOptions?.Purpose);
        AiResult<string> heard = await input.StopAndTranscribeAsync();

        Assert.Equal("Paris", heard.Value);
        Assert.False(input.IsListening);

        var blocked = new VoiceServiceStudyInput(new FakeVoiceService(VoiceReadiness.Blocked("No Whisper model.", "Download whisper-tiny."), string.Empty));
        VoiceInputAvailability availability = blocked.CheckAvailability();
        Assert.False(availability.CanListen);
        Assert.Contains("type your answer", availability.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeVoiceService(VoiceReadiness readiness, string text) : IVoiceInputService
    {
        public VoiceSessionOptions? LastOptions { get; private set; }

        public IVoiceSession? ActiveSession { get; private set; }

        public event Action<IVoiceSession>? SessionStarted;

        public VoiceReadiness CheckReadiness() => readiness;

        public AiResult<IVoiceSession> Start(VoiceSessionOptions options)
        {
            LastOptions = options;
            var session = new FakeSession(options, text);
            ActiveSession = session;
            SessionStarted?.Invoke(session);
            return AiResult<IVoiceSession>.Ok(session);
        }
    }

    private sealed class FakeSession(VoiceSessionOptions options, string text) : IVoiceSession
    {
        private readonly TaskCompletionSource<VoiceSessionResult> _done = new();

        public Guid Id { get; } = Guid.NewGuid();

        public VoiceSessionOptions Options => options;

        public VoiceLanguage Language => VoiceLanguage.Auto;

        public string? DetectedLanguage => null;

        public VoiceSessionState State { get; private set; } = VoiceSessionState.Listening;

        public AudioLevelReading Level { get; } = new(-60, -60, 0);

        public string PartialText => string.Empty;

        public IReadOnlyList<VoicePhrase> Phrases => [];

        public event Action<VoiceSessionUpdate>? Updated
        {
            add { }
            remove { }
        }

        public Task<VoiceSessionResult> Completion => _done.Task;

        public Task<VoiceSessionResult> StopAsync()
        {
            State = VoiceSessionState.Completed;
            _done.TrySetResult(new VoiceSessionResult(State, text, []));
            return _done.Task;
        }

        public void Cancel()
        {
            State = VoiceSessionState.Cancelled;
            _done.TrySetResult(new VoiceSessionResult(State, string.Empty, []));
        }
    }
}
