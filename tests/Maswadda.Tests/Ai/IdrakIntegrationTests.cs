using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Maswadda.Tests.Ai;

[Trait("Category", "Ai")]
public sealed class IdrakIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _modelsDir;
    private readonly MaswaddaStorageOptions _storageOptions;

    public IdrakIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaIdrakTests_{Guid.NewGuid():N}");
        _modelsDir = Path.Combine(_tempRoot, "EmptyModels");
        Directory.CreateDirectory(_modelsDir);

        _storageOptions = new MaswaddaStorageOptions
        {
            DataDirectory = Path.Combine(_tempRoot, "Data")
        };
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
    public async Task AddMaswaddaIdrakAi_OverridesNoOpAiPorts()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();

        Assert.IsType<IdrakCapabilitiesService>(sp.GetRequiredService<IAiCapabilities>());
        Assert.IsType<IdrakTextAssistant>(sp.GetRequiredService<IAiTextAssistant>());
        Assert.IsType<IdrakAudioTranscriptionService>(sp.GetRequiredService<IAudioTranscriptionPort>());
        Assert.IsType<IdrakVisionOcrService>(sp.GetRequiredService<IVisionOcrPort>());
        Assert.IsType<Maswadda.Ai.Idrak.Search.IdrakHybridSearchService>(sp.GetRequiredService<ISemanticSearchPort>());
        Assert.IsType<IdrakTextAssistant>(sp.GetRequiredService<IFillInTheMiddlePort>());
        Assert.IsType<IdrakTextAssistant>(sp.GetRequiredService<IBulletSuggestionPort>());
        Assert.IsType<IdrakScratchpadToCodePipeline>(sp.GetRequiredService<IScratchpadToCodePipeline>());
        Assert.IsType<IdrakMcpToolHubService>(sp.GetRequiredService<IMcpToolHubPort>());
        Assert.IsType<IdrakModelCatalogService>(sp.GetRequiredService<IIdrakModelCatalogPort>());
    }

    [Fact]
    public async Task IdrakPorts_WhenAiDisabledOrNoModelsInstalled_FailGracefullyWithoutThrowing()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISettingsService settingsService = sp.GetRequiredService<ISettingsService>();
        IAiCapabilities capabilities = sp.GetRequiredService<IAiCapabilities>();
        IAiTextAssistant textAssistant = sp.GetRequiredService<IAiTextAssistant>();
        IFillInTheMiddlePort fimPort = sp.GetRequiredService<IFillInTheMiddlePort>();
        IBulletSuggestionPort bulletPort = sp.GetRequiredService<IBulletSuggestionPort>();
        IAudioTranscriptionPort audioPort = sp.GetRequiredService<IAudioTranscriptionPort>();
        IVisionOcrPort visionPort = sp.GetRequiredService<IVisionOcrPort>();
        IScratchpadToCodePipeline pipeline = sp.GetRequiredService<IScratchpadToCodePipeline>();

        string sampleImage = Path.Combine(_tempRoot, "sample.png");
        string sampleAudio = Path.Combine(_tempRoot, "sample.wav");
        await File.WriteAllBytesAsync(sampleImage, [137, 80, 78, 71, 13, 10, 26, 10]);
        await File.WriteAllBytesAsync(sampleAudio, [82, 73, 70, 70, 0, 0, 0, 0]);

        Guid boardId = Guid.NewGuid();
        Guid[] itemIds = [Guid.NewGuid()];

        // Case 1: AI disabled
        await settingsService.SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = false,
            IdrakModelsDirectory = _modelsDir
        });
        Assert.False(capabilities.IsConfigured);
        await AssertAllFailGracefullyAsync();

        // Case 2: AI enabled, but empty models directory (no models installed)
        await settingsService.SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            IdrakModelsDirectory = _modelsDir
        });
        Assert.False(capabilities.IsConfigured);
        await AssertAllFailGracefullyAsync();

        async Task AssertAllFailGracefullyAsync()
        {
            AiResult<string> sum = await textAssistant.SummarizeAsync(["First note", "Second note"]);
            Assert.False(sum.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(sum.Message));

            AiResult<string> fim = await fimPort.CompleteMiddleAsync("int x = ", ";", "csharp");
            Assert.False(fim.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(fim.Message));

            AiResult<IReadOnlyList<string>> bullets = await bulletPort.SuggestBulletsAsync("Architecture notes");
            Assert.False(bullets.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(bullets.Message));

            AiResult<string> transcript = await audioPort.TranscribeAsync(sampleAudio);
            Assert.False(transcript.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(transcript.Message));

            AiResult<string> ocr = await visionPort.ExtractTextOrDescribeAsync(sampleImage);
            Assert.False(ocr.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(ocr.Message));

            AiResult<CodingIdeaPipelineResult> codeResult = await pipeline.ConvertBoardSelectionAsync(
                boardId,
                itemIds,
                CodingIdeaOutputKind.CopyableCode,
                "C#");
            Assert.False(codeResult.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(codeResult.Message));
        }
    }

    [Fact]
    public async Task IdrakDeviceResolver_ResolvesCpuSafely()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IdrakDeviceResolver resolver = sp.GetRequiredService<IdrakDeviceResolver>();

        Device cpu = resolver.Resolve(IdrakComputeDevice.Cpu);
        Assert.Equal(Device.Cpu, cpu);
        Assert.Equal(DeviceType.Cpu, cpu.Type);

        Device current = resolver.ResolveCurrent();
        Assert.False(string.IsNullOrWhiteSpace(current.ToString()));
    }

    [Fact]
    public async Task IdrakSemanticSearchService_IndexesAndQueriesBoardUsingFallbackEmbedderAndBm25()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISettingsService settingsService = sp.GetRequiredService<ISettingsService>();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        ISemanticSearchPort semanticSearch = sp.GetRequiredService<ISemanticSearchPort>();

        await settingsService.SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            EnableLocalRagSearch = true,
            IdrakModelsDirectory = _modelsDir
        });

        Board board = await workspace.CreateBoardAsync("Idrak Search Board");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        CanvasItem ocrCard = CanvasItem.Create(
            board.Id,
            CanvasItemType.Text,
            "Arabic OCR pipeline",
            CanvasRect.Create(0, 0, 280, 170),
            StorageMode.Inline,
            now,
            textContent: "Extract Arabic text from scanned diagrams and images.");

        CanvasItem voiceCard = CanvasItem.Create(
            board.Id,
            CanvasItemType.Audio,
            "Voice note recording",
            CanvasRect.Create(320, 0, 300, 128),
            StorageMode.Inline,
            now,
            textContent: "Microphone capture WAV buffer.");

        await itemRepo.SaveBatchAsync([ocrCard, voiceCard]);

        await semanticSearch.IndexBoardAsync(board.Id);
        IReadOnlyList<Guid> hits = await semanticSearch.QuerySimilarItemsAsync(board.Id, "Arabic OCR");

        Assert.NotEmpty(hits);
        Assert.Equal(ocrCard.Id, hits[0]);
    }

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
