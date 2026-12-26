using System.Collections.Concurrent;
using System.Windows;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Ai;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class AppViewModelAndBusTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FakeDateTimeProvider _clock;
    private readonly FakeClipboardPort _clipboard;
    private readonly FakeShellLauncher _shellLauncher;
    private readonly FakeVaultStorageService _vault;

    public AppViewModelAndBusTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaPresentationTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _clock = new FakeDateTimeProvider();
        _clipboard = new FakeClipboardPort();
        _shellLauncher = new FakeShellLauncher();
        _vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
    }

    public void Dispose()
    {
        // Media cards decode thumbnails and waveforms on background threads that may still hold a sample file open
        // for a moment after the test ends; cleanup is best-effort so it can never fail the test.
        for (int attempt = 0; attempt < 5 && Directory.Exists(_tempRoot); attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task DispatcherUiDeliveryBus_DeliversFromWorkerThreadsInHeadlessMode()
    {
        Assert.Null(System.Windows.Application.Current);

        await using DispatcherUiDeliveryBus bus = new(NullLogger<DispatcherUiDeliveryBus>.Instance);
        ConcurrentQueue<StatusToastMessage> received = new();
        TaskCompletionSource allFourReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using IDisposable sub = bus.Subscribe<StatusToastMessage>(msg =>
        {
            received.Enqueue(msg);
            if (received.Count >= 4)
            {
                allFourReceived.TrySetResult();
            }
        });

        await Task.WhenAll(Enumerable.Range(0, 4).Select(index => Task.Run(() =>
            bus.Post(new StatusToastMessage($"Worker-{index}", ToastSeverity.Info, Title: "Bg")))));

        bool uiActionExecuted = false;
        await Task.Run(() => bus.RunOnUiAsync(() => uiActionExecuted = true));
        await allFourReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(uiActionExecuted);
        Assert.Equal(4, received.Count);
    }

    [Fact]
    public async Task DispatcherUiDeliveryBus_IsolatesThrowingSubscriberAndContinuesDelivery()
    {
        await using DispatcherUiDeliveryBus bus = new(NullLogger<DispatcherUiDeliveryBus>.Instance);
        List<string> healthyMessages = [];

        using IDisposable throwingSub = bus.Subscribe<StatusToastMessage>(_ =>
            throw new InvalidOperationException("Simulated subscriber crash"));
        using IDisposable healthySub = bus.Subscribe<StatusToastMessage>(msg =>
            healthyMessages.Add(msg.Message));

        await bus.DeliverAsync(new StatusToastMessage("First"));
        await bus.DeliverAsync(new StatusToastMessage("Second"));

        bool actionAfterThrowRan = false;
        await bus.RunOnUiAsync(() => throw new InvalidOperationException("Simulated UI action crash"));
        await bus.RunOnUiAsync(() => actionAfterThrowRan = true);

        Assert.Equal(["First", "Second"], healthyMessages);
        Assert.True(actionAfterThrowRan);
    }

    [Fact]
    public void NotificationCenterViewModel_PublishReportCrashMarkAllReadAndCategoryFilter_WorkCorrectly()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeSettingsService settings = new();
        using NotificationCenterViewModel vm = new(
            bus,
            _clipboard,
            _clock,
            settings,
            NullLogger<NotificationCenterViewModel>.Instance);

        vm.Publish("System Ready", "Loaded workspace", ToastSeverity.Info, NotificationCategory.System);
        vm.Publish("New Feature", "Mind-map edge added", ToastSeverity.Success, NotificationCategory.Feature);
        vm.Publish("Update", "Patch notes available", ToastSeverity.Info, NotificationCategory.Update);
        vm.Publish("Sync", "Connected peer", ToastSeverity.Info, NotificationCategory.Communication);
        vm.ReportCrash("Import", new InvalidOperationException("Corrupt header"));

        Assert.Equal(5, vm.Notifications.Count);
        Assert.Equal(5, vm.UnreadCount);
        Assert.True(vm.HasUnread);
        Assert.Equal(4, vm.ActiveToasts.Count);

        // Verify every category filter accurately narrows FilteredNotifications.
        AssertCategoryCount(NotificationCategory.Crash, 1);
        AssertCategoryCount(NotificationCategory.Feature, 1);
        AssertCategoryCount(NotificationCategory.Update, 1);
        AssertCategoryCount(NotificationCategory.Communication, 1);
        AssertCategoryCount(NotificationCategory.System, 1);

        vm.SetCategoryFilterCommand.Execute("All");
        Assert.Equal(5, vm.FilteredNotifications.Count);

        Assert.True(vm.MarkAllReadCommand.CanExecute(null));
        vm.MarkAllReadCommand.Execute(null);

        Assert.Equal(0, vm.UnreadCount);
        Assert.False(vm.HasUnread);
        Assert.False(vm.MarkAllReadCommand.CanExecute(null));
        Assert.All(vm.Notifications, item => Assert.True(item.IsRead));

        void AssertCategoryCount(NotificationCategory category, int expectedCount)
        {
            vm.SetCategoryFilterCommand.Execute(category.ToString());
            Assert.Equal(expectedCount, vm.FilteredNotifications.Count);
            Assert.All(vm.FilteredNotifications, item => Assert.Equal(category, item.Category));
        }
    }

    [Fact]
    public void OperationsProgressViewModel_TracksActivePrimaryAndMovesFinishedToRecent()
    {
        SynchronousTestDeliveryBus bus = new();
        OperationTracker tracker = new(_clock, NullLogger<OperationTracker>.Instance, bus);
        using OperationsProgressViewModel vm = new(bus, tracker, NullLogger<OperationsProgressViewModel>.Instance);

        using IOperationHandle firstOp = tracker.Begin("Importing Media", "Starting", initialProgress: 10.0);

        Assert.True(vm.HasActiveOperations);
        Assert.Equal(1, vm.ActiveOperationsCount);
        Assert.NotNull(vm.PrimaryOperation);
        Assert.Equal(firstOp.OperationId, vm.PrimaryOperation.Id);
        Assert.Equal((double?)10.0, vm.PrimaryOperation.ProgressPercent);
        Assert.True(vm.PrimaryOperation.IsRunning);

        firstOp.Report(60.0, "Halfway+");
        Assert.Equal((double?)60.0, vm.PrimaryOperation.ProgressPercent);
        Assert.Equal("60%", vm.PrimaryOperation.ProgressText);
        Assert.Equal("Halfway+", vm.PrimaryOperation.Detail);

        firstOp.Complete("All done");
        Assert.False(vm.HasActiveOperations);
        Assert.Equal(0, vm.ActiveOperationsCount);
        Assert.Null(vm.PrimaryOperation);

        TrackedOperationViewModel completedRecent = Assert.Single(vm.RecentOperations);
        Assert.Equal(firstOp.OperationId, completedRecent.Id);
        Assert.True(completedRecent.IsCompleted);
        Assert.Equal((double?)100.0, completedRecent.ProgressPercent);

        using IOperationHandle secondOp = tracker.Begin("Transcribing Audio", "Listening", initialProgress: 25.0);
        Assert.Equal(1, vm.ActiveOperationsCount);
        Assert.NotNull(vm.PrimaryOperation);
        Assert.Equal(secondOp.OperationId, vm.PrimaryOperation.Id);

        secondOp.Fail("Network timeout");
        Assert.Equal(0, vm.ActiveOperationsCount);
        Assert.Null(vm.PrimaryOperation);
        Assert.Equal(2, vm.RecentOperations.Count);
        Assert.True(vm.RecentOperations[0].IsFailed);
        Assert.Equal("Network timeout", vm.RecentOperations[0].Detail);
        Assert.Equal(firstOp.OperationId, vm.RecentOperations[1].Id);
    }

    [Fact]
    public void CanvasItemViewModel_ContextualCapabilitiesMatchItemTypes()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeNotificationCenter notifications = new();
        Guid boardId = Guid.NewGuid();
        CanvasRect rect = CanvasRect.Create(0, 0, 240, 140);

        string wavFile = CreateSampleFile("voice.wav");
        string mp4File = CreateSampleFile("clip.mp4");
        string pdfFile = CreateSampleFile("spec.pdf");
        string binFile = CreateSampleFile("archive.bin");
        string missingImgPath = Path.Combine(_tempRoot, "missing.png");

        using CanvasItemViewModel textVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Text, "Note", rect, StorageMode.Inline, _clock.UtcNow, textContent: "Hello"));
        using CanvasItemViewModel imageVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Image, "Photo", rect, StorageMode.VaultManaged, _clock.UtcNow, filePath: missingImgPath));
        using CanvasItemViewModel audioVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Audio, "Voice", rect, StorageMode.ExternalLinked, _clock.UtcNow, filePath: wavFile));
        using CanvasItemViewModel audioMissingVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Audio, "Missing Audio", rect, StorageMode.ExternalLinked, _clock.UtcNow,
            filePath: Path.Combine(_tempRoot, "missing.wav")));
        using CanvasItemViewModel videoVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Video, "Clip", rect, StorageMode.ExternalLinked, _clock.UtcNow, filePath: mp4File));
        using CanvasItemViewModel pdfVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Pdf, "Spec", rect, StorageMode.ExternalLinked, _clock.UtcNow, filePath: pdfFile));
        using CanvasItemViewModel fileVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.File, "Archive", rect, StorageMode.ExternalLinked, _clock.UtcNow, filePath: binFile));
        using CanvasItemViewModel linkVm = CreateItemVm(CanvasItem.Create(
            boardId, CanvasItemType.Link, "Docs", rect, StorageMode.Inline, _clock.UtcNow, textContent: "https://example.com"));

        AssertCapabilities(textVm, editText: true, editCaption: false, preview: true, playAudio: false, embed: false);
        AssertCapabilities(imageVm, editText: false, editCaption: true, preview: true, playAudio: false, embed: false);
        AssertCapabilities(audioVm, editText: false, editCaption: true, preview: true, playAudio: true, embed: true);
        AssertCapabilities(audioMissingVm, editText: false, editCaption: true, preview: true, playAudio: false, embed: false);
        AssertCapabilities(videoVm, editText: false, editCaption: true, preview: true, playAudio: false, embed: true);
        AssertCapabilities(pdfVm, editText: false, editCaption: true, preview: true, playAudio: false, embed: true);
        // Every element gets the popup by default now (the preview hosts its body template).
        AssertCapabilities(fileVm, editText: false, editCaption: true, preview: true, playAudio: false, embed: true);
        // Links edit their URL in place ("Edit URL", elements-qa D02/D15).
        AssertCapabilities(linkVm, editText: true, editCaption: false, preview: true, playAudio: false, embed: false);

        CanvasItemViewModel CreateItemVm(CanvasItem model) => TestElements.Create(model, _vault, bus, notifications);

        static void AssertCapabilities(
            CanvasItemViewModel vm,
            bool editText,
            bool editCaption,
            bool preview,
            bool playAudio,
            bool embed)
        {
            Assert.Equal(editText, vm.CanEditText);
            Assert.Equal(editCaption, vm.CanEditCaption);
            Assert.Equal(preview, vm.CanPreviewInApp);
            Assert.Equal(playAudio, (vm as AudioElementViewModel)?.CanPlayAudio ?? false);
            Assert.Equal(embed, vm.CanEmbedToVault);
        }
    }

    [Fact]
    public void ConnectionViewModel_UpdatesBezierEndpointsWhenSourceOrTargetMoves()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeNotificationCenter notifications = new();
        Guid boardId = Guid.NewGuid();

        using CanvasItemViewModel source = TestElements.Create(
            CanvasItem.Create(boardId, CanvasItemType.Text, "Source", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, _clock.UtcNow),
            _vault, bus, notifications);
        using CanvasItemViewModel target = TestElements.Create(
            CanvasItem.Create(boardId, CanvasItemType.Text, "Target", CanvasRect.Create(400, 0, 200, 100), StorageMode.Inline, _clock.UtcNow),
            _vault, bus, notifications);

        CanvasConnection connModel = CanvasConnection.Create(boardId, source.Id, target.Id, _clock.UtcNow, "relates");
        using ConnectionViewModel connVm = new(connModel, source, target);

        Assert.Equal(new Point(200, 50), connVm.StartPoint);
        Assert.Equal(new Point(400, 50), connVm.EndPoint);

        List<string?> changedProps = [];
        connVm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        // Move target horizontally + slightly vertically -> still horizontal anchor edges.
        target.UpdatePositionFromDrag(500, 40, _clock.UtcNow);
        Assert.Equal(new Point(200, 50), connVm.StartPoint);
        Assert.Equal(new Point(500, 90), connVm.EndPoint);
        Assert.Contains(nameof(ConnectionViewModel.EndPoint), changedProps);

        // Move source directly below target -> switches to vertical exit/entry anchors.
        source.UpdatePositionFromDrag(500, 500, _clock.UtcNow);
        Assert.Equal(new Point(600, 500), connVm.StartPoint);
        Assert.Equal(new Point(600, 140), connVm.EndPoint);
        Assert.Contains(nameof(ConnectionViewModel.StartPoint), changedProps);
    }

    [Fact]
    public async Task SettingsViewModel_LoadsEditsSavesAndResetsViaSettingsService()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeNotificationCenter notifications = new();
        FakeSettingsService settingsService = new();
        NoOpAiServices aiCapabilities = new();

        SettingsViewModel vm = new(
            settingsService,
            aiCapabilities,
            _shellLauncher,
            bus,
            notifications,
            NullLogger<SettingsViewModel>.Instance);

        Assert.False(((ToggleSettingRow)vm.FindRow(nameof(AppSettings.EnableAiFeatures))!).Value);
        Assert.Equal(AppSettings.Default.DefaultStudySheetPaperStyle, ((ChoiceSettingRow)vm.FindRow(nameof(AppSettings.DefaultStudySheetPaperStyle))!).Value);
        Assert.False(((ToggleSettingRow)vm.FindRow(nameof(AppSettings.DefaultGridSnap))!).Value);

        vm.Open();
        Assert.True(vm.IsOpen);

        // Every change is written at once (no Save button).
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.EnableAiFeatures), true));
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.DefaultStudySheetPaperStyle), StudySheetPaperStyle.Grid));
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.AiMaxCpuThreads), 4));
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.Theme), AppTheme.Dark));
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.DefaultGridSnap), true));
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.IdrakModelsDirectory), "  D:\\IdrakModels  "));

        Assert.Contains("On", vm.AiStatusSummary, StringComparison.Ordinal);
        Assert.True(vm.IsOpen);
        Assert.True(settingsService.Current.EnableAiFeatures);
        Assert.Equal(StudySheetPaperStyle.Grid, settingsService.Current.DefaultStudySheetPaperStyle);
        Assert.Equal(4, settingsService.Current.AiMaxCpuThreads);
        Assert.True(settingsService.Current.IsDarkTheme);
        Assert.True(settingsService.Current.DefaultGridSnap);
        Assert.Equal(@"D:\IdrakModels", settingsService.Current.IdrakModelsDirectory);

        await ((AsyncRelayCommand)vm.ResetToDefaultsCommand).ExecuteAsync();

        Assert.Equal(AppSettings.Default, settingsService.Current);
        Assert.False(((ToggleSettingRow)vm.FindRow(nameof(AppSettings.EnableAiFeatures))!).Value);
        Assert.Equal(AppSettings.Default.DefaultStudySheetPaperStyle, ((ChoiceSettingRow)vm.FindRow(nameof(AppSettings.DefaultStudySheetPaperStyle))!).Value);
        Assert.Equal(AppTheme.Light, ((ChoiceSettingRow)vm.FindRow(nameof(AppSettings.Theme))!).Value);
        Assert.False(((ToggleSettingRow)vm.FindRow(nameof(AppSettings.DefaultGridSnap))!).Value);
        Assert.Equal(string.Empty, ((TextSettingRow)vm.FindRow(nameof(AppSettings.IdrakModelsDirectory))!).Text);
        Assert.Contains(bus.PostedMessages.OfType<StatusToastMessage>(), m => m.Message == "Settings reset to defaults");
    }

    [Fact]
    public void AudioSpectrumBuilder_ExtractsRealWaveAmplitudesAndHandlesMissingFile()
    {
        var codec = new IdrakPcmAudioCodec();
        Assert.Empty(AudioSpectrumBuilder.BuildSpectrum(codec, Path.Combine(_tempRoot, "does-not-exist.wav"), 24));

        string wavPath = Path.Combine(_tempRoot, "tone.wav");
        using (FileStream fs = File.Create(wavPath))
        using (BinaryWriter bw = new(fs))
        {
            const int sampleRate = 8000;
            const short channels = 1;
            const short bitsPerSample = 16;
            const int sampleCount = 1600;
            int dataBytes = sampleCount * 2;

            bw.Write("RIFF"u8);
            bw.Write(36 + dataBytes);
            bw.Write("WAVE"u8);
            bw.Write("fmt "u8);
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write(channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * bitsPerSample / 8);
            bw.Write((short)(channels * bitsPerSample / 8));
            bw.Write(bitsPerSample);
            bw.Write("data"u8);
            bw.Write(dataBytes);

            for (int i = 0; i < sampleCount; i++)
            {
                // First half quiet, second half loud to verify dynamic range reflection.
                short sample = i < sampleCount / 2 ? (short)400 : (short)28000;
                bw.Write(sample);
            }
        }

        IReadOnlyList<double> realBars = AudioSpectrumBuilder.BuildSpectrum(codec, wavPath, 16);
        Assert.Equal(16, realBars.Count);
        double firstQuarterAvg = realBars.Take(4).Average();
        double lastQuarterAvg = realBars.Skip(12).Average();
        Assert.True(lastQuarterAvg > firstQuarterAvg, $"Expected loud end bars ({lastQuarterAvg}) > quiet start bars ({firstQuarterAvg}).");
        Assert.All(realBars, h => Assert.InRange(h, 5.0, 34.0));

        // An MP3 of the same sound shows the same shape: it is decoded, not guessed from its bytes.
        string mp3Path = Path.Combine(_tempRoot, "tone.mp3");
        IdrakAudio.Save(mp3Path, IdrakAudio.Decode(wavPath));
        IReadOnlyList<double> mp3Bars = AudioSpectrumBuilder.BuildSpectrum(codec, mp3Path, 16);
        Assert.Equal(16, mp3Bars.Count);
        Assert.True(mp3Bars.Skip(12).Average() > mp3Bars.Take(4).Average() + 5);
    }

    [Theory]
    [InlineData("clip.m4a")]
    [InlineData("damaged.wav")]
    public void AudioSpectrumBuilder_ShowsNoBars_WhenIdrakCannotDecodeTheFile(string name)
    {
        string path = Path.Combine(_tempRoot, name);
        File.WriteAllBytes(path, [.. Enumerable.Range(0, 4096).Select(i => (byte)(i * 37))]);

        Assert.Empty(AudioSpectrumBuilder.BuildSpectrum(new IdrakPcmAudioCodec(), path, 16));
        Assert.Empty(AudioSpectrumBuilder.BuildSpectrum(null, path, 16));
    }

    [Fact]
    public void CanvasItemViewModel_EnforcesLtrOnCode_SupportsStructuredBulletsTreeAndFolding()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeNotificationCenter notifications = new();
        Guid boardId = Guid.NewGuid();

        using CodeElementViewModel codeVm = TestElements.Create<CodeElementViewModel>(
            CanvasItem.Create(
                boardId,
                CanvasItemType.Code,
                "Function",
                CanvasRect.Create(0, 0, 380, 240),
                StorageMode.Inline,
                _clock.UtcNow,
                textContent: "function test() {\n  return (1 + 2);\n}",
                codeLanguage: "javascript"),
            _vault, bus, notifications);

        Assert.Equal(FlowDirection.LeftToRight, codeVm.Direction);
        Assert.Equal("1\n2\n3", codeVm.CodeLineNumbersText);
        codeVm.BoardShowCodeLineNumbers = false;
        Assert.False(codeVm.EffectiveShowCodeLineNumbers);
        codeVm.ShowCodeLineNumbersOverride = true;
        Assert.True(codeVm.EffectiveShowCodeLineNumbers);

        using BulletListElementViewModel bulletVm = TestElements.Create<BulletListElementViewModel>(
            CanvasItem.Create(
                boardId,
                CanvasItemType.BulletList,
                "Bullets",
                CanvasRect.Create(0, 0, 300, 210),
                StorageMode.Inline,
                _clock.UtcNow,
                textContent: "Alpha\nBeta",
                bulletMarkerStyle: "Numbered"),
            _vault, bus, notifications);

        Assert.Equal(2, bulletVm.Rows.Count);
        Assert.Equal("1.", bulletVm.Rows[0].DisplayMarker);
        Assert.Equal("2.", bulletVm.Rows[1].DisplayMarker);

        using TreeViewElementViewModel treeVm = TestElements.Create<TreeViewElementViewModel>(
            CanvasItem.Create(
                boardId,
                CanvasItemType.TreeView,
                "Tree",
                CanvasRect.Create(0, 0, 320, 240),
                StorageMode.Inline,
                _clock.UtcNow,
                textContent: "Parent\n  Child 1\n    Grandchild"),
            _vault, bus, notifications);

        Assert.Equal(3, treeVm.Nodes.Count);
        Assert.True(treeVm.Nodes[0].HasChildren);
        treeVm.ToggleTreeNodeExpand(treeVm.Nodes[0]);
        Assert.False(treeVm.Nodes[1].IsVisible);
        Assert.False(treeVm.Nodes[2].IsVisible);

        codeVm.IsCollapsed = true;
        Assert.Equal(codeVm.FoldedHeight, codeVm.EffectiveHeight);
        Assert.Equal(40.0, codeVm.EffectiveHeight);
    }

    [Fact]
    public async Task QuickOpenViewModel_FiltersElementsAndExecutesSelectedCommand()
    {
        FakeNotificationCenter notifications = new();
        QuickOpenViewModel quickOpen = new(notifications);
        bool executed = false;

        quickOpen.Open(
            commandMode: false,
            [
                new QuickOpenEntry(QuickOpenKind.Element, "CODE", "Auth Helper", "function login()", null, () => { }),
                new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Export PNG", "Render board", "Ctrl+E", () => executed = true)
            ]);

        Assert.True(quickOpen.IsOpen);
        Assert.Equal(2, quickOpen.FilteredEntries.Count);

        quickOpen.Query = ">export";
        await quickOpen.PendingSearch;
        QuickOpenEntry match = Assert.Single(quickOpen.FilteredEntries);
        Assert.Equal("Export PNG", match.Title);

        quickOpen.ExecuteSelectedCommand.Execute(null);
        Assert.True(executed);
        Assert.False(quickOpen.IsOpen);
    }

    [Fact]
    public void QuickPreviewAndMultiDirectionResize_PreserveElementSemanticsAndAnchoredBounds()
    {
        SynchronousTestDeliveryBus bus = new();
        FakeNotificationCenter notifications = new();
        FakeSettingsService settings = new();
        QuickPreviewViewModel preview = new(
            new QuickPreviewResolver(_vault),
            _shellLauncher,
            settings,
            bus,
            notifications,
            NullLogger<QuickPreviewViewModel>.Instance);

        Guid boardId = Guid.NewGuid();
        using CodeElementViewModel codeVm = TestElements.Create<CodeElementViewModel>(
            CanvasItem.Create(boardId, CanvasItemType.Code, "Snippet", CanvasRect.Create(100, 100, 300, 200), StorageMode.Inline, _clock.UtcNow, textContent: "a\nb\nc", codeLanguage: "csharp"),
            _vault, bus, notifications);

        preview.Open(codeVm);
        Assert.True(preview.IsOpen);
        Assert.True(preview.IsElementBodyPreview);
        Assert.False(preview.IsFallbackPreview);
        Assert.Equal("1\n2\n3", (preview.CurrentItem as CodeElementViewModel)?.CodeLineNumbersText);

        using BulletListElementViewModel bulletVm = TestElements.Create<BulletListElementViewModel>(
            CanvasItem.Create(boardId, CanvasItemType.BulletList, "List", CanvasRect.Create(0, 0, 240, 160), StorageMode.Inline, _clock.UtcNow, textContent: "One\nTwo"),
            _vault, bus, notifications);
        preview.Open(bulletVm);
        Assert.True(preview.IsElementBodyPreview);

        // North-West drag resize shrinks X/Y while growing Width/Height keeping rightEdge (400) & bottomEdge (300) anchored.
        codeVm.UpdateBoundsFromResize(50, 60, 350, 240, _clock.UtcNow);
        Assert.Equal(50, codeVm.X);
        Assert.Equal(60, codeVm.Y);
        Assert.Equal(350, codeVm.Width);
        Assert.Equal(240, codeVm.Height);
    }

    private string CreateSampleFile(string fileName)
    {
        string path = Path.Combine(_tempRoot, fileName);
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        return path;
    }

    private sealed class SynchronousTestDeliveryBus : IUiDeliveryBus
    {
        private readonly Dictionary<Type, List<Delegate>> _subscribers = [];
        private readonly List<object> _postedMessages = [];

        public IReadOnlyList<object> PostedMessages => _postedMessages;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
            _postedMessages.Add(message);
            Dispatch(message);
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class
        {
            ct.ThrowIfCancellationRequested();
            _postedMessages.Add(message);
            Dispatch(message);
            return Task.CompletedTask;
        }

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            uiAction();
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class
        {
            Type key = typeof(TMessage);
            if (!_subscribers.TryGetValue(key, out List<Delegate>? list))
            {
                list = [];
                _subscribers[key] = list;
            }

            list.Add(handler);
            return new SubscriptionToken(() => list.Remove(handler));
        }

        private void Dispatch<TMessage>(TMessage message) where TMessage : class
        {
            if (!_subscribers.TryGetValue(typeof(TMessage), out List<Delegate>? list))
            {
                return;
            }

            foreach (Delegate handler in list.ToArray())
            {
                if (handler is Action<TMessage> typed)
                {
                    typed(message);
                }
            }
        }

        private sealed class SubscriptionToken(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed class FakeNotificationCenter : INotificationCenter
    {
        public void Publish(
            string title,
            string message,
            ToastSeverity severity = ToastSeverity.Info,
            NotificationCategory category = NotificationCategory.System,
            string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception)
        {
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = AppSettings.Default;

        public event Action<AppSettings>? SettingsChanged;

        public Task<AppSettings> LoadAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Current);
        }

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Current = settings;
            SettingsChanged?.Invoke(settings);
            return Task.CompletedTask;
        }

        public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Current = AppSettings.Default;
            SettingsChanged?.Invoke(Current);
            return Task.FromResult(Current);
        }
    }
}
