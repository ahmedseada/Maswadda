using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Maswadda.Application.Voice;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>
/// Opt-in checks against the real local models (MMS-TTS ara/eng, multilingual MiniLM). They run only when
/// MASWADDA_REAL_MODELS_DIR points at an Idrak models folder (e.g. %USERPROFILE%\.cache\idrak); otherwise they return
/// at once. MASWADDA_REAL_MODELS_OUT, when set, keeps the exported tour there for listening.
/// </summary>
[Trait("Category", "RealModels")]
[Collection(SilentSpeakersCollection.Name)]
public sealed class RealModelVoiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealVoice_{Guid.NewGuid():N}");
    private readonly string? _modelsDir = Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private async Task<ServiceProvider> BuildAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddSingleton<global::Idrak.Audio.Abstractions.IAudioPlayback>(SilentSpeakers.Current ?? new SilentSpeakers());
        services.AddMaswaddaIdrakAi();
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = _modelsDir });
        return sp;
    }

    [Fact]
    public async Task RealTts_NarratesABilingualSamplePad_WithPerCardVoices_AndExportsChapters()
    {
        if (string.IsNullOrWhiteSpace(_modelsDir))
        {
            return;
        }

        await using ServiceProvider sp = await BuildAsync();
        IVoiceStudyReadinessPort readiness = sp.GetRequiredService<IVoiceStudyReadinessPort>();
        Assert.True(readiness.Check(VoiceStudyCapability.ReadAloudEnglish).CanRun, readiness.Check(VoiceStudyCapability.ReadAloudEnglish).Tooltip);
        Assert.True(readiness.Check(VoiceStudyCapability.ReadAloudArabic).CanRun, readiness.Check(VoiceStudyCapability.ReadAloudArabic).Tooltip);

        Guid board = Guid.NewGuid();
        var cards = new[]
        {
            new CardContent(Guid.NewGuid(), board, CanvasItemType.Text, "Welcome", "This pad plans the spring release. We ship on the 12th of April.", new CanvasRect(0, 0, 260, 140)),
            new CardContent(Guid.NewGuid(), board, CanvasItemType.Text, "ملاحظة", "نراجع الخطة كل أسبوع مع الفريق.", new CanvasRect(320, 0, 260, 140)),
            new CardContent(Guid.NewGuid(), board, CanvasItemType.TaskList, "Release tasks", "[x] Freeze features\n[ ] Write release notes", new CanvasRect(0, 220, 260, 140)),
            new CardContent(Guid.NewGuid(), board, CanvasItemType.Secret, "Signing key", "secret", new CanvasRect(320, 220, 260, 140)),
            new CardContent(Guid.NewGuid(), board, CanvasItemType.Code, "Version bump", "def bump(version):\n    return version + 1\n", new CanvasRect(0, 440, 260, 140), "python")
        };

        TourPlan plan = TourPlanner.Build(cards, new TourOptions(RightToLeft: false));
        Assert.Equal(4, plan.Stops.Count);
        Assert.Equal(SpokenLanguage.Arabic, plan.Stops[1].Language);

        ISpatialAudioWorkflowPort tts = sp.GetRequiredService<ISpatialAudioWorkflowPort>();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        var clips = new List<TourAudioClip>();
        foreach (TourStop stop in plan.Stops)
        {
            AiResult<SpeechSynthesisResult> spoken = await tts.SynthesizeSpeechAsync(board, stop.SpokenText, stop.Language);
            Assert.True(spoken.IsSuccess, spoken.Message);
            Assert.True(spoken.Value!.DurationMs > 500, $"{stop.Title}: {spoken.Value.DurationMs} ms");
            string path = vault.ResolveAbsolutePath(spoken.Value.VaultRelativePath);
            clips.Add(new TourAudioClip(stop.Title, await File.ReadAllBytesAsync(path), stop.SpokenText));
            await vault.DeleteManagedFileAsync(spoken.Value.VaultRelativePath);
        }

        IPcmAudioCodecPort codec = sp.GetRequiredService<IPcmAudioCodecPort>();
        StitchedTourAudio stitched = TourAudioStitcher.Stitch(clips, codec);
        Assert.Equal(4, stitched.Chapters.Count);
        Assert.True(stitched.Duration > TimeSpan.FromSeconds(6));

        string outDir = Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_OUT") ?? Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        string wavPath = Path.Combine(outDir, "sample-tour.wav");
        await File.WriteAllBytesAsync(wavPath, stitched.ToWavWithChapters(codec));
        await File.WriteAllTextAsync(Path.Combine(outDir, "sample-tour.chapters.vtt"), stitched.ToChaptersVtt(sp.GetRequiredService<ISubtitleWriterPort>()));
        await File.WriteAllTextAsync(Path.Combine(outDir, "sample-tour.vtt"), stitched.ToSubtitlesVtt(sp.GetRequiredService<ISubtitleWriterPort>()));
        Assert.Equal(4, WavCues.Read(await File.ReadAllBytesAsync(wavPath)).Count);

        AiResult<string> mp3 = await sp.GetRequiredService<IAudioProcessingPort>().TranscodeAsync(wavPath, Path.Combine(outDir, "sample-tour-frames.mp3"), AudioExportFormat.Mp3);
        Assert.True(mp3.IsSuccess, mp3.Message);
    }

    [Theory]
    [InlineData("en", "The numbers are 7, 8, 9 and 12.", new[] { "7|seven", "8|eight", "9|nine", "12|twelve" })]
    [InlineData("ar", "لدينا 7 كتب و 9 أقلام.", new[] { "7|سبع", "9|تسع" })]
    public async Task RealVoices_SayNumbers(string language, string text, string[] heard)
    {
        if (string.IsNullOrWhiteSpace(_modelsDir))
        {
            return;
        }

        await using ServiceProvider sp = await BuildAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        DiscoveredIdrakModel whisper = sp.GetRequiredService<IdrakModelLocator>().DiscoverInstalledModels().First(m => m.Path.Contains("whisper-base", StringComparison.OrdinalIgnoreCase));
        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(Maswadda.Application.Ai.AiModelSlot.Speech), whisper.Path));

        AiResult<SpeechSynthesisResult> spoken = await sp.GetRequiredService<ISpatialAudioWorkflowPort>().SynthesizeSpeechAsync(Guid.NewGuid(), text, language);
        Assert.True(spoken.IsSuccess, spoken.Message);
        AiResult<string> transcript = await sp.GetRequiredService<IAudioTranscriptionPort>()
            .TranscribeAsync(sp.GetRequiredService<IVaultStorageService>().ResolveAbsolutePath(spoken.Value!.VaultRelativePath));

        Assert.True(transcript.IsSuccess, transcript.Message);
        Assert.All(heard, words => Assert.True(words.Split('|').Any(w => transcript.Value!.Contains(w, StringComparison.OrdinalIgnoreCase)), $"{words} not heard in: {transcript.Value}"));
    }

    [Fact]
    public async Task RealVoices_ReadAloud_InPieces_IntoSilentSpeakers_AlsoWhileAClipIsMade()
    {
        if (string.IsNullOrWhiteSpace(_modelsDir))
        {
            return;
        }

        using var speakers = new SilentSpeakers();
        await using ServiceProvider sp = await BuildAsync();
        IReadAloudPort reader = sp.GetRequiredService<IReadAloudPort>();
        ISpatialAudioWorkflowPort tts = sp.GetRequiredService<ISpatialAudioWorkflowPort>();
        const string english = "This pad plans the spring release, and every card on it names one task with its owner and its date. "
            + "We ship on the twelfth of April, after the last review of the release notes with the whole team. Then we rest for a week.";

        // The quiz can read while the tour prepares a clip with the same loaded voice.
        Task<AiResult<SpeechSynthesisResult>> clip = tts.SynthesizeSpeechAsync(Guid.NewGuid(), english, "en");
        AiResult<string> read = await reader.SpeakAsync(english, "en");
        AiResult<string> arabic = await reader.SpeakAsync("نراجع الخطة كل أسبوع مع الفريق.", "ar");

        Assert.True((await clip).IsSuccess, (await clip).Message);
        Assert.True(read.IsSuccess, read.Message);
        Assert.Equal("facebook/mms-tts-eng", read.Value);
        Assert.Equal("facebook/mms-tts-ara", arabic.Value);
        SilentSpeakers.Output[] outputs = [.. speakers.Opened];
        Assert.Equal(2, outputs.Length);
        Assert.True(outputs[0].Blocks.Count > 1, $"{outputs[0].Blocks.Count} piece(s)");
        Assert.All(outputs, o => Assert.True(o.Drained));
        Assert.All(outputs, o => Assert.Contains(o.Blocks, b => b.Duration > TimeSpan.FromSeconds(1) && b.Samples.Max() > 0.05f));
        Assert.InRange(outputs[0].Blocks.Sum(b => b.Duration.TotalMilliseconds), (await clip).Value!.DurationMs * 0.7, (await clip).Value!.DurationMs * 1.3);
    }

    [Fact]
    public async Task RealEmbeddings_SeparateRightFromWrongAnswers_InEnglishAndArabic()
    {
        if (string.IsNullOrWhiteSpace(_modelsDir))
        {
            return;
        }

        await using ServiceProvider sp = await BuildAsync();
        FlashcardDeckService deck = sp.GetRequiredService<FlashcardDeckService>();

        var english = new Flashcard("en", Guid.NewGuid(), Guid.NewGuid(), "Why is the sky blue?", "Sunlight is scattered by air molecules (Rayleigh scattering)", "en", FlashcardOrigin.QuestionAnswer);
        AnswerScore right = await deck.ScoreAsync(english, "because air molecules scatter the sunlight", useJudge: false);
        AnswerScore wrong = await deck.ScoreAsync(english, "because the ocean reflects onto it", useJudge: false);
        Assert.NotNull(right.Similarity);
        Assert.True(right.Similarity > wrong.Similarity, $"right {right.Similarity:0.00} vs wrong {wrong.Similarity:0.00}");
        Assert.NotEqual(AnswerVerdict.Incorrect, right.Verdict);
        Assert.Equal(AnswerVerdict.Incorrect, wrong.Verdict);

        var arabic = new Flashcard("ar", Guid.NewGuid(), Guid.NewGuid(), "ما عاصمة مصر؟", "القاهرة", "ar", FlashcardOrigin.QuestionAnswer);
        AnswerScore arRight = await deck.ScoreAsync(arabic, "القاهره", useJudge: false);
        AnswerScore arWrong = await deck.ScoreAsync(arabic, "باريس", useJudge: false);
        Assert.Equal(AnswerVerdict.Correct, arRight.Verdict);
        Assert.Equal(AnswerVerdict.Incorrect, arWrong.Verdict);
    }
}
