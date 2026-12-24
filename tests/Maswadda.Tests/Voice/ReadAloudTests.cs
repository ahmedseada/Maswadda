using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.IdrakAudio;
using Idrak.Models.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.App.Voice;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>Tests that replace the sound output (<see cref="SilentSpeakers.Current"/>), one at a time, so nothing is ever heard.</summary>
[CollectionDefinition(Name)]
public sealed class SilentSpeakersCollection
{
    public const string Name = "Silent speakers";
}

/// <summary>An Idrak playback that records what it is given.</summary>
internal sealed class SilentSpeakers : IAudioPlayback, IDisposable
{
    public SilentSpeakers() => Current = this;

    /// <summary>The one a test made; its services are given it instead of the real sound output.</summary>
    public static SilentSpeakers? Current { get; private set; }

    public ConcurrentQueue<Output> Opened { get; } = new();

    public string? OpenError { get; init; }

    public string Name => "maswadda-test-silent";

    public bool IsAvailable(out string reason)
    {
        reason = string.Empty;
        return true;
    }

    public IReadOnlyList<AudioOutputDevice> Devices() => [];

    public IAudioOutput Open(AudioPlaybackOptions options)
    {
        options.Check();
        if (OpenError is not null)
        {
            throw new InvalidOperationException(OpenError);
        }

        var output = new Output();
        Opened.Enqueue(output);
        return output;
    }

    public void Dispose() => Current = null;

    internal sealed class Output : IAudioOutput
    {
        private readonly TaskCompletionSource _firstBlock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<AudioData> Blocks { get; } = new();

        public Task FirstBlock => _firstBlock.Task;

        public Task Closed => _closed.Task;

        public bool Drained { get; private set; }

        public string Description => "silent";

        public int SampleRate => 48000;

        public int Channels => 2;

        public ValueTask WriteAsync(AudioData block, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_closed.Task.IsCompleted, this);
            Blocks.Enqueue(block);
            _firstBlock.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public Task DrainAsync(CancellationToken cancellationToken = default)
        {
            Drained = true;
            return Task.CompletedTask;
        }

        public void Dispose() => _closed.TrySetResult();
    }
}

[Trait("Category", "Voice")]
[Collection(SilentSpeakersCollection.Name)]
public sealed class ReadAloudTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaReadAloud_{Guid.NewGuid():N}");
    private readonly string _models;
    private readonly ScriptedVoiceFamily _family = new();

    public ReadAloudTests()
    {
        _models = Path.Combine(_root, "Models");
        Directory.CreateDirectory(_models);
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

    [Fact]
    public async Task ReadAloud_PlaysTheFirstPiece_WhileTheNextIsStillBeingMade_AndDrains()
    {
        using var speakers = new SilentSpeakers();
        AddVoice("test-voice-eng");
        await using ServiceProvider sp = await BuildAsync();
        IReadAloudPort reader = Assert.IsType<IdrakReadAloud>(sp.GetRequiredService<IReadAloudPort>());

        Task<AiResult<string>> reading = reader.SpeakAsync("Hello there.", "en");
        SilentSpeakers.Output output = await OutputAsync(speakers, reading);
        await output.FirstBlock.WaitAsync(Limit);
        Assert.False(reading.IsCompleted);
        Assert.Single(output.Blocks);
        Assert.False(output.Drained);

        _family.Release.SetResult();
        AiResult<string> result = await reading.WaitAsync(Limit);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("test-voice-eng", result.Value);
        Assert.Equal(2, output.Blocks.Count);
        Assert.True(output.Drained);
        Assert.True(output.Closed.IsCompleted);
    }

    [Fact]
    public async Task ReadAloud_Cancelled_ClosesTheOutputAtOnce_WhileAPieceIsStillBeingMade()
    {
        using var speakers = new SilentSpeakers();
        AddVoice("test-voice-eng");
        await using ServiceProvider sp = await BuildAsync();
        using var stop = new CancellationTokenSource();

        Task<AiResult<string>> reading = sp.GetRequiredService<IReadAloudPort>().SpeakAsync("Hello there.", "en", stop.Token);
        SilentSpeakers.Output output = await OutputAsync(speakers, reading);
        await output.FirstBlock.WaitAsync(Limit);
        stop.Cancel();

        await output.Closed.WaitAsync(Limit);
        Assert.False(reading.IsCompleted); // the voice still makes its piece, unheard
        _family.Release.SetResult();
        AiResult<string> result = await reading.WaitAsync(Limit);
        Assert.True(result.IsSuccess, result.Message);
        Assert.Single(output.Blocks);
        Assert.False(output.Drained);
    }

    [Fact]
    public async Task ReadAloud_SpeaksInTheLanguagesVoice_AndSaysWhyItCannot()
    {
        _family.Release.SetResult();
        using var speakers = new SilentSpeakers { OpenError = "no output device" };
        await using ServiceProvider sp = await BuildAsync();
        IReadAloudPort reader = sp.GetRequiredService<IReadAloudPort>();
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await reader.SpeakAsync("Hello.", "en")).Status);

        AddVoice("test-voice-ara");
        AddVoice("test-voice-eng");
        sp.GetRequiredService<IdrakModelLocator>().Invalidate();
        AiResult<string> failed = await reader.SpeakAsync("مرحبا", "ar");

        Assert.Equal(AiCapabilityStatus.Failed, failed.Status);
        Assert.Contains("no output device", failed.Message, StringComparison.Ordinal);
        Assert.EndsWith("test-voice-ara", Assert.Single(_family.Loaded), StringComparison.Ordinal);
        Assert.Equal(AiCapabilityStatus.Failed, (await reader.SpeakAsync("  ", "ar")).Status);
    }

    [Fact]
    public async Task Voice_StaysLoadedBetweenReads_AndUnloadsWhenAiIsTurnedOff()
    {
        _family.Release.SetResult();
        using var speakers = new SilentSpeakers();
        AddVoice("test-voice-eng");
        await using ServiceProvider sp = await BuildAsync();
        IReadAloudPort reader = sp.GetRequiredService<IReadAloudPort>();
        IdrakVoiceHost voices = sp.GetRequiredService<IdrakVoiceHost>();

        Assert.True((await reader.SpeakAsync("One.", "en")).IsSuccess);
        Assert.True((await reader.SpeakAsync("Two.", "en")).IsSuccess);
        AiResult<SpeechSynthesisResult> file = await sp.GetRequiredService<ISpatialAudioWorkflowPort>().SynthesizeSpeechAsync(Guid.NewGuid(), "Three.", "en");
        Assert.True(file.IsSuccess, file.Message);
        Assert.Single(_family.Loaded);
        Assert.NotNull(Assert.Single(voices.Loaded).ExpiresAt); // the idle time of the settings

        // The loaded-models list and "Unload idle models" cover the voices, but not one in use.
        IModelLeaseManagerPort models = sp.GetRequiredService<IModelLeaseManagerPort>();
        LoadedModelLeaseInfo listed = Assert.Single(models.GetLoadedModels());
        Assert.Equal(("test-voice-eng", "Voice", false), (listed.Name, listed.Role, listed.IsPinnedWarm));
        Assert.NotNull(listed.ExpiresAt);
        using (voices.Acquire(listed.Key))
        {
            Assert.Equal(0, await models.UnloadIdleModelsAsync());
        }

        Assert.Equal(1, await models.UnloadIdleModelsAsync());
        Assert.Empty(voices.Loaded);
        Assert.True((await reader.SpeakAsync("Again.", "en")).IsSuccess);
        Assert.Single(voices.Loaded);

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(settings.Current with { EnableAiFeatures = false });
        Assert.Empty(voices.Loaded);
        await settings.SaveAsync(settings.Current with { EnableAiFeatures = true, HeavyModelIdleMinutes = -1 });
        Assert.True((await reader.SpeakAsync("Four.", "en")).IsSuccess);
        Assert.Null(Assert.Single(voices.Loaded).ExpiresAt); // kept until the setting changes
        Assert.True(Assert.Single(models.GetLoadedModels()).IsPinnedWarm);
        Assert.Equal(0, await models.UnloadIdleModelsAsync());
        await models.UnloadAllModelsAsync();
        Assert.Empty(voices.Loaded);
    }

    [Fact]
    public async Task AppPlayback_PlaysOneSoundAtATime_AndStopEndsTheRead()
    {
        var port = new WaitingReader();
        await using ServiceProvider sp = await BuildAsync();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        using var player = new SpeechPlaybackService(null, vault, NullLogger<SpeechPlaybackService>.Instance, port);

        Task<AiResult<string>> first = player.ReadAloudAsync("one", "en");
        Task<AiResult<string>> second = player.ReadAloudAsync("two", "ar");
        Assert.True((await first.WaitAsync(Limit)).IsSuccess);
        Assert.False(second.IsCompleted);
        player.Stop();
        Assert.True((await second.WaitAsync(Limit)).IsSuccess);
        Assert.Equal([("one", "en"), ("two", "ar")], port.Asked);

        using var none = new SpeechPlaybackService(null, vault, NullLogger<SpeechPlaybackService>.Instance);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await none.ReadAloudAsync("one", "en")).Status);
    }

    [Fact]
    public async Task Quiz_ReadsTheQuestionAloud_AndShowsWhyWhenItFails()
    {
        await using PadWorkspaceHarness pad = await PadWorkspaceHarness.CreateAsync();
        var store = new SqliteFlashcardStore(new SqliteConnectionFactory(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Cards") }));
        await store.UpsertAsync([new Flashcard("k", Guid.NewGuid(), Guid.NewGuid(), "What is the capital of France?", "Paris", "en", FlashcardOrigin.QuestionAnswer)]);
        var reader = new FailingReader();
        using var player = new SpeechPlaybackService(null, pad.Vault, NullLogger<SpeechPlaybackService>.Instance, reader);
        var quiz = new FlashcardQuizViewModel(
            pad.Board,
            new FlashcardDeckService(store, pad.Clock),
            player,
            new SilentInput(),
            new FakeReadiness(),
            pad.Main.Notifications,
            NullLogger<FlashcardQuizViewModel>.Instance);

        await quiz.OpenAsync(StudyScopeKind.DueAcrossPads);

        Assert.Equal("What is the capital of France?", Assert.Single(reader.Asked).Text);
        Assert.Equal("en", reader.Asked[0].Language);
        Assert.Equal("Read aloud failed: no output device", quiz.Notice);
    }

    [Fact]
    public async Task Quiz_WithoutTheSearchModel_ShowsTheAnswer_AndTheUserMarksIt()
    {
        await using PadWorkspaceHarness pad = await PadWorkspaceHarness.CreateAsync();
        var store = new SqliteFlashcardStore(new SqliteConnectionFactory(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Cards") }));
        await store.UpsertAsync([new Flashcard("k", Guid.NewGuid(), Guid.NewGuid(), "What is the capital of France?", "Paris", "en", FlashcardOrigin.QuestionAnswer)]);
        using var player = new SpeechPlaybackService(null, pad.Vault, NullLogger<SpeechPlaybackService>.Instance, new FailingReader());
        var quiz = new FlashcardQuizViewModel(pad.Board, new FlashcardDeckService(store, pad.Clock), player, new SilentInput(), new FakeReadiness(),
            pad.Main.Notifications, NullLogger<FlashcardQuizViewModel>.Instance);
        await quiz.OpenAsync(StudyScopeKind.DueAcrossPads);
        quiz.AnswerText = "Paris";

        await ((Maswadda.App.ViewModels.AsyncRelayCommand)quiz.CheckAnswerCommand).ExecuteAsync(null);

        Assert.True(quiz.IsUnmarked);
        Assert.Equal("Paris", quiz.CorrectAnswerText);
        Assert.Contains("mark it yourself", quiz.ExplanationText, StringComparison.Ordinal);
        Assert.Equal(string.Empty, quiz.NextReviewText);
        Assert.Null(quiz.Current!.State.DueUtc); // nothing is recorded until the user marks it

        await ((Maswadda.App.ViewModels.AsyncRelayCommand)quiz.MarkCorrectCommand).ExecuteAsync(null);

        Assert.True(quiz.IsCorrect);
        Assert.Equal(1, quiz.Current!.State.Repetitions);
        Assert.StartsWith("Next review", quiz.NextReviewText, StringComparison.Ordinal);
        await ((Maswadda.App.ViewModels.AsyncRelayCommand)quiz.NextCommand).ExecuteAsync(null);
        Assert.StartsWith("Session done: 1 of 1 correct", quiz.FinishedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WordTimes_AreIdraksAlignment_GroupedIntoWords()
    {
        const string script = "ab ba aab";
        string[] words = script.Split(' ');
        string folder = Path.Combine(_models, "tiny-ctc");
        string wav = Path.Combine(_root, "tones.wav");
        var samples = new float[2 * 16000];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = 0.4f * MathF.Sin(2 * MathF.PI * (300 + 200 * (i / 4000 % 3)) * i / 16000);
        }

        AudioEncoders.Save(wav, new AudioData(samples, 1, 16000));
        string texts = Path.Combine(_root, "texts.txt");
        File.WriteAllLines(texts, words);
        IPretrainedTokenizer tokenizer = TokenizerTrainers.Of(TokenizerTrainers.Bpe).Train([texts],
            new TokenizerTrainingOptions { VocabularySize = 4, MinFrequency = 1, PreTokenizer = TokenizerTrainers.Metaspace, Workers = 1 });
        var spec = new JsonObject
        {
            ["architecture"] = IdrakAudioFamily.Architecture, ["task"] = "ctc", ["mels"] = 80, ["dim"] = 32, ["layers"] = 2,
            ["heads"] = 4, ["ffn_dim"] = 64, ["subsample_layers"] = 2, ["subsample_kernel"] = 3
        };

        SpeechAlignment expected;
        int[] counts;
        using (var model = (ICtcSpeechModel)SpeechModels.Create(folder, spec, tokenizer, new SpeechCreateOptions { Device = Device.Cpu, Seed = 7, Families = IdrakFamilies.Speech }))
        {
            string row = Path.Combine(_root, "row.jsonl");
            File.WriteAllText(row, new JsonObject { ["audio"] = wav, ["text"] = script }.ToJsonString());
            expected = Assert.Single(SpeechAlignments.Align(model, new SpeechSource(SpeechSources.Transcripts, [row])).Alignments);
            counts = [.. words.Select(w => model.Labels(w).Length)];
        }

        Assert.Equal(expected.Labels.Length, counts.Sum());
        await using ServiceProvider sp = await BuildAsync();
        AiResult<IReadOnlyList<AlignedScriptWord>> aligned = await sp.GetRequiredService<ISpatialAudioWorkflowPort>().AlignAudioToScriptAsync(wav, script);

        Assert.True(aligned.IsSuccess, aligned.Message);
        Assert.Equal(words, aligned.Value!.Select(w => w.Word));
        int at = 0;
        for (int w = 0; w < words.Length; w++)
        {
            int last = at + counts[w] - 1;
            double start = expected.Starts[at] * expected.StepSeconds;
            Assert.Equal(0.94, aligned.Value![w].Confidence); // the CTC path, not an estimate
            Assert.Equal(start, aligned.Value[w].StartSeconds, 6);
            Assert.Equal(Math.Max(start + 0.05, (expected.Starts[last] + Math.Max(1, expected.Durations[last])) * expected.StepSeconds), aligned.Value[w].EndSeconds, 6);
            at += counts[w];
        }
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static async Task<SilentSpeakers.Output> OutputAsync(SilentSpeakers speakers, Task<AiResult<string>> reading)
    {
        DateTime until = DateTime.UtcNow + Limit;
        while (speakers.Opened.IsEmpty && DateTime.UtcNow < until)
        {
            Assert.False(reading.IsCompleted, reading.IsCompleted ? (await reading).Message : null);
            await Task.Delay(10);
        }

        return Assert.Single(speakers.Opened);
    }

    private void AddVoice(string name)
    {
        string folder = Path.Combine(_models, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "config.json"), $"{{\"architectures\": [\"{_family.Name}\"]}}");
        byte[] header = Encoding.UTF8.GetBytes("{\"w\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[0,4]}}");
        File.WriteAllBytes(Path.Combine(folder, "model.safetensors"), [.. BitConverter.GetBytes((long)header.Length), .. header, 0, 0, 0, 0]);
    }

    private async Task<ServiceProvider> BuildAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        IReadOnlyList<ISpeechSynthesisFamily> voices = [_family, .. IdrakFamilies.Synthesis];
        services.AddSingleton(voices);
        services.AddSingleton<IModelArchitectureCatalog>(new IdrakArchitectureCatalog(voices));
        services.AddSingleton<IAudioPlayback>(SilentSpeakers.Current ?? new SilentSpeakers());
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = _models });
        return sp;
    }

    private sealed class FailingReader : IReadAloudPort
    {
        public List<(string Text, string? Language)> Asked { get; } = [];

        public Task<AiResult<string>> SpeakAsync(string text, string? languageHint = null, CancellationToken ct = default)
        {
            Asked.Add((text, languageHint));
            return Task.FromResult(AiResult<string>.Fail("no output device"));
        }
    }

    private sealed class SilentInput : IVoiceInput
    {
        public bool IsListening => false;

        public VoiceInputAvailability CheckAvailability() => new(false, "No microphone.");

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<AiResult<string>> StopAndTranscribeAsync(CancellationToken ct = default) => Task.FromResult(AiResult<string>.Fail("not used"));

        public Task CancelAsync() => Task.CompletedTask;
    }

    /// <summary>A read that lasts until it is cancelled.</summary>
    private sealed class WaitingReader : IReadAloudPort
    {
        public List<(string Text, string? Language)> Asked { get; } = [];

        public async Task<AiResult<string>> SpeakAsync(string text, string? languageHint = null, CancellationToken ct = default)
        {
            Asked.Add((text, languageHint));
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            return AiResult<string>.Ok("voice");
        }
    }

    /// <summary>A voice whose stream gives one piece, then a second once the test releases it.</summary>
    private sealed class ScriptedVoiceFamily : ISpeechSynthesisFamily
    {
        public string Name => "MaswaddaScriptedVoice";

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Loaded { get; } = new();

        public ISpeechSynthesizer Read(SpeechSynthesisCheckpoint checkpoint, SpeechSynthesisLoadOptions options)
        {
            Loaded.Enqueue(checkpoint.Folder!);
            return new ScriptedVoice(Release.Task);
        }
    }

    private sealed class ScriptedVoice(Task release) : ISpeechSynthesizer
    {
        public Device Device => Device.Cpu;

        public int SampleRate => 16000;

        public IReadOnlyList<string> Voices => [];

        public (AudioData Audio, SynthesisStats Stats) Speak(string text, SpeechSynthesisOptions? options = null, CancellationToken cancellationToken = default) =>
            (new AudioData(new float[1600], 1, SampleRate), new SynthesisStats(default, default, default, 0, 0));

        public async IAsyncEnumerable<AudioData> SpeakStream(string text, SpeechSynthesisOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new AudioData(new float[1600], 1, SampleRate);
            await release; // like a real voice: a piece being made is not interrupted
            cancellationToken.ThrowIfCancellationRequested();
            yield return new AudioData(new float[1600], 1, SampleRate);
        }

        public void Dispose()
        {
        }
    }
}
