using System.Windows;
using Maswadda.App.Elements;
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
public sealed class Level1PresentationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _storageOptions;
    private readonly FakeDateTimeProvider _clock = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeShellLauncher _shellLauncher = new();

    public Level1PresentationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL1PresTests_{Guid.NewGuid():N}");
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

        for (int attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 39) // the picture is still being read
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task BoardViewModel_TokenBudget_SyntaxCheck_Translate_AutoTitle_Rewrite_Classify_And_NeighborFim()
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

        NotificationCenterViewModel notifications = new(bus, _clipboard, _clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        QuickPreviewResolver resolver = new(vault);
        using QuickPreviewViewModel preview = new(resolver, _shellLauncher, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);

        FakeLevel1AiDouble fakeAi = new();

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
            fimPort: fakeAi,
            cardLanguage: fakeAi,
            tokenCounter: fakeAi,
            cardClassifier: fakeAi,
            codeSyntaxVerifier: fakeAi);

        Board board = await workspace.CreateBoardAsync("L1 Board");
        CanvasItem note = CanvasItem.Create(board.Id, CanvasItemType.Text, "Draft Note", CanvasRect.Create(0, 0, 260, 150), StorageMode.Inline, _clock.UtcNow, "Hello local world");
        CanvasItem neighbor = CanvasItem.Create(board.Id, CanvasItemType.Code, "Helper", CanvasRect.Create(320, 0, 260, 150), StorageMode.Inline, _clock.UtcNow, "int Helper() => 7;", codeLanguage: "csharp");
        CanvasItem codeCard = CanvasItem.Create(board.Id, CanvasItemType.Code, "Main", CanvasRect.Create(0, 220, 280, 180), StorageMode.Inline, _clock.UtcNow, "int x = ;", codeLanguage: "csharp");
        await itemRepo.SaveBatchAsync([note, neighbor, codeCard]);
        CanvasConnection link = CanvasConnection.Create(board.Id, neighbor.Id, codeCard.Id, _clock.UtcNow);
        await connRepo.SaveAsync(link);

        BoardSnapshot? snap = await workspace.LoadBoardAsync(board.Id);
        Assert.NotNull(snap);
        boardVm.LoadSnapshot(snap);

        // L1.06: Selection token budget updates when selecting items
        CanvasItemViewModel noteVm = boardVm.Items.Single(i => i.Id == note.Id);
        CanvasItemViewModel codeVm = boardVm.Items.Single(i => i.Id == codeCard.Id);
        boardVm.SelectItem(noteVm, additive: false);
        Assert.True(boardVm.HasSelectionTokens);
        Assert.Contains("tok", boardVm.SelectionTokenBadgeText);

        // L1.03: Translate card & flip RTL
        await ((AsyncRelayCommand<string>)boardVm.TranslatePrimaryCardCommand).ExecuteAsync("Arabic");
        Assert.Equal("مرحبا بالعالم المحلي", noteVm.TextContent);
        Assert.Equal(FlowDirection.RightToLeft, noteVm.Direction);

        // L1.03: Auto-title condenser
        await ((AsyncRelayCommand)boardVm.AutoTitlePrimaryCardCommand).ExecuteAsync(null);
        Assert.Equal("ملخص سريع", noteVm.Title);

        // L1.05: Preset rewriter
        await ((AsyncRelayCommand<string>)boardVm.RewritePrimaryAsCommand).ExecuteAsync("ActionChecklist");
        Assert.StartsWith("- [ ]", noteVm.TextContent);

        // L1.07: Semantic auto-tagger & task classifier
        await ((AsyncRelayCommand)boardVm.AutoClassifySelectedCommand).ExecuteAsync(null);
        Assert.True(noteVm.IsTask);
        Assert.Equal("#10B981", noteVm.AccentColor);
        Assert.Equal("#10B981", noteVm.BorderColor);

        // L1.12: Inline C# syntax verifier
        boardVm.SelectItem(codeVm, additive: false);
        await ((AsyncRelayCommand)boardVm.VerifyPrimaryCodeSyntaxCommand).ExecuteAsync(null);
        CodeElementViewModel codeElement = Assert.IsType<CodeElementViewModel>(codeVm);
        Assert.True(codeElement.HasSyntaxDiagnostics);
        Assert.False(codeElement.IsSyntaxValid);

        // L1.01: Neighbor-aware FIM at cursor
        await boardVm.CompleteFimAtCursorAsync(codeVm, "int x = ", ";");
        Assert.Equal("int x = Helper();", codeVm.TextContent);
        Assert.NotNull(fakeAi.LastFimSnippets);
        Assert.Single(fakeAi.LastFimSnippets);
        Assert.Equal("Helper", fakeAi.LastFimSnippets[0].Title);
    }

    [Fact]
    public async Task SettingsAndMainAndPreviewViewModels_IntegrateLevel1Features()
    {
        await using ServiceProvider sp = await BuildStorageProviderAsync();
        ISettingsService settingsService = sp.GetRequiredService<ISettingsService>();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        SynchronousBus bus = new();

        FakeLevel1AiDouble fakeAi = new();
        NotificationCenterViewModel notifications = new(bus, _clipboard, _clock, settingsService, NullLogger<NotificationCenterViewModel>.Instance);
        QuickPreviewResolver resolver = new(vault);

        // L1.09: QuickPreviewViewModel non-destructive enhancement
        string sampleImg = Path.Combine(_tempRoot, "board.png");
        await File.WriteAllBytesAsync(sampleImg, [1, 2, 3]);
        using QuickPreviewViewModel previewVm = new(resolver, _shellLauncher, settingsService, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance, fakeAi);
        Board b = Board.Create("Test", null, _clock.UtcNow);
        CanvasItem imgItem = CanvasItem.Create(b.Id, CanvasItemType.Image, "Sketch", CanvasRect.Create(0, 0, 240, 180), StorageMode.ExternalLinked, _clock.UtcNow, filePath: sampleImg);
        using CanvasItemViewModel imgVm = TestElements.Create(imgItem, vault, bus, notifications);
        previewVm.Open(imgVm);
        await ((AsyncRelayCommand<string>)previewVm.EnhanceImageCommand).ExecuteAsync("Reset");
        Assert.Equal(ImageEnhancementPreset.Reset, previewVm.ActiveEnhancement);

        // L1.13 & L1.15: SettingsViewModel
        SettingsViewModel settingsVm = new(settingsService, fakeAi, _shellLauncher, bus, notifications, NullLogger<SettingsViewModel>.Instance, fakeAi, fakeAi);
        Assert.True(await settingsVm.SetValueAsync(nameof(AppSettings.EnableAiFeatures), true));
        Assert.True(await settingsVm.SetValueAsync(nameof(AppSettings.EnableLocalRagSearch), false));
        Assert.True(await settingsVm.SetValueAsync(nameof(AppSettings.AiMaxCpuThreads), 3));
        Assert.True(await settingsVm.SetValueAsync(nameof(AppSettings.HeavyModelIdleMinutes), 7));
        Assert.Equal(7, settingsService.Current.HeavyModelIdleMinutes);
        Assert.Equal(3, settingsService.Current.AiMaxCpuThreads);
        Assert.False(settingsService.Current.EnableLocalRagSearch);
        await ((AsyncRelayCommand)settingsVm.UnloadIdleModelsCommand).ExecuteAsync(null);
        Assert.Equal(1, fakeAi.UnloadIdleCount);

        // L1.14: MainViewModel Telemetry Pill
        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, _clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        using BoardViewModel boardVm = new(workspace, capture, selection, vault, _shellLauncher, _clock, settingsService, ops, bus, notifications, previewVm, NullLogger<BoardViewModel>.Instance);
        using OperationsProgressViewModel opsVm = new(bus, ops, NullLogger<OperationsProgressViewModel>.Instance);
        using AiWorkbenchViewModel aiWbVm = new(settingsService, fakeAi, ops, _clipboard, bus, notifications, boardVm, settingsVm, NullLogger<AiWorkbenchViewModel>.Instance, leaseManager: fakeAi);
        using MainViewModel mainVm = new(workspace, vault, new FakeAudioRecorder(), _shellLauncher, settingsService, fakeAi, ops, bus, boardVm, previewVm, notifications, opsVm, settingsVm, aiWbVm, NullLogger<MainViewModel>.Instance, telemetry: fakeAi);

        fakeAi.RecordGenerationMetrics(51.2);
        Assert.Contains("51.2 tok/s", mainVm.TelemetryBadgeText);
    }

    private async Task<ServiceProvider> BuildStorageProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.AddSingleton<IClipboardPort>(_clipboard);
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    private sealed class SynchronousBus : IUiDeliveryBus
    {
        private readonly TestThread? _window = TestThread.OfThisTest;

        private readonly Dictionary<Type, List<Delegate>> _subs = [];

        public void Post<TMessage>(TMessage message) where TMessage : class => _ = _window.DoAsync(() => Dispatch(message), CancellationToken.None);

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class =>
            _window.DoAsync(() => Dispatch(message), ct);

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _window.DoAsync(uiAction, ct);

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class
        {
            Type key = typeof(TMessage);
            if (!_subs.TryGetValue(key, out List<Delegate>? list))
            {
                list = [];
                _subs[key] = list;
            }

            list.Add(handler);
            return new SubToken(() => list.Remove(handler));
        }

        private void Dispatch<TMessage>(TMessage message) where TMessage : class
        {
            if (_subs.TryGetValue(typeof(TMessage), out List<Delegate>? list))
            {
                foreach (Delegate d in list.ToArray())
                {
                    if (d is Action<TMessage> typed)
                    {
                        typed(message);
                    }
                }
            }
        }

        private sealed class SubToken(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed class FakeLevel1AiDouble :
        IAiCapabilities,
        IFillInTheMiddlePort,
        ICardLanguagePort,
        ITokenCounterPort,
        ICardClassifierPort,
        ICodeSyntaxVerifierPort,
        IImageEnhancementPort,
        IComputeDeviceCatalogPort,
        IModelLeaseManagerPort,
        IHardwareTelemetryPort
    {
        private double _tokPerSec;
        public int UnloadIdleCount { get; private set; }
        public IReadOnlyList<FimContextSnippet>? LastFimSnippets { get; private set; }

        public bool IsConfigured => true;
        public string ProviderName => "FakeIdrak";

        public event Action<HardwareTelemetrySnapshot>? SnapshotChanged;

        public Task<AiResult<string>> CompleteMiddleAsync(string prefix, string suffix, string? languageHint = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.Ok("Helper()"));

        public Task<AiResult<string>> CompleteMiddleAsync(string prefix, string suffix, string? languageHint, IReadOnlyList<FimContextSnippet>? neighborSnippets, bool useKeepCache = false, CancellationToken ct = default)
        {
            LastFimSnippets = neighborSnippets;
            return Task.FromResult(AiResult<string>.Ok("Helper()"));
        }

        public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.Ok("مرحبا بالعالم المحلي"));

        public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.Ok("ملخص سريع"));

        public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.Ok("- [ ] First action item"));

        public TokenBudgetEstimate? EstimateTokens(IReadOnlyList<string> texts) =>
            new(texts.Sum(t => t.Split(' ').Length), 4096, "FakeModel");

        public Task<AiResult<CardClassificationResult>> ClassifyCardAsync(string title, string? textContent, CancellationToken ct = default) =>
            Task.FromResult(AiResult<CardClassificationResult>.Ok(new CardClassificationResult(CardSemanticCategory.Task, true, "#10B981", "#10B981", null, "Actionable")));

        public CodeSyntaxCheckResult VerifyCSharpSyntax(string code) =>
            new(false, 1, 0, "⚠ 1 syntax error(s)", [new CodeDiagnostic(1, 9, "Error", "CS1525", "Invalid expression")], []);

        public Task<AiResult<byte[]>> ApplyEnhancementAsync(string imageFilePath, ImageEnhancementPreset preset, CancellationToken ct = default) =>
            Task.FromResult(AiResult<byte[]>.Ok([1, 2, 3]));

        public IReadOnlyList<DetectedComputeDevice> GetDetectedDevices() =>
            [new DetectedComputeDevice("cpu", "cpu", "CPU", "Test CPU", null, true)];

        public string DescribeWorkloadDevice(IdrakWorkloadKind workload) => "CPU";

        public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels() => [];

        public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default)
        {
            UnloadIdleCount++;
            return Task.FromResult(1);
        }

        public Task UnloadAllModelsAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task UnloadOtherTextModelsAsync(string? modelPath, CancellationToken ct = default) => Task.CompletedTask;

        public HardwareTelemetrySnapshot GetSnapshot() =>
            new("CPU", "Test CPU", 1024 * 1024 * 128, null, _tokPerSec, 0, DateTimeOffset.UtcNow);

        public void RecordGenerationMetrics(double tokensPerSecond, string? modelName = null)
        {
            _tokPerSec = tokensPerSecond;
            SnapshotChanged?.Invoke(GetSnapshot());
        }
    }

    private sealed class FakeAudioRecorder : IAudioRecorderPort
    {
        public bool IsRecording => false;
        public Task StartRecordingAsync(string outputWavPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<long> StopRecordingAsync(CancellationToken ct = default) => Task.FromResult(0L);
    }
}
