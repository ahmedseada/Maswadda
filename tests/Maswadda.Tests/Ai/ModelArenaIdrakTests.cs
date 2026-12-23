using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Arena;
using Maswadda.Application.Arena;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.Application;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>The model arena's Idrak side (L4.10): registration, the locator honouring "Use this model", and real runs.</summary>
[Trait("Category", "Ai")]
public sealed class ModelArenaIdrakTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaArenaIdrak_{Guid.NewGuid():N}");

    public ModelArenaIdrakTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task AddMaswaddaIdrakAi_ReplacesTheArenaFallbacks()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        Assert.IsType<IdrakModelRunner>(sp.GetRequiredService<IModelRunner>());
        Assert.IsType<IdrakTextMetrics>(sp.GetRequiredService<ITextMetricsPort>());
        Assert.NotNull(sp.GetRequiredService<ModelArenaService>());
        Assert.NotNull(sp.GetRequiredService<ArenaModelBinding>());
    }

    [Fact]
    public async Task Runner_WhenAiIsOff_ExplainsHowToTurnItOn()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IModelRunner runner = sp.GetRequiredService<IModelRunner>();

        AiResult<IReadOnlyList<ArenaModelInfo>> models = await runner.ListModelsAsync(ArenaTaskKind.Transcription);
        Assert.False(models.IsSuccess);
        Assert.Contains("Settings", models.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Locator_UsesTheModelBoundWithUseThisModel_ForItsSlotOnly()
    {
        string models = Path.Combine(_tempRoot, "models");
        string tiny = FakeWhisper(models, "whisper-tiny");
        string baseModel = FakeWhisper(models, "whisper-base");
        var settings = new ModelArenaTests.MemorySettings();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        var locator = new IdrakModelLocator(settings, NullLogger<IdrakModelLocator>.Instance, new IdrakAiOptions { SearchIdrakCaches = false }, new FakeArchitectureCatalog());

        string automatic = locator.FindWhisperModel()!.Path; // the tier policy's own pick
        string other = ModelSlotBindings.SamePath(automatic, tiny) ? baseModel : tiny;

        await new ArenaModelBinding(settings).UseAsync(ArenaTaskKind.Transcription, other, Path.GetFileName(other));
        Assert.True(ModelSlotBindings.SamePath(other, locator.FindWhisperModel()!.Path));
        Assert.True(ModelSlotBindings.SamePath(other, locator.FindTinyWhisperModel()!.Path));
        Assert.Null(locator.FindChatModel()); // other slots are untouched

        // A bound model that is gone falls back to the automatic choice.
        Directory.Delete(other, recursive: true);
        locator.Invalidate();
        Assert.True(ModelSlotBindings.SamePath(automatic, locator.FindWhisperModel()!.Path));
    }

    [Fact]
    public async Task Resolve_IgnoresABoundModelAboveTheTier()
    {
        string models = Path.Combine(_tempRoot, "models-tier");
        string tiny = FakeWhisper(models, "whisper-tiny");
        string medium = Path.Combine(models, "whisper-medium");
        Directory.CreateDirectory(medium);
        File.WriteAllText(Path.Combine(medium, "config.json"), """{"architectures":["WhisperForConditionalGeneration"],"d_model":1024}""");
        File.WriteAllBytes(Path.Combine(medium, "model.safetensors"), [0, 0, 0, 0, 0, 0, 0, 0]);
        var settings = new ModelArenaTests.MemorySettings();
        await settings.SaveAsync(ModelSlotBindings.With(
            AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models }, ModelSlotBindings.Speech, medium));
        var locator = new IdrakModelLocator(settings, NullLogger<IdrakModelLocator>.Instance, new IdrakAiOptions { SearchIdrakCaches = false }, new FakeArchitectureCatalog());

        Assert.True(ModelSlotBindings.SamePath(tiny, locator.Resolve(Maswadda.Application.Ai.AiModelSlot.Speech).Chosen!.Path));
        Assert.True(ModelSlotBindings.SamePath(medium, locator.Resolve(Maswadda.Application.Ai.AiModelSlot.Speech, AiModelTier.Large).Chosen!.Path));
    }

    /// <summary>
    /// Real comparison on installed models, opt-in: set MASWADDA_ARENA_MODELS to a models folder (e.g. the Idrak cache with
    /// whisper-tiny and whisper-base) and MASWADDA_ARENA_AUDIO to a folder of noteN.wav files with noteN.txt transcripts.
    /// </summary>
    [Fact]
    public async Task RealModels_WhisperTinyVersusBase_WhenConfigured()
    {
        string? models = Environment.GetEnvironmentVariable("MASWADDA_ARENA_MODELS");
        string? audio = Environment.GetEnvironmentVariable("MASWADDA_ARENA_AUDIO");
        if (string.IsNullOrWhiteSpace(models) || string.IsNullOrWhiteSpace(audio) || !Directory.Exists(models) || !Directory.Exists(audio))
        {
            return;
        }

        await using ServiceProvider sp = await BuildProviderAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        ModelArenaService arena = sp.GetRequiredService<ModelArenaService>();

        AiResult<IReadOnlyList<ArenaCandidate>> candidates = await arena.GetCandidatesAsync(ArenaTaskKind.Transcription, AiModelTier.Tiny);
        Assert.True(candidates.IsSuccess, candidates.Message);
        foreach (ArenaCandidate c in candidates.Value!)
        {
            _output.WriteLine($"{c.Model.Name}: enabled={c.IsEnabled} params={c.Model.ParameterCount} needs={c.Model.EstimatedBytes} {c.DisabledReason}");
        }

        List<ArenaCandidate> whisper = [.. candidates.Value!.Where(c => c.IsEnabled && (c.Model.Name.Contains("whisper-tiny") || c.Model.Name.Contains("whisper-base")))];
        Assert.Equal(2, whisper.Count);

        var cards = new List<ArenaCard>();
        var links = new List<ArenaLink>();
        foreach (string wav in Directory.EnumerateFiles(audio, "note*.wav").Order())
        {
            var audioCard = new ArenaCard(Guid.NewGuid(), CanvasItemType.Audio, Path.GetFileNameWithoutExtension(wav), null, wav, null);
            var transcript = new ArenaCard(Guid.NewGuid(), CanvasItemType.Text, "Transcript", File.ReadAllText(Path.ChangeExtension(wav, ".txt")).Trim(), null, null);
            cards.Add(audioCard);
            cards.Add(transcript);
            links.Add(new ArenaLink(audioCard.Id, transcript.Id, null));
        }

        ArenaInputSet inputs = ArenaInputBuilder.Build(ArenaTaskKind.Transcription, [.. cards.Where(c => c.Type == CanvasItemType.Audio)], cards, links, new ArenaRunSettings());
        Assert.NotEmpty(inputs.Inputs);

        ArenaRunRecord run = await arena.RunAsync(new ArenaRunRequest(ArenaTaskKind.Transcription, whisper, inputs.Inputs, new ArenaRunSettings()));
        _output.WriteLine(ArenaMarkdownExporter.ToMarkdown(run));
        Assert.All(run.Outputs, o => Assert.True(o.Succeeded, o.Error));
        Assert.All(run.Outputs, o => Assert.True(o.Metrics.ContainsKey(ArenaMetricNames.WordErrorRate)));
        Assert.Equal(2, ArenaLeaderboard.Build(await arena.LoadRunsAsync(), ArenaTaskKind.Transcription).Count);
    }

    private static string FakeWhisper(string root, string name)
    {
        string folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "config.json"), """{"architectures":["WhisperForConditionalGeneration"],"d_model":384}""");
        File.WriteAllBytes(Path.Combine(folder, "model.safetensors"), [0, 0, 0, 0, 0, 0, 0, 0]);
        return folder;
    }

    private async Task<ServiceProvider> BuildProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
