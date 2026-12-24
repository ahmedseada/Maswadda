using Idrak.Abstraction;
using Idrak.Abstraction.Data;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Maswadda.Tests.Ai;

[Trait("Category", "Ai")]
public sealed class Level1IdrakTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _modelsDir;
    private readonly MaswaddaStorageOptions _storageOptions;

    public Level1IdrakTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL1IdrakTests_{Guid.NewGuid():N}");
        _modelsDir = Path.Combine(_tempRoot, "EmptyModels");
        Directory.CreateDirectory(_modelsDir);
        _storageOptions = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (!Directory.Exists(_tempRoot))
        {
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task AddMaswaddaIdrakAi_OverridesAllLevel1Ports()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();

        Assert.IsType<IdrakTextAssistant>(sp.GetRequiredService<ICardLanguagePort>());
        Assert.IsType<IdrakTokenCounterService>(sp.GetRequiredService<ITokenCounterPort>());
        Assert.IsType<IdrakCardClassifierService>(sp.GetRequiredService<ICardClassifierPort>());
        Assert.IsType<IdrakImageService>(sp.GetRequiredService<IVaultImageCompactorPort>());
        Assert.IsType<IdrakImageService>(sp.GetRequiredService<IImageEnhancementPort>());
        Assert.IsType<IdrakAudioProcessingService>(sp.GetRequiredService<IAudioProcessingPort>());
        Assert.IsType<IdrakCodeSyntaxVerifier>(sp.GetRequiredService<ICodeSyntaxVerifierPort>());
        Assert.IsType<IdrakDeviceResolver>(sp.GetRequiredService<IComputeDeviceCatalogPort>());
        Assert.IsType<IdrakHardwareTelemetryService>(sp.GetRequiredService<IHardwareTelemetryPort>());
        Assert.IsType<IdrakModelHost>(sp.GetRequiredService<IModelLeaseManagerPort>());
    }

    [Fact]
    public async Task IdrakImageService_CompactsLargeImagesAndAppliesEnhancementPresets()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IVaultImageCompactorPort compactor = sp.GetRequiredService<IVaultImageCompactorPort>();
        IImageEnhancementPort enhancer = sp.GetRequiredService<IImageEnhancementPort>();

        // Create a real 640x480 RGB PNG via Idrak.Imaging.
        int w = 640, h = 480;
        float[] pixels = new float[3 * w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                pixels[idx] = (float)x / w;
                pixels[w * h + idx] = (float)y / h;
                pixels[2 * w * h + idx] = 0.5f;
            }
        }

        byte[] pngBytes = ImageEncoders.Get("png").Encode(new ImageData(pixels, 3, h, w));
        string sourcePng = Path.Combine(_tempRoot, "whiteboard.png");
        await File.WriteAllBytesAsync(sourcePng, pngBytes);

        // L1.08: Compact into vault JPEG with maxDimension 320
        AiResult<ImageCompactionResult> compactResult = await compactor.CompactImageAsync(Guid.NewGuid(), sourcePng, maxDimension: 320, jpegQuality: 75);
        Assert.True(compactResult.IsSuccess);
        Assert.NotNull(compactResult.Value);
        Assert.Equal(320, compactResult.Value.Width);
        Assert.Equal(240, compactResult.Value.Height);
        Assert.EndsWith(".jpg", compactResult.Value.NewVaultRelativePath, StringComparison.OrdinalIgnoreCase);

        // L1.09: Apply non-destructive enhancement presets
        foreach (ImageEnhancementPreset preset in Enum.GetValues<ImageEnhancementPreset>())
        {
            AiResult<byte[]> enhanced = await enhancer.ApplyEnhancementAsync(sourcePng, preset);
            Assert.True(enhanced.IsSuccess, $"Preset {preset} failed: {enhanced.Message}");
            Assert.NotNull(enhanced.Value);
            Assert.NotEmpty(enhanced.Value);
        }
    }

    [Fact]
    public async Task IdrakAudioProcessingService_Transcodes16kWavAndMp3AndCleansVoice()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IAudioProcessingPort audioService = sp.GetRequiredService<IAudioProcessingPort>();

        // Create a 0.5s 44.1 kHz stereo sine wave WAV using Idrak.Audio
        int sampleRate = 44100;
        int frames = sampleRate / 2;
        float[] samples = new float[2 * frames];
        for (int i = 0; i < frames; i++)
        {
            float v = 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / sampleRate);
            samples[i] = v;
            samples[frames + i] = v;
        }

        string inputWav = Path.Combine(_tempRoot, "input_44k.wav");
        using (FileStream fs = new(inputWav, FileMode.Create, FileAccess.Write))
        {
            new WavEncoder().Encode(new AudioData(samples, 2, sampleRate), fs, new AudioEncodeOptions { BitsPerSample = 16 });
        }

        // L1.10: Resample & transcode to 16kHz mono WAV
        string out16k = Path.Combine(_tempRoot, "out_16k.wav");
        AiResult<string> wavResult = await audioService.TranscodeAsync(inputWav, out16k, AudioExportFormat.Wav16kMono);
        Assert.True(wavResult.IsSuccess, wavResult.Message);
        AudioData decoded16k = AudioCodecs.Decode(out16k);
        Assert.Equal(16000, decoded16k.SampleRate);
        Assert.Equal(1, decoded16k.Channels);

        // L1.10: Export MP3
        string outMp3 = Path.Combine(_tempRoot, "out.mp3");
        AiResult<string> mp3Result = await audioService.TranscodeAsync(inputWav, outMp3, AudioExportFormat.Mp3);
        Assert.True(mp3Result.IsSuccess, mp3Result.Message);
        Assert.True(new FileInfo(outMp3).Length > 100);

        // L1.11: Clean audio (falls back gracefully to built-in spectral cleaner if rnnoise.rnnn is absent)
        string outCleaned = Path.Combine(_tempRoot, "cleaned.wav");
        AiResult<string> cleanResult = await audioService.CleanVoiceAsync(inputWav, outCleaned, useRnNoiseIfAvailable: true);
        Assert.True(cleanResult.IsSuccess, cleanResult.Message);
        Assert.True(File.Exists(outCleaned));
    }

    [Fact]
    public async Task IdrakCodeSyntaxVerifier_ValidatesCSharpAndSuggestsUsings()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ICodeSyntaxVerifierPort verifier = sp.GetRequiredService<ICodeSyntaxVerifierPort>();

        CodeSyntaxCheckResult valid = verifier.VerifyCSharpSyntax("public int Add(int a, int b) => a + b;");
        Assert.True(valid.IsValid);
        Assert.Equal(0, valid.ErrorCount);

        CodeSyntaxCheckResult withMissingUsing = verifier.VerifyCSharpSyntax("var list = new List<string>();");
        Assert.True(withMissingUsing.IsValid);
        Assert.Contains("using System.Collections.Generic;", withMissingUsing.SuggestedUsings);

        CodeSyntaxCheckResult invalid = verifier.VerifyCSharpSyntax("public void Broken( { int x = ; }");
        Assert.False(invalid.IsValid);
        Assert.True(invalid.ErrorCount > 0);
        Assert.NotEmpty(invalid.Diagnostics);
    }

    [Fact]
    public async Task IdrakHardwareTelemetryAndDeviceCatalogAndLeases_OperateSafelyOnCpuOnly()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IComputeDeviceCatalogPort catalog = sp.GetRequiredService<IComputeDeviceCatalogPort>();
        IHardwareTelemetryPort telemetry = sp.GetRequiredService<IHardwareTelemetryPort>();
        IModelLeaseManagerPort leaseManager = sp.GetRequiredService<IModelLeaseManagerPort>();
        ITokenCounterPort tokenCounter = sp.GetRequiredService<ITokenCounterPort>();
        ICardLanguagePort languagePort = sp.GetRequiredService<ICardLanguagePort>();
        ICardClassifierPort classifierPort = sp.GetRequiredService<ICardClassifierPort>();
        IFillInTheMiddlePort fimPort = sp.GetRequiredService<IFillInTheMiddlePort>();

        // L1.13
        IReadOnlyList<DetectedComputeDevice> devices = catalog.GetDetectedDevices();
        Assert.Contains(devices, d => d.Kind == "cpu" && d.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(catalog.DescribeWorkloadDevice(IdrakWorkloadKind.Vision)));

        // L1.14
        HardwareTelemetrySnapshot? observed = null;
        telemetry.SnapshotChanged += snap => observed = snap;
        telemetry.RecordGenerationMetrics(38.4, "test-model");
        Assert.NotNull(observed);
        Assert.Equal(38.4, observed.LastTokensPerSecond, precision: 1);

        // L1.15
        Assert.Empty(leaseManager.GetLoadedModels());
        Assert.Equal(0, await leaseManager.UnloadIdleModelsAsync());
        await leaseManager.UnloadAllModelsAsync();

        // L1.06 fallback when no models installed
        TokenBudgetEstimate est = tokenCounter.EstimateTokens(["مرحبا", "Hello World"]);
        Assert.True(est.TokenCount > 0);
        Assert.False(est.IsExactTokenizer);

        // L1.01, L1.03, L1.05, L1.07 graceful failure with no local models
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = _modelsDir });

        Assert.False((await fimPort.CompleteMiddleAsync("a", "b", "cs", [new FimContextSnippet("n", "int x;")], useKeepCache: true)).IsSuccess);
        Assert.False((await languagePort.TranslateAsync("Hello")).IsSuccess);
        Assert.False((await languagePort.CondenseTitleAsync("Paragraph")).IsSuccess);
        Assert.False((await languagePort.RewriteWithPresetAsync("Paragraph", CardRewritePreset.FormalArabic)).IsSuccess);
        // Auto-tag needs a chat model too: keywords no longer answer in its place.
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await classifierPort.ClassifyCardAsync("Task", "Ship release")).Status);
    }

    [Theory]
    [InlineData("""{"category":"risk","reason":"Supplier may be late"}""", CardSemanticCategory.Risk, "Supplier may be late")]
    [InlineData("""```json {"category":"Task"} ```""", CardSemanticCategory.Task, "Chosen by the model")]
    public void AutoTag_UsesTheCategoryTheModelChose(string raw, CardSemanticCategory category, string reason)
    {
        CardClassificationResult? tag = IdrakCardClassifierService.ParseClassification(raw);
        Assert.Equal((category, reason), (tag!.Category, tag.Reason));
    }

    [Theory]
    [InlineData("This is a task, a risk and a decision.")]
    [InlineData("""{"category":"Recipe"}""")]
    [InlineData("""{"category":"99"}""")]
    [InlineData("""{"reason":"todo"}""")]
    [InlineData("")]
    public void AutoTag_NeverGuesses_WhenTheModelNamesNoCategory(string raw) =>
        Assert.Null(IdrakCardClassifierService.ParseClassification(raw));

    private async Task<ServiceProvider> BuildInitializedProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);

        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
