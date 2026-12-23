using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class Level2ApplicationAndInfraTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _storageOptions;
    private readonly FakeDateTimeProvider _clock = new();

    public Level2ApplicationAndInfraTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL2AppTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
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
        }
    }

    [Fact]
    public void SpatialGraphService_BuildsAncestorChain_IgnoringReasoningEdgesAndCycles()
    {
        Guid boardId = Guid.NewGuid();
        CanvasItem root = CanvasItem.Create(boardId, CanvasItemType.Text, "Root Topic", CanvasRect.Create(0, 0, 220, 120), StorageMode.Inline, _clock.UtcNow, "Initial architectural question");
        CanvasItem reply = CanvasItem.Create(boardId, CanvasItemType.Text, "AI Reply: Root Topic", CanvasRect.Create(300, 0, 240, 140), StorageMode.Inline, _clock.UtcNow, "Consider event sourcing.");
        CanvasItem reasoning = CanvasItem.Create(boardId, CanvasItemType.Text, "Reasoning Trace", CanvasRect.Create(300, 180, 220, 90), StorageMode.Inline, _clock.UtcNow, "Internal chain of thought", isMinimal: true, isCollapsed: true);
        CanvasItem branchPrompt = CanvasItem.Create(boardId, CanvasItemType.Text, "Follow-up", CanvasRect.Create(600, 0, 240, 120), StorageMode.Inline, _clock.UtcNow, "Compare with CQRS.");

        CanvasConnection e1 = CanvasConnection.Create(boardId, root.Id, reply.Id, _clock.UtcNow, "Branch");
        CanvasConnection eReasoning = CanvasConnection.Create(boardId, reply.Id, reasoning.Id, _clock.UtcNow, "Reasoning", ConnectionStyle.Dashed);
        CanvasConnection e2 = CanvasConnection.Create(boardId, reply.Id, branchPrompt.Id, _clock.UtcNow, "Fork");
        // Introduce a cycle back to root to verify cycle guard.
        CanvasConnection eCycle = CanvasConnection.Create(boardId, branchPrompt.Id, root.Id, _clock.UtcNow, "Cycle");

        IReadOnlyList<ConversationTurnInput> chain = SpatialGraphService.BuildAncestorConversationChain(
            branchPrompt.Id,
            [root, reply, reasoning, branchPrompt],
            [e1, eReasoning, e2, eCycle]);

        Assert.Equal(3, chain.Count);
        Assert.Contains("Root Topic", chain[0].Content);
        Assert.Equal("assistant", chain[1].Role);
        Assert.Contains("event sourcing", chain[1].Content);
        Assert.Contains("Compare with CQRS", chain[2].Content);
    }

    [Fact]
    public void SpatialGraphService_ComputesRadialLayout_AndSplitsThinkTags()
    {
        var nodes = new List<MindMapNodeSpec>
        {
            new("root", "Architecture", "Core system"),
            new("c1", "Storage", "SQLite + Vault"),
            new("c2", "AI", "Local Idrak"),
            new("orphan", "Notes", "Standalone")
        };
        var edges = new List<MindMapEdgeSpec>
        {
            new("root", "c1", "uses"),
            new("root", "c2", "runs")
        };

        IReadOnlyDictionary<string, PositionedMindMapNode> layout =
            SpatialGraphService.ComputeMindMapLayout(500, 400, nodes, edges);

        Assert.Equal(4, layout.Count);
        Assert.Equal(500, layout["root"].X);
        Assert.Equal(400, layout["root"].Y);
        Assert.NotEqual(layout["c1"].X, layout["c2"].X);

        (string? reasoning, string answer) = SpatialGraphService.SplitReasoningTrace(
            "<think>Step 1: analyze.\nStep 2: verify.</think>\nFinal answer here.");
        Assert.Equal("Step 1: analyze.\nStep 2: verify.", reasoning);
        Assert.Equal("Final answer here.", answer);
    }

    [Fact]
    public async Task NoOpAiServices_ReturnsNotConfiguredCleanly_ForAllLevel2Ports()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        var conv = sp.GetRequiredService<ISpatialConversationPort>();
        var vision = sp.GetRequiredService<ISpatialVisionWorkflowPort>();
        var raster = sp.GetRequiredService<IBoardRasterExportPort>();
        var audio = sp.GetRequiredService<ISpatialAudioWorkflowPort>();
        var batch = sp.GetRequiredService<IBatchEnrichmentQueuePort>();

        Assert.Equal(AiCapabilityStatus.NotConfigured, (await conv.GenerateMindMapGraphAsync("test")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await conv.GenerateBranchedReplyAsync([], "hi")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.ExtractInteractiveOcrLinesAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.RectifyPerspectiveAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.IsolateForegroundInkAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.DetectAndCropUiRegionsAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.CutoutSubjectMaskAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.ClassifyGridAndSymbolsAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.SamplePaletteHarmonyAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await vision.NormalizeScanLightingAsync("a.png")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await raster.RasterizeBoardAsync([], [], new BoardRasterExportOptions())).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await audio.SplitAudioBySilenceAsync(Guid.NewGuid(), "a.wav")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await audio.TranscribeWithTimestampsAsync("a.wav")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await audio.GenerateSubtitlesAsync("a.wav")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await audio.SynthesizeSpeechAsync(Guid.NewGuid(), "hello")).Status);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await audio.AlignAudioToScriptAsync("a.wav", "hello")).Status);

        batch.EnqueueItems([new BatchEnrichItemRequest(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Text, null, "hi", "T")]);
        await batch.FlushAsync();
        Assert.False(batch.CurrentProgress.IsRunning);
    }

    [Fact]
    public async Task AppSettings_Level2Preferences_PersistAcrossSqliteRoundTrip()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        AppSettings updated = AppSettings.Default with
        {
            EnableThinkingReasoningCards = false,
            EnableBatchDropEnrichment = false,
            LiveDictationStepSeconds = 1.5,
            LiveDictationSilenceSeconds = 2.0,
            SilenceSplitMinSilenceSeconds = 0.85,
            DefaultStudySheetPaperStyle = StudySheetPaperStyle.Archive
        };

        await settings.SaveAsync(updated);
        AppSettings loaded = await settings.LoadAsync();

        Assert.False(loaded.EnableThinkingReasoningCards);
        Assert.False(loaded.EnableBatchDropEnrichment);
        Assert.Equal(1.5, loaded.LiveDictationStepSeconds);
        Assert.Equal(2.0, loaded.LiveDictationSilenceSeconds);
        Assert.Equal(0.85, loaded.SilenceSplitMinSilenceSeconds);
        Assert.Equal(StudySheetPaperStyle.Archive, loaded.DefaultStudySheetPaperStyle);
    }
}
