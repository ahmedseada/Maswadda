using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class Level2PresentationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _storageOptions;
    private readonly FakeDateTimeProvider _clock = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeShellLauncher _shellLauncher = new();

    public Level2PresentationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL2PresTests_{Guid.NewGuid():N}");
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
    public async Task BoardAndWorkbenchViewModels_ExecuteMindMap_BranchingThinkCards_Vision_And_AudioWorkflows()
    {
        await using ServiceProvider sp = await BuildStorageProviderAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, EnableThinkingReasoningCards = true });

        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        SynchronousBus bus = new();

        FakeLevel2AiDouble fakeAi = new();
        NotificationCenterViewModel notifications = new(bus, _clipboard, _clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        QuickPreviewResolver resolver = new(vault);

        using QuickPreviewViewModel preview = new(resolver, _shellLauncher, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance, null, fakeAi, fakeAi, ops);
        using BoardViewModel boardVm = new(
            workspace,
            capture,
            selection,
            vault,
            _shellLauncher,
            _clock,
            settings,
            ops,
            bus,
            notifications,
            preview,
            NullLogger<BoardViewModel>.Instance,
            spatialConversation: fakeAi,
            spatialVision: fakeAi,
            spatialAudio: fakeAi,
            batchEnrichment: fakeAi);

        Board board = await workspace.CreateBoardAsync("L2 Spatial Board");
        string imgFile = Path.Combine(_tempRoot, "card.png");
        string wavFile = Path.Combine(_tempRoot, "voice.wav");
        await File.WriteAllBytesAsync(imgFile, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        await File.WriteAllBytesAsync(wavFile, [0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4]);

        CanvasItem rootText = CanvasItem.Create(board.Id, CanvasItemType.Text, "Topic Root", CanvasRect.Create(0, 0, 260, 150), StorageMode.Inline, _clock.UtcNow, "Explain local KV cache");
        CanvasItem imgCard = CanvasItem.Create(board.Id, CanvasItemType.Image, "Whiteboard", CanvasRect.Create(400, 0, 260, 180), StorageMode.ExternalLinked, _clock.UtcNow, filePath: imgFile);
        CanvasItem audCard = CanvasItem.Create(board.Id, CanvasItemType.Audio, "Meeting Audio", CanvasRect.Create(0, 300, 260, 140), StorageMode.ExternalLinked, _clock.UtcNow, filePath: wavFile);
        await itemRepo.SaveBatchAsync([rootText, imgCard, audCard]);

        BoardSnapshot? snap = await workspace.LoadBoardAsync(board.Id);
        Assert.NotNull(snap);
        boardVm.LoadSnapshot(snap);

        // L2.01: Prompt-to-Spatial-Mind-Map via AiWorkbenchViewModel
        SettingsViewModel settingsVm = new(settings, fakeAi, _shellLauncher, bus, notifications, NullLogger<SettingsViewModel>.Instance);
        using AiWorkbenchViewModel wbVm = new(settings, fakeAi, ops, _clipboard, bus, notifications, boardVm, settingsVm, NullLogger<AiWorkbenchViewModel>.Instance, spatialConversation: fakeAi, spatialAudio: fakeAi);
        wbVm.MindMapPromptInput = "Local AI Canvas";
        await ((AsyncRelayCommand)wbVm.GenerateMindMapCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Mind Root");
        Assert.Contains(boardVm.Connections, c => c.Label == "includes");

        // L2.02 + L2.03: Branching conversation + collapsed minimal Reasoning Trace child card with dashed edge
        CanvasItemViewModel rootVm = boardVm.Items.Single(i => i.Id == rootText.Id);
        boardVm.SelectItem(rootVm, additive: false);
        await ((AsyncRelayCommand)boardVm.BranchConversationFromPrimaryCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "AI Reply: Topic Root");
        CanvasItemViewModel reasoningVm = boardVm.Items.Single(i => i.Title == "Reasoning Trace");
        Assert.True(reasoningVm.IsCollapsed);
        Assert.True(reasoningVm.IsMinimal);
        Assert.Contains(boardVm.Connections, c => c.Target.Id == reasoningVm.Id && c.Style == ConnectionStyle.Dashed && c.Label == "Reasoning");

        // L2.05–L2.11: Spatial Image Workflows
        CanvasItemViewModel imgVm = boardVm.Items.Single(i => i.Id == imgCard.Id);
        boardVm.SelectItem(imgVm, additive: false);
        await ((AsyncRelayCommand)boardVm.RectifyPrimaryImageCommand).ExecuteAsync(null);
        Assert.Equal(StorageMode.VaultManaged, imgVm.StorageMode);

        await ((AsyncRelayCommand)boardVm.IsolatePrimaryInkCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Ink: Whiteboard");

        boardVm.SelectItem(imgVm, additive: false); // each workflow selects the card it creates
        await ((AsyncRelayCommand)boardVm.SplitPrimaryImageRegionsCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Chart Panel");

        boardVm.SelectItem(imgVm, additive: false); // each workflow selects the card it creates
        await ((AsyncRelayCommand)boardVm.CutoutPrimarySubjectCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Cutout: Whiteboard");

        boardVm.SelectItem(imgVm, additive: false); // each workflow selects the card it creates
        await ((AsyncRelayCommand)boardVm.ClassifyPrimaryImageGridCommand).ExecuteAsync(null);
        CanvasItemViewModel gridCard = boardVm.Items.Single(i => i.Title == "Grid: Whiteboard");
        Assert.Equal(CanvasItemType.TaskList, gridCard.ItemType);

        boardVm.SelectItem(imgVm, additive: false); // each workflow selects the card it creates
        await ((AsyncRelayCommand)boardVm.ApplyPrimaryImagePaletteCommand).ExecuteAsync(null);
        Assert.Equal("#7C3AED", imgVm.AccentColor);

        boardVm.SelectItem(imgVm, additive: false); // each workflow selects the card it creates
        await ((AsyncRelayCommand)boardVm.NormalizePrimaryScanCommand).ExecuteAsync(null);
        Assert.Equal(StorageMode.VaultManaged, imgVm.StorageMode);

        // L2.15 & L2.18: Split Audio by Silence & Neural TTS
        CanvasItemViewModel audVm = boardVm.Items.Single(i => i.Id == audCard.Id);
        boardVm.SelectItem(audVm, additive: false);
        await ((AsyncRelayCommand)boardVm.SplitPrimaryAudioBySilenceCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Meeting Audio • Part 1");
        Assert.Contains(boardVm.Items, i => i.Title == "Meeting Audio • Part 2");

        boardVm.SelectItem(rootVm, additive: false);
        await ((AsyncRelayCommand)boardVm.SynthesizeSpeechFromPrimaryCommand).ExecuteAsync(null);
        Assert.Contains(boardVm.Items, i => i.Title == "Voice: Topic Root" && i.ItemType == CanvasItemType.Audio);

        // L2.14: Live Microphone Streaming Dictation -> Auto-Spawned Cards
        await wbVm.RunLiveDictationStreamAsync(GenerateDictationUpdates());
        Assert.Contains(boardVm.Items, i => i.TextContent == "First thought finished");
        Assert.Contains(boardVm.Items, i => i.TextContent == "Second thought");

        // L2.21: Dropping 3+ text-bearing files (image, PDF, audio) enqueues them; plain text files are not queued
        string t1 = Path.Combine(_tempRoot, "t1.txt");
        string t2 = Path.Combine(_tempRoot, "t2.txt");
        string t3 = Path.Combine(_tempRoot, "t3.txt");
        await File.WriteAllTextAsync(t1, "one");
        await File.WriteAllTextAsync(t2, "two");
        await File.WriteAllTextAsync(t3, "three");
        await boardVm.ImportFilesAtAsync([t1, t2, t3], 100, 100);
        Assert.Equal(0, fakeAi.EnqueuedBatchCount);

        string d1 = Path.Combine(_tempRoot, "d1.png");
        string d2 = Path.Combine(_tempRoot, "d2.pdf");
        string d3 = Path.Combine(_tempRoot, "d3.wav");
        await File.WriteAllBytesAsync(d1, [0x89, 0x50, 0x4E, 0x47, 9]);
        await File.WriteAllBytesAsync(d2, [0x25, 0x50, 0x44, 0x46, 9]);
        await File.WriteAllBytesAsync(d3, [0x52, 0x49, 0x46, 0x46, 9]);
        await boardVm.ImportFilesAtAsync([d1, d2, d3], 100, 400);
        Assert.Equal(3, fakeAi.EnqueuedBatchCount);
    }

    [Fact]
    public async Task QuickPreview_Settings_And_MainViewModel_IntegrateInteractiveOcr_Subtitles_Alignment_And_StudySheet()
    {
        await using ServiceProvider sp = await BuildStorageProviderAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true });

        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        SynchronousBus bus = new();

        FakeLevel2AiDouble fakeAi = new();
        NotificationCenterViewModel notifications = new(bus, _clipboard, _clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        QuickPreviewResolver resolver = new(vault);

        using QuickPreviewViewModel previewVm = new(resolver, _shellLauncher, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance, null, fakeAi, fakeAi, ops);
        using BoardViewModel boardVm = new(workspace, capture, selection, vault, _shellLauncher, _clock, settings, ops, bus, notifications, previewVm, NullLogger<BoardViewModel>.Instance);
        SettingsViewModel settingsVm = new(settings, fakeAi, _shellLauncher, bus, notifications, NullLogger<SettingsViewModel>.Instance);
        using OperationsProgressViewModel opsVm = new(bus, ops, NullLogger<OperationsProgressViewModel>.Instance);
        using AiWorkbenchViewModel wbVm = new(settings, fakeAi, ops, _clipboard, bus, notifications, boardVm, settingsVm, NullLogger<AiWorkbenchViewModel>.Instance);
        using MainViewModel mainVm = new(workspace, vault, new FakeAudioRecorder(), _shellLauncher, settings, fakeAi, ops, bus, boardVm, previewVm, notifications, opsVm, settingsVm, wbVm, NullLogger<MainViewModel>.Instance, boardRasterizer: fakeAi);

        Board board = await workspace.CreateBoardAsync("Preview Board");
        string imgPath = Path.Combine(_tempRoot, "doc.png");
        string wavPath = Path.Combine(_tempRoot, "talk.wav");
        // A real 1x1 PNG: the preview decodes it in the background, and a corrupt one would flip it out of image mode.
        await File.WriteAllBytesAsync(imgPath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        await File.WriteAllBytesAsync(wavPath, [0x52, 0x49, 0x46, 0x46]);

        CanvasItem img = CanvasItem.Create(board.Id, CanvasItemType.Image, "Scan", CanvasRect.Create(0, 0, 240, 180), StorageMode.ExternalLinked, _clock.UtcNow, filePath: imgPath);
        CanvasItem aud = CanvasItem.Create(board.Id, CanvasItemType.Audio, "Talk", CanvasRect.Create(300, 0, 240, 140), StorageMode.ExternalLinked, _clock.UtcNow, filePath: wavPath);
        await itemRepo.SaveBatchAsync([img, aud]);

        BoardSnapshot? snap = await workspace.LoadBoardAsync(board.Id);
        Assert.NotNull(snap);
        boardVm.LoadSnapshot(snap);

        // L2.04: Interactive OCR overlay + click line to spawn Text card via MainViewModel
        CanvasItemViewModel imgVm = boardVm.Items.Single(i => i.Id == img.Id);

        // Background decodes (card thumbnail, then the preview image) finish before the OCR step, so thread timing
        // under a busy parallel test run cannot flip the preview out of image mode.
        await WaitUntilAsync(() => !imgVm.IsThumbnailLoading);
        previewVm.Open(imgVm);
        await WaitUntilAsync(() => previewVm.PreviewImage is not null || !previewVm.IsImagePreview);
        Assert.True(previewVm.IsImagePreview);
        await ((AsyncRelayCommand)previewVm.DetectOcrLinesCommand).ExecuteAsync(null);
        Assert.True(previewVm.HasOcrOverlayLines);
        previewVm.SpawnCardFromOcrLineCommand.Execute(previewVm.OcrOverlayLines[0]);

        // The spawn runs through an async event handler that awaits the database: wait for the card instead of racing it.
        await WaitUntilAsync(() => boardVm.Items.Any(i => i.TextContent == "خط عربي تفاعلي"));

        Assert.Contains(boardVm.Items, i => i.TextContent == "خط عربي تفاعلي" && i.Direction == FlowDirection.RightToLeft);

        // L2.16, L2.17, L2.19: Timestamped scrubber, .vtt subtitles, and forced word highlighter
        CanvasItemViewModel audVm = boardVm.Items.Single(i => i.Id == aud.Id);
        previewVm.Open(audVm);
        await ((AsyncRelayCommand)previewVm.LoadTimestampedTranscriptCommand).ExecuteAsync(null);
        Assert.True(previewVm.HasTranscriptSegments);

        double? seekedTo = null;
        previewVm.MediaSeekRequested += (_, s) => seekedTo = s;
        previewVm.SeekToSegmentCommand.Execute(previewVm.TranscriptSegments[0]);
        Assert.Equal(1.0, seekedTo);
        Assert.Equal("Segment one", previewVm.ActiveSubtitleText);

        await ((AsyncRelayCommand<string>)previewVm.GenerateSubtitlesCommand).ExecuteAsync("vtt");
        Assert.Contains("WEBVTT", previewVm.LastSubtitlesContent);

        previewVm.AlignmentScriptInput = "Hello Maswadda";
        await ((AsyncRelayCommand)previewVm.AlignScriptCommand).ExecuteAsync(null);
        Assert.Equal(2, previewVm.AlignedWords.Count);
        previewVm.MediaPositionSeconds = 0.6;
        Assert.True(previewVm.AlignedWords[1].IsActive);

        // L2.13: SettingsViewModel paper style + MainViewModel Study Sheet Export
        settingsVm.DefaultStudySheetPaperStyle = StudySheetPaperStyle.Lined;
        await ((AsyncRelayCommand)settingsVm.SaveCommand).ExecuteAsync(null);
        Assert.Equal(StudySheetPaperStyle.Lined, settings.Current.DefaultStudySheetPaperStyle);

        string exportPath = Path.Combine(_tempRoot, "study_sheet.png");
        bool exported = await mainVm.ExportStudySheetAsync(exportPath);
        Assert.True(exported);
        Assert.True(File.Exists(exportPath));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }
    }

    private static async IAsyncEnumerable<LiveDictationUpdate> GenerateDictationUpdates()
    {
        yield return new LiveDictationUpdate("First thought", "typing", false, null, 0.0, 0.5);
        await Task.Yield();
        yield return new LiveDictationUpdate("finished", string.Empty, true, "First thought finished", 0.0, 1.2);
        yield return new LiveDictationUpdate("Second thought", string.Empty, true, "Second thought", 1.5, 2.5);
    }

    private async Task<ServiceProvider> BuildStorageProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.AddSingleton<IClipboardPort>(_clipboard);
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    private sealed class SynchronousBus : IUiDeliveryBus
    {
        private readonly Dictionary<Type, List<Delegate>> _subs = [];

        public void Post<TMessage>(TMessage message) where TMessage : class => Dispatch(message);

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class
        {
            Dispatch(message);
            return Task.CompletedTask;
        }

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
        {
            uiAction();
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class
        {
            Type key = typeof(TMessage);
            if (!_subs.TryGetValue(key, out List<Delegate>? list))
            {
                list = [];
                _subs[key] = list;
            }

            list.Add(handler);
            return new Unsubscriber(list, handler);
        }

        private void Dispatch<TMessage>(TMessage message) where TMessage : class
        {
            if (_subs.TryGetValue(typeof(TMessage), out List<Delegate>? list))
            {
                foreach (Action<TMessage> h in list.OfType<Action<TMessage>>().ToArray())
                {
                    h(message);
                }
            }
        }

        private sealed class Unsubscriber(List<Delegate> list, Delegate handler) : IDisposable
        {
            public void Dispose() => list.Remove(handler);
        }
    }

    private sealed class FakeAudioRecorder : IAudioRecorderPort
    {
        public bool IsRecording => false;
        public Task StartRecordingAsync(string outputWavPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<long> StopRecordingAsync(CancellationToken ct = default) => Task.FromResult(0L);
    }

    private sealed class FakeLevel2AiDouble :
        IAiCapabilities,
        ISpatialConversationPort,
        ISpatialVisionWorkflowPort,
        IBoardRasterExportPort,
        ISpatialAudioWorkflowPort,
        IBatchEnrichmentQueuePort
    {
        public bool IsConfigured => true;
        public string ProviderName => "Fake Idrak L2";
        public int EnqueuedBatchCount { get; private set; }

        public Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(string prompt, int maxNodes = 8, CancellationToken ct = default) =>
            Task.FromResult(AiResult<MindMapGraphResult>.Ok(new MindMapGraphResult(
                [new MindMapNodeSpec("r", "Mind Root", "Root body"), new MindMapNodeSpec("c", "Child Node", "Child body")],
                [new MindMapEdgeSpec("r", "c", "includes")],
                false)));

        public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
            IReadOnlyList<ConversationTurnInput> ancestorHistory, string prompt, bool enableThinking = true, CancellationToken ct = default) =>
            Task.FromResult(AiResult<BranchedReplyResult>.Ok(new BranchedReplyResult("Branched AI Answer", "Step 1: check DAG.", 42.0)));

        public Task<AiResult<OcrLineOverlayResult>> ExtractInteractiveOcrLinesAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<OcrLineOverlayResult>.Ok(new OcrLineOverlayResult(
                400, 300, 0.0,
                [new DetectedOcrLine(1, 20, 20, 200, 30, "خط عربي تفاعلي", 0.95, true)],
                "خط عربي تفاعلي")));

        public Task<AiResult<byte[]>> RectifyPerspectiveAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([0x89, 0x50, 0x4E, 0x47, 1]));

        public Task<AiResult<byte[]>> IsolateForegroundInkAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([0x89, 0x50, 0x4E, 0x47, 2]));

        public Task<AiResult<IReadOnlyList<CroppedRegionResult>>> DetectAndCropUiRegionsAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<CroppedRegionResult>>.Ok(
                [new CroppedRegionResult("Chart Panel", 0.92, 10, 10, 180, 120, [0x89, 0x50, 0x4E, 0x47, 3])]));

        public Task<AiResult<byte[]>> CutoutSubjectMaskAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([0x89, 0x50, 0x4E, 0x47, 4]));

        public Task<AiResult<IReadOnlyList<ClassifiedGridSymbol>>> ClassifyGridAndSymbolsAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<ClassifiedGridSymbol>>.Ok(
                [new ClassifiedGridSymbol(1, 10, 10, 24, 24, "Checked Box", 0.91, true, true)]));

        public Task<AiResult<BoardPaletteHarmony>> SamplePaletteHarmonyAsync(string imagePath, bool darkSurface = false, CancellationToken ct = default) =>
            Task.FromResult(AiResult<BoardPaletteHarmony>.Ok(new BoardPaletteHarmony("#7C3AED", "#5B21B6", "#F5F3FF", "#DDD6FE", 7.2)));

        public Task<AiResult<byte[]>> NormalizeScanLightingAsync(string imagePath, bool darkModeTarget = false, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([0x89, 0x50, 0x4E, 0x47, 5]));

        public Task<AiResult<byte[]>> RasterizeBoardAsync(
            IReadOnlyList<BoardRasterCard> cards, IReadOnlyList<BoardRasterEdge> edges, BoardRasterExportOptions options, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([0x89, 0x50, 0x4E, 0x47, 6]));

        public async IAsyncEnumerable<LiveDictationUpdate> StreamLiveDictationAsync(
            IAsyncEnumerable<LiveAudioChunk> audioChunks, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public async IAsyncEnumerable<LiveDictationUpdate> StreamMicrophoneDictationAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(
            Guid boardId, string audioFilePath, double minSilenceSeconds = 0.6, double maxSegmentSeconds = 45.0, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Ok(
            [
                new SplitAudioSegmentResult(1, 0.0, 1.5, "split1.wav", 1200),
                new SplitAudioSegmentResult(2, 2.0, 1.5, "split2.wav", 1200)
            ]));

        public Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(string audioFilePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Ok(
            [
                new TimestampedTranscriptSegment(1, 1.0, 2.5, "Segment one")
            ]));

        public Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(
            string mediaFilePath, IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null, bool vtt = false, CancellationToken ct = default) =>
            Task.FromResult(AiResult<SubtitleExportResult>.Ok(new SubtitleExportResult("WebVTT", "WEBVTT\n\n00:00:01.000 --> 00:00:02.500\nSegment one\n", ".vtt")));

        public Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(
            Guid boardId, string text, string? languageHint = null, float rate = 1.0f, CancellationToken ct = default) =>
            Task.FromResult(AiResult<SpeechSynthesisResult>.Ok(new SpeechSynthesisResult("tts.wav", 1400, 24000, 22050)));

        public Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(string audioFilePath, string scriptText, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<AlignedScriptWord>>.Ok(
            [
                new AlignedScriptWord(0, "Hello", 0.0, 0.4, 0.9),
                new AlignedScriptWord(1, "Maswadda", 0.45, 0.9, 0.9)
            ]));

        public BatchEnrichProgressSnapshot CurrentProgress => new(0, EnqueuedBatchCount, 0, false);
        public event Action<BatchEnrichProgressSnapshot>? ProgressChanged { add { } remove { } }
        public event Action<BatchItemEnrichedEvent>? ItemEnriched { add { } remove { } }
        public void EnqueueItems(IEnumerable<BatchEnrichItemRequest> items) => EnqueuedBatchCount += items.Count();
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
