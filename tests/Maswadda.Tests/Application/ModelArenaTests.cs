using Maswadda.Ai.Idrak.Arena;
using Maswadda.App.ViewModels;
using Maswadda.Application.Arena;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Application;

/// <summary>The local model arena (L4.10): metrics, blind votes, leaderboard persistence, scheduling, gating and binding.</summary>
public sealed class ModelArenaTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaArenaTests_{Guid.NewGuid():N}");

    public ModelArenaTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---------------- metrics (Idrak's TuningMetrics through the shared helper) ----------------

    [Fact]
    public void Metrics_WordAndCharacterErrorRates_ComeFromIdrak()
    {
        var metrics = new IdrakTextMetrics();

        MetricScore wer = metrics.Score(ArenaMetricNames.WordErrorRate, "the cat sat on mat", "the cat sat on the mat")!.Value;
        Assert.Equal(1, wer.Numerator);
        Assert.Equal(6, wer.Denominator);
        Assert.Equal(1.0 / 6, wer.Value, 6);

        MetricScore cer = metrics.Score(ArenaMetricNames.CharacterErrorRate, "abd", "abc")!.Value;
        Assert.Equal(1.0 / 3, cer.Value, 6);

        Assert.Equal(0, metrics.Score(ArenaMetricNames.WordErrorRate, "same words here", "same words here")!.Value.Value);
    }

    [Fact]
    public void Metrics_ExactMatchAndF1_FollowIdrakNormalization()
    {
        var metrics = new IdrakTextMetrics();

        Assert.Equal(1, metrics.Score(ArenaMetricNames.ExactMatch, "  Paris. ", "paris")!.Value.Value);
        Assert.Equal(0, metrics.Score(ArenaMetricNames.ExactMatch, "Lyon", "Paris")!.Value.Value);

        // precision 2/3, recall 1 -> F1 0.8
        Assert.Equal(0.8, metrics.Score(ArenaMetricNames.WordF1, "the big cat", "the cat")!.Value.Value, 6);
        Assert.Equal(0, metrics.Score(ArenaMetricNames.WordF1, "dog", "cat")!.Value.Value);
    }

    [Fact]
    public void Metrics_FimExactAndLinePrefix()
    {
        var metrics = new IdrakTextMetrics();

        Assert.Equal(1, metrics.Score(ArenaMetricNames.FimExact, "    return x;  \n", "return x;")!.Value.Value);
        Assert.Equal(0, metrics.Score(ArenaMetricNames.FimExact, "return y;", "return x;")!.Value.Value);
        Assert.Equal(0, metrics.Score(ArenaMetricNames.FimExact, "return x;\nreturn z;", "return x;")!.Value.Value);

        MetricScore prefix = metrics.Score(ArenaMetricNames.FimLinePrefix, "a = 1;\nb = 2;\nzzz", "a = 1;\nb = 2;\nc = 3;")!.Value;
        Assert.Equal(2, prefix.Numerator);
        Assert.Equal(3, prefix.Denominator);
        Assert.Equal(1, metrics.Score(ArenaMetricNames.FimLinePrefix, "x();\nmore();", "x();")!.Value.Value);
    }

    [Fact]
    public void Metrics_DirectionMatchesIdrak_AndUnknownMetricIsNull()
    {
        var metrics = new IdrakTextMetrics();
        foreach (string name in new[] { ArenaMetricNames.WordErrorRate, ArenaMetricNames.CharacterErrorRate, ArenaMetricNames.ExactMatch, ArenaMetricNames.WordF1 })
        {
            Assert.True(metrics.IsAvailable(name));
            Assert.Equal(IdrakTextMetrics.IdrakLowerIsBetter(name), ArenaTaskCatalog.FindMetric(name)!.LowerIsBetter);
        }

        Assert.Null(metrics.Score("no-such-metric", "a", "b"));
        Assert.False(metrics.IsAvailable("no-such-metric"));
    }

    // ---------------- blind vote bookkeeping ----------------

    [Fact]
    public void BlindVote_PairsEveryAnsweredInput_HidesNamesUntilVoted_AndTallies()
    {
        ArenaRunRecord run = SampleRun(ArenaTaskKind.Chat, ["m1", "m2", "m3"], failing: ("m3", "in2"));
        var session = new ArenaBlindVoteSession(run, seed: 7);

        // in1: 3 pairs; in2: only m1 and m2 answered -> 1 pair.
        Assert.Equal(4, session.Matchups.Count);
        Assert.All(session.Matchups, m => Assert.False(m.IsRevealed));
        Assert.DoesNotContain(session.Matchups, m => m.Input.Id == "in2" && (m.Left.ModelId == "m3" || m.Right.ModelId == "m3"));

        BlindMatchup first = session.Current!;
        Assert.True(session.Vote(ArenaVoteChoice.Left, DateTimeOffset.UnixEpoch));
        Assert.True(first.IsRevealed);
        Assert.Equal(first.Left.ModelId, first.Vote!.WinnerId);
        Assert.Equal(first.Right.ModelId, first.Vote.LoserId);
        Assert.False(session.Vote(ArenaVoteChoice.Right, DateTimeOffset.UnixEpoch)); // one vote per matchup

        Assert.True(session.MoveNext());
        Assert.NotSame(first, session.Current);
        Assert.True(session.Vote(ArenaVoteChoice.Tie, DateTimeOffset.UnixEpoch));

        (int w, int l, int t) = ArenaBlindVoteSession.Tally(session.Votes, first.Left.ModelId);
        Assert.True(w >= 1);
        Assert.Equal(2, session.VotedCount);
        Assert.Equal(2, session.ToRecord().Votes.Count);
        Assert.Equal(0.75, ArenaBlindVoteSession.WinRate(1, 0, 1)!.Value, 6);
        Assert.Null(ArenaBlindVoteSession.WinRate(0, 0, 0));

        // Re-opening the stored run keeps the votes: voted matchups stay revealed and go last.
        var reopened = new ArenaBlindVoteSession(session.ToRecord(), seed: 1);
        Assert.Equal(2, reopened.VotedCount);
        Assert.False(reopened.Current!.IsRevealed);
        Assert.Equal((w, l, t), ArenaBlindVoteSession.Tally(reopened.Votes, first.Left.ModelId));
    }

    [Fact]
    public void BlindVote_BothBadCountsForNeither()
    {
        var vote = new ArenaVote("in1", "a", "b", ArenaVoteChoice.BothBad, DateTimeOffset.UnixEpoch);
        Assert.Null(vote.WinnerId);
        Assert.Equal((0, 0, 0), ArenaBlindVoteSession.Tally([vote], "a"));
    }

    // ---------------- leaderboard + persistence ----------------

    [Fact]
    public async Task ResultStore_RoundTripsRuns_UpsertsVotes_AndLeaderboardRanksOverTime()
    {
        string path = Path.Combine(_tempRoot, "data", "arena-results.json");
        var store = new JsonArenaResultStore(path, NullLogger<JsonArenaResultStore>.Instance);

        ArenaRunRecord first = SampleRun(ArenaTaskKind.Transcription, ["tiny", "base"], wer: new() { ["tiny"] = 0.40, ["base"] = 0.20 },
            at: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        ArenaRunRecord second = SampleRun(ArenaTaskKind.Transcription, ["tiny", "base"], wer: new() { ["tiny"] = 0.30, ["base"] = 0.25 },
            at: new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        await store.SaveAsync(first);
        await store.SaveAsync(second);

        // A vote saved later replaces the stored run (same id), it does not add one.
        ArenaRunRecord voted = second with { Votes = [new ArenaVote("in1", "tiny", "base", ArenaVoteChoice.Right, second.CreatedAt)] };
        await store.SaveAsync(voted);

        var reopened = new JsonArenaResultStore(path, NullLogger<JsonArenaResultStore>.Instance);
        IReadOnlyList<ArenaRunRecord> runs = await reopened.LoadAsync();
        Assert.Equal(2, runs.Count);
        ArenaRunRecord loaded = runs[1];
        Assert.Equal(second.Id, loaded.Id);
        Assert.Equal(ArenaTaskKind.Transcription, loaded.Task);
        Assert.Single(loaded.Votes);
        Assert.Equal("base", loaded.Votes[0].WinnerId);
        Assert.Equal(0.25 * 6, loaded.OutputFor("base", "in1")!.Metrics[ArenaMetricNames.WordErrorRate].Numerator, 6);
        Assert.Equal(second.Inputs[0].Reference, loaded.Inputs[0].Reference);

        IReadOnlyList<ArenaLeaderboardRow> board = ArenaLeaderboard.Build(runs, ArenaTaskKind.Transcription);
        Assert.Equal(["base", "tiny"], board.Select(r => r.ModelId).ToArray()); // lower WER ranks first
        Assert.Equal(1, board[0].Rank);
        Assert.Equal(2, board[0].Runs);
        Assert.Equal(1, board[0].Wins);
        Assert.Equal(1, board[1].Losses);
        Assert.Equal(2, board[1].History.Count);
        Assert.Equal(1, board[1].Trend(lowerIsBetter: true));   // tiny: 0.40 -> 0.30, better
        Assert.Equal(-1, board[0].Trend(lowerIsBetter: true));  // base: 0.20 -> 0.25, worse
        Assert.Empty(ArenaLeaderboard.Build(runs, ArenaTaskKind.Ocr));

        string markdown = ArenaMarkdownExporter.ToMarkdown(loaded);
        Assert.Contains("| Model | Device | WER ↓ |", markdown);
        Assert.Contains("| base |", markdown);
        Assert.Contains("0.250", markdown);
        Assert.Contains("Model arena leaderboard", ArenaMarkdownExporter.LeaderboardToMarkdown(ArenaTaskKind.Transcription, board));
    }

    [Fact]
    public async Task ResultStore_UnreadableFile_StartsFreshAndKeepsItAside()
    {
        string path = Path.Combine(_tempRoot, "arena-results.json");
        await File.WriteAllTextAsync(path, "{ not json");
        var store = new JsonArenaResultStore(path, NullLogger<JsonArenaResultStore>.Instance);

        Assert.Empty(await store.LoadAsync());
        Assert.Contains(Directory.EnumerateFiles(_tempRoot), f => f.Contains(".unreadable-", StringComparison.Ordinal));
    }

    // ---------------- scheduling under a memory budget ----------------

    [Fact]
    public void Scheduler_IsSequentialByDefault_AndPacksWavesWithinTheBudget()
    {
        const long gb = 1L << 30;
        ArenaScheduleItem[] models = [new("a", 3 * gb), new("b", 2 * gb), new("c", 2 * gb)];

        ArenaSchedule sequential = ArenaScheduler.Plan(models, 16 * gb, allowParallel: false);
        Assert.Equal(3, sequential.Waves.Count);
        Assert.All(sequential.Waves, w => Assert.Single(w));
        Assert.False(sequential.IsParallel);

        ArenaSchedule together = ArenaScheduler.Plan(models, 16 * gb, allowParallel: true);
        Assert.Single(together.Waves);
        Assert.True(together.IsParallel);

        ArenaSchedule packed = ArenaScheduler.Plan(models, 5 * gb, allowParallel: true);
        Assert.Equal(2, packed.Waves.Count);
        Assert.All(packed.Waves, w => Assert.True(w.Sum(id => models.First(m => m.ModelId == id).EstimatedBytes) <= 5 * gb));
        Assert.Equal(3, packed.Waves.Sum(w => w.Count));

        ArenaSchedule tight = ArenaScheduler.Plan(models, 3 * gb, allowParallel: true);
        Assert.Equal(3, tight.Waves.Count);

        ArenaSchedule unknown = ArenaScheduler.Plan([new("a", 0), new("b", gb)], 16 * gb, allowParallel: true);
        Assert.Equal(2, unknown.Waves.Count);
        Assert.StartsWith("Sequential", unknown.Summary, StringComparison.Ordinal);

        (bool can, string reason) = ArenaScheduler.CanRunTogether(models, 4 * gb);
        Assert.False(can);
        Assert.Contains("7.0 GB needed", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArenaService_RunsSequentially_ReleasingEachModelBeforeTheNext_AndScoresOutputs()
    {
        var runner = new FakeRunner();
        var store = new JsonArenaResultStore(Path.Combine(_tempRoot, "runs.json"), NullLogger<JsonArenaResultStore>.Instance);
        var service = new ModelArenaService(runner, new IdrakTextMetrics(), store, new FakeOperations(), new FakeDateTimeProvider(), NullLogger<ModelArenaService>.Instance);

        ArenaCandidate[] models =
        [
            Candidate("whisper-tiny", 600L << 20, 16L << 30),
            Candidate("whisper-base", 900L << 20, 16L << 30),
            Candidate("too-big", 1L << 40, 16L << 30, enabled: false)
        ];
        ArenaInput[] inputs =
        [
            new("in1", ArenaTaskKind.Transcription, "Note 1", "note1.wav", "note1.wav", null, null, null, "hello world", "Transcript", [Guid.NewGuid()]),
            new("in2", ArenaTaskKind.Transcription, "Note 2", "note2.wav", "note2.wav", null, null, null, null, null, [Guid.NewGuid()])
        ];

        ArenaRunRecord run = await service.RunAsync(new ArenaRunRequest(ArenaTaskKind.Transcription, models, inputs, new ArenaRunSettings()));

        Assert.Equal(1, runner.MaxConcurrent);                // one model at a time
        Assert.Equal(2, runner.Releases);                      // released after each sequential wave
        Assert.Equal(["whisper-tiny", "whisper-tiny", "whisper-base", "whisper-base"], runner.Calls.ToArray());
        Assert.Equal(2, run.Models.Count);                     // the disabled model never runs
        Assert.Equal(4, run.Outputs.Count);
        Assert.StartsWith("Sequential", run.ScheduleSummary, StringComparison.Ordinal);

        ArenaOutput scored = run.OutputFor("whisper-tiny", "in1")!;
        Assert.Equal(0.5, scored.Metrics[ArenaMetricNames.WordErrorRate].Value, 6); // "hello there" vs "hello world"
        Assert.Empty(run.OutputFor("whisper-tiny", "in2")!.Metrics);                 // no reference, no score
        Assert.Single(await store.LoadAsync());
    }

    [Fact]
    public async Task ArenaService_NeedsTwoRunnableModels()
    {
        var service = new ModelArenaService(new FakeRunner(), new IdrakTextMetrics(),
            new JsonArenaResultStore(Path.Combine(_tempRoot, "x.json"), NullLogger<JsonArenaResultStore>.Instance),
            new FakeOperations(), new FakeDateTimeProvider(), NullLogger<ModelArenaService>.Instance);
        ArenaInput input = new("in1", ArenaTaskKind.Chat, "t", "text", null, null, null, null, null, null, []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(new ArenaRunRequest(
            ArenaTaskKind.Chat, [Candidate("a", 1, 2), Candidate("b", 1, 2, enabled: false)], [input], new ArenaRunSettings())));
    }

    // ---------------- tier + can-run gate ----------------

    [Fact]
    public void Gate_DisablesModelsAboveTheTier_AndThoseThatDoNotFit_WithTheReason()
    {
        ArenaModelInfo small = Info("Qwen3-0.6B", "Chat", 600_000_000, ModelFitVerdict.Tiny);
        ArenaModelInfo standard = Info("Qwen3-1.7B", "Chat", 1_700_000_000, ModelFitVerdict.TooLargeForTinyRule);
        ArenaModelInfo huge = Info("Qwen3-32B", "Chat", 32_000_000_000, ModelFitVerdict.TooBig) with
        {
            FitReason = "Too big: needs about 70 GB; CPU offers 9.6 GB.",
            FitSuggestion = "Use a 4-bit quantization."
        };
        ArenaModelInfo whisperBase = Info("whisper-base", "SpeechWhisper", 74_000_000, ModelFitVerdict.Tiny);

        Assert.True(ArenaModelGate.Evaluate(small, AiModelTier.Tiny).IsEnabled);
        Assert.True(ArenaModelGate.Evaluate(whisperBase, AiModelTier.Tiny).IsEnabled);

        ArenaCandidate gated = ArenaModelGate.Evaluate(standard, AiModelTier.Tiny);
        Assert.False(gated.IsEnabled);
        Assert.Equal(AiModelTier.Standard, gated.RequiredTier);
        Assert.Contains("Above the Tiny tier", gated.DisabledReason, StringComparison.Ordinal);
        Assert.Contains("Standard", gated.DisabledReason, StringComparison.Ordinal);
        Assert.True(ArenaModelGate.Evaluate(standard, AiModelTier.Standard).IsEnabled);

        ArenaCandidate tooBig = ArenaModelGate.Evaluate(huge, AiModelTier.Large);
        Assert.False(tooBig.IsEnabled);
        Assert.Contains("Can't run on this machine", tooBig.DisabledReason, StringComparison.Ordinal);
        Assert.Contains("4-bit", tooBig.DisabledReason, StringComparison.Ordinal);

        IReadOnlyList<ArenaCandidate> all = ArenaModelGate.EvaluateAll([huge, standard, small], AiModelTier.Tiny);
        Assert.Equal("Qwen3-0.6B", all[0].Model.Name); // runnable first; others still listed
        Assert.Equal(3, all.Count);
    }

    // ---------------- inputs from cards ----------------

    [Fact]
    public void InputBuilder_ReadsQuestionAnswers_LinkedReferences_AndCodeHoles()
    {
        string wav = Path.Combine(_tempRoot, "note.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        var qa = new ArenaCard(Guid.NewGuid(), CanvasItemType.Text, "Capitals", "Q: Capital of France?\nA: Paris\nQ: Capital of Egypt?\nA: Cairo", null, null);
        var audio = new ArenaCard(Guid.NewGuid(), CanvasItemType.Audio, "Voice note", null, wav, null);
        var transcript = new ArenaCard(Guid.NewGuid(), CanvasItemType.Text, "Transcript", "hello world", null, null);
        var code = new ArenaCard(Guid.NewGuid(), CanvasItemType.Code, "Sum", "int Sum(int a, int b)\n{\n    var s = a + b;\n    return s;\n}", null, "csharp");
        ArenaCard[] board = [qa, audio, transcript, code];
        ArenaLink[] links = [new(audio.Id, transcript.Id, null)];

        ArenaInputSet questions = ArenaInputBuilder.Build(ArenaTaskKind.QuestionAnswer, [qa], board, links, new ArenaRunSettings());
        Assert.Equal(2, questions.Inputs.Count);
        Assert.Equal("Capital of France?", questions.Inputs[0].Text);
        Assert.Equal("Cairo", questions.Inputs[1].Reference);

        // The transcript card is selected too, but serves as the reference, not as an input.
        ArenaInputSet speech = ArenaInputBuilder.Build(ArenaTaskKind.Transcription, [audio, transcript], board, links, new ArenaRunSettings());
        ArenaInput note = Assert.Single(speech.Inputs);
        Assert.Equal("hello world", note.Reference);
        Assert.Equal(wav, note.FilePath);

        ArenaInputSet holes = ArenaInputBuilder.Build(ArenaTaskKind.FillInMiddle, [code], board, links, new ArenaRunSettings(FimHeldOutLines: 1));
        Assert.NotEmpty(holes.Inputs);
        Assert.All(holes.Inputs, h => Assert.Equal(code.Text!.Replace("\r\n", "\n"), h.Prefix + h.Reference + h.Suffix));

        ArenaInputSet none = ArenaInputBuilder.Build(ArenaTaskKind.Ocr, [qa], board, links, new ArenaRunSettings());
        Assert.Empty(none.Inputs);
        Assert.NotEmpty(none.Notes);
    }

    // ---------------- "Use this model" ----------------

    [Fact]
    public async Task UseThisModel_BindsTheTaskSlot_AndCanBeCleared()
    {
        var settings = new MemorySettings();
        var binding = new ArenaModelBinding(settings);

        string message = await binding.UseAsync(ArenaTaskKind.Transcription, @"C:\models\whisper-base", "whisper-base");
        Assert.Contains("whisper-base", message, StringComparison.Ordinal);
        Assert.Equal(@"C:\models\whisper-base", ModelSlotBindings.TryGetPath(settings.Current, ModelSlotBindings.Speech));
        Assert.Equal(@"Speech=C:\models\whisper-base", settings.Current.AiSlotModels);
        Assert.True(binding.IsBound(ArenaTaskKind.Transcription, @"C:\models\whisper-base\"));
        Assert.False(binding.IsBound(ArenaTaskKind.Chat, @"C:\models\whisper-base"));
        Assert.Equal(1, settings.Saves);

        await binding.UseAsync(ArenaTaskKind.FillInMiddle, @"C:\models\coder", "coder");
        Assert.Equal(2, ModelSlotBindings.All(settings.Current).Count);
        Assert.Equal(settings.Current, settings.Current with { });  // equality stays by value
        Assert.Equal(@"C:\models\coder", binding.BoundModel(ArenaTaskKind.FillInMiddle));

        await binding.ClearAsync(ArenaTaskKind.Transcription);
        Assert.Null(binding.BoundModel(ArenaTaskKind.Transcription));
        Assert.Equal(@"C:\models\coder", binding.BoundModel(ArenaTaskKind.FillInMiddle));
    }

    [Fact]
    public async Task SettingsPageSave_KeepsTheModelChosenWithUseThisModel_AndTheTier()
    {
        var settings = new MemorySettings();
        await settings.SaveAsync(ModelSlotBindings.With(AppSettings.Default with { ModelTier = AiModelTier.Standard }, ModelSlotBindings.Speech, @"C:\models\whisper-base"));
        var vm = new SettingsViewModel(settings, new NoAi(), new FakeShellLauncher(), new NoBus(), new NoNotifications(),
            NullLogger<SettingsViewModel>.Instance);

        vm.DefaultGridSnap = true;
        await ((AsyncRelayCommand)vm.SaveCommand).ExecuteAsync();

        Assert.True(settings.Current.DefaultGridSnap);
        Assert.Equal(AiModelTier.Standard, settings.Current.ModelTier);
        Assert.Equal(@"C:\models\whisper-base", ModelSlotBindings.TryGetPath(settings.Current, ModelSlotBindings.Speech));
    }

    // ---------------- helpers ----------------

    private sealed class NoAi : IAiCapabilities
    {
        public bool IsConfigured => false;
        public string ProviderName => "None";
    }

    private sealed class NoNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null) { }
        public void ReportCrash(string context, Exception exception) { }
    }

    private sealed class NoBus : IUiDeliveryBus
    {
        public void Post<TMessage>(TMessage message) where TMessage : class { }
        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;
        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
        {
            uiAction();
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Token();

        private sealed class Token : IDisposable
        {
            public void Dispose() { }
        }
    }

    private static ArenaModelInfo Info(string name, string role, long parameters, ModelFitVerdict verdict, long estimated = 1L << 30) =>
        new($@"C:\models\{name}", name, role, false, parameters, parameters * 2, estimated, 16L << 30, "CPU", verdict, "Fits.");

    private static ArenaCandidate Candidate(string id, long estimated, long budget, bool enabled = true) =>
        new(new ArenaModelInfo(id, id, "SpeechWhisper", false, 50_000_000, 100, estimated, budget, "CPU", ModelFitVerdict.Tiny, "Fits."),
            enabled, enabled ? null : "Too big", AiModelTier.Tiny);

    private static ArenaRunRecord SampleRun(
        ArenaTaskKind task,
        string[] models,
        (string Model, string Input)? failing = null,
        Dictionary<string, double>? wer = null,
        DateTimeOffset? at = null)
    {
        ArenaInput[] inputs =
        [
            new("in1", task, "Input 1", "text one", null, null, null, null, "one two three four five six", "Reference", [Guid.NewGuid()]),
            new("in2", task, "Input 2", "text two", null, null, null, null, null, null, [Guid.NewGuid()])
        ];
        var outputs = new List<ArenaOutput>();
        foreach (string model in models)
        {
            foreach (ArenaInput input in inputs)
            {
                bool fails = failing is { } f && f.Model == model && f.Input == input.Id;
                var metrics = new Dictionary<string, MetricScore>();
                if (wer is not null && input.HasReference)
                {
                    metrics[ArenaMetricNames.WordErrorRate] = new MetricScore(wer[model] * 6, 6);
                }

                outputs.Add(new ArenaOutput(model, input.Id, fails ? string.Empty : $"{model} says {input.Id}", fails ? "boom" : null,
                    100, 0, 12.5, 10, 500L << 20, "CPU", metrics));
            }
        }

        return new ArenaRunRecord
        {
            Task = task,
            CreatedAt = at ?? DateTimeOffset.UnixEpoch,
            Models = [.. models.Select(m => new ArenaRunModel(m, m, "Chat", null))],
            Inputs = inputs,
            Outputs = outputs,
            ScheduleSummary = "Sequential: one model in memory at a time."
        };
    }

    private sealed class FakeRunner : IModelRunner
    {
        private int _active;

        public List<string> Calls { get; } = [];
        public int MaxConcurrent { get; private set; }
        public int Releases { get; private set; }

        public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<ArenaModelInfo>>.Ok([]));

        public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) =>
            RunAsync(modelId, "reply");

        public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) =>
            RunAsync(modelId, "x");

        public Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default) =>
            RunAsync(modelId, "hello there");

        public Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default) =>
            RunAsync(modelId, "text");

        public Task ReleaseAsync(CancellationToken ct = default)
        {
            Releases++;
            return Task.CompletedTask;
        }

        private async Task<AiResult<ModelRunOutput>> RunAsync(string modelId, string text)
        {
            int now = Interlocked.Increment(ref _active);
            lock (Calls)
            {
                Calls.Add(modelId);
                MaxConcurrent = Math.Max(MaxConcurrent, now);
            }

            await Task.Delay(10);
            Interlocked.Decrement(ref _active);
            return AiResult<ModelRunOutput>.Ok(new ModelRunOutput(text, TimeSpan.FromMilliseconds(10), TimeSpan.Zero, null, null, 1, "CPU"));
        }
    }

    private sealed class FakeOperations : IOperationTracker
    {
        public IReadOnlyList<TrackedOperation> ActiveOperations => [];

        public IOperationHandle Begin(string title, string? detail = null, double? initialProgress = null) => new Handle();

        private sealed class Handle : IOperationHandle
        {
            public Guid OperationId { get; } = Guid.NewGuid();
            public void Report(double? progressPercent, string? detail = null) { }
            public void Complete(string? detail = null) { }
            public void Fail(string errorMessage, Exception? exception = null) { }
            public void Dispose() { }
        }
    }

    internal sealed class MemorySettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = AppSettings.Default;
        public int Saves { get; private set; }
        public event Action<AppSettings>? SettingsChanged;

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            Saves++;
            SettingsChanged?.Invoke(settings);
            return Task.CompletedTask;
        }

        public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
        {
            Current = AppSettings.Default;
            return Task.FromResult(Current);
        }
    }
}
