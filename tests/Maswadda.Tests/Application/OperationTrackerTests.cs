using System.Collections.Concurrent;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class OperationTrackerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FakeDateTimeProvider _clock;
    private readonly FakeUiDeliveryBus _bus;
    private readonly OperationTracker _tracker;

    public OperationTrackerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaOpTrackerTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _clock = new FakeDateTimeProvider();
        _bus = new FakeUiDeliveryBus();
        _tracker = new OperationTracker(_clock, NullLogger<OperationTracker>.Instance, _bus);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Begin_AddsRunningOperationToActiveOperationsAndPostsMessage()
    {
        using IOperationHandle handle = _tracker.Begin("  Syncing Board  ", "Preparing...", initialProgress: null);

        TrackedOperation active = Assert.Single(_tracker.ActiveOperations);
        Assert.Equal(handle.OperationId, active.Id);
        Assert.Equal("Syncing Board", active.Title);
        Assert.Equal("Preparing...", active.Detail);
        Assert.Null(active.ProgressPercent);
        Assert.True(active.IsIndeterminate);
        Assert.Equal(OperationState.Running, active.State);
        Assert.Equal(_clock.UtcNow, active.StartedAt);
        Assert.Equal(_clock.UtcNow, active.UpdatedAt);

        OperationProgressMessage posted = Assert.Single(_bus.GetMessages<OperationProgressMessage>());
        Assert.Equal(active, posted.Operation);
    }

    [Fact]
    public void Report_ClampsProgressToZeroAndHundred_UpdatesDetailAndPublishes()
    {
        using IOperationHandle handle = _tracker.Begin("Export", "Starting", initialProgress: 10.0);

        _clock.Advance(TimeSpan.FromSeconds(1));
        handle.Report(-25.0, "Clamped low");

        _clock.Advance(TimeSpan.FromSeconds(1));
        handle.Report(42.5, "Halfway");

        _clock.Advance(TimeSpan.FromSeconds(1));
        handle.Report(null, "Keep current percentage");

        _clock.Advance(TimeSpan.FromSeconds(1));
        handle.Report(180.0, "Clamped high");

        TrackedOperation active = Assert.Single(_tracker.ActiveOperations);
        Assert.Equal((double?)100.0, active.ProgressPercent);
        Assert.Equal("Clamped high", active.Detail);

        IReadOnlyList<OperationProgressMessage> messages = _bus.GetMessages<OperationProgressMessage>();
        Assert.Equal(5, messages.Count);
        Assert.Equal((double?)10.0, messages[0].Operation.ProgressPercent);
        Assert.Equal((double?)0.0, messages[1].Operation.ProgressPercent);
        Assert.Equal("Clamped low", messages[1].Operation.Detail);
        Assert.Equal((double?)42.5, messages[2].Operation.ProgressPercent);
        Assert.Equal("Halfway", messages[2].Operation.Detail);
        Assert.Equal((double?)42.5, messages[3].Operation.ProgressPercent);
        Assert.Equal("Keep current percentage", messages[3].Operation.Detail);
        Assert.Equal((double?)100.0, messages[4].Operation.ProgressPercent);
        Assert.Equal("Clamped high", messages[4].Operation.Detail);
    }

    [Fact]
    public void Complete_RemovesOperationFromActiveAndPublishesCompletedAtHundredPercent()
    {
        IOperationHandle handle = _tracker.Begin("Indexing", "Scanning", initialProgress: 20.0);

        _clock.Advance(TimeSpan.FromSeconds(2));
        handle.Complete("Done scanning");

        // Subsequent updates or disposal after completion must be ignored.
        handle.Report(50.0, "Ignored");
        handle.Fail("Ignored failure");
        handle.Dispose();

        Assert.Empty(_tracker.ActiveOperations);

        IReadOnlyList<OperationProgressMessage> messages = _bus.GetMessages<OperationProgressMessage>();
        Assert.Equal(2, messages.Count);

        TrackedOperation completed = messages[1].Operation;
        Assert.Equal(handle.OperationId, completed.Id);
        Assert.Equal(OperationState.Completed, completed.State);
        Assert.Equal((double?)100.0, completed.ProgressPercent);
        Assert.Equal("Done scanning", completed.Detail);
        Assert.Equal(_clock.UtcNow, completed.UpdatedAt);
    }

    [Fact]
    public void Fail_RemovesOperationFromActiveAndPublishesFailedWithErrorDetail()
    {
        using IOperationHandle handle = _tracker.Begin("Recording", "Writing WAV", initialProgress: 35.0);

        _clock.Advance(TimeSpan.FromSeconds(3));
        handle.Fail("Disk full", new IOException("No space left"));

        // Subsequent report after failure must be ignored.
        handle.Report(80.0, "Ignored");

        Assert.Empty(_tracker.ActiveOperations);

        IReadOnlyList<OperationProgressMessage> messages = _bus.GetMessages<OperationProgressMessage>();
        Assert.Equal(2, messages.Count);

        TrackedOperation failed = messages[1].Operation;
        Assert.Equal(handle.OperationId, failed.Id);
        Assert.Equal(OperationState.Failed, failed.State);
        Assert.Equal((double?)35.0, failed.ProgressPercent);
        Assert.Equal("Disk full", failed.Detail);
        Assert.Equal(_clock.UtcNow, failed.UpdatedAt);
    }

    [Fact]
    public async Task ImportFilesAsync_ReportsParallelProgressThroughOperationTracker()
    {
        InMemoryCanvasItemRepository items = new();
        InMemoryConnectionRepository connections = new();
        FakeVaultStorageService vault = new(Path.Combine(_tempRoot, "Vault"));
        FakeClipboardPort clipboard = new();

        ItemCaptureService captureService = new(
            items,
            connections,
            vault,
            clipboard,
            _clock,
            NullLogger<ItemCaptureService>.Instance,
            _tracker);

        List<string> filePaths = [];
        for (int i = 0; i < 5; i++)
        {
            string filePath = Path.Combine(_tempRoot, $"note_{i}.txt");
            await File.WriteAllTextAsync(filePath, $"Content {i}");
            filePaths.Add(filePath);
        }

        Guid boardId = Guid.NewGuid();
        IReadOnlyList<CanvasItem> imported = await captureService.ImportFilesAsync(
            boardId,
            filePaths,
            startX: 10,
            startY: 20,
            copyToVault: false);

        Assert.Equal(5, imported.Count);
        Assert.Empty(_tracker.ActiveOperations);

        IReadOnlyList<OperationProgressMessage> messages = _bus.GetMessages<OperationProgressMessage>();
        // 1 Begin + 5 parallel per-file Reports + 1 Complete = 7 messages
        Assert.Equal(7, messages.Count);

        OperationProgressMessage first = messages[0];
        Assert.Equal(OperationState.Running, first.Operation.State);
        Assert.Equal((double?)0.0, first.Operation.ProgressPercent);
        Assert.Contains("5 file(s)", first.Operation.Title, StringComparison.Ordinal);

        for (int i = 1; i <= 5; i++)
        {
            TrackedOperation step = messages[i].Operation;
            Assert.Equal(OperationState.Running, step.State);
            Assert.NotNull(step.ProgressPercent);
            Assert.InRange(step.ProgressPercent.GetValueOrDefault(), 1.0, 100.0);
            Assert.NotNull(step.Detail);
            Assert.Contains("Processed", step.Detail, StringComparison.Ordinal);
        }

        OperationProgressMessage last = messages[^1];
        Assert.Equal(OperationState.Completed, last.Operation.State);
        Assert.Equal((double?)100.0, last.Operation.ProgressPercent);
        Assert.Equal("Imported 5 item(s)", last.Operation.Detail);
    }

    private sealed class FakeUiDeliveryBus : IUiDeliveryBus
    {
        private readonly ConcurrentQueue<object> _messages = new();

        public IReadOnlyList<TMessage> GetMessages<TMessage>() where TMessage : class =>
            _messages.OfType<TMessage>().ToList();

        public void Post<TMessage>(TMessage message) where TMessage : class =>
            _messages.Enqueue(message);

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class
        {
            ct.ThrowIfCancellationRequested();
            _messages.Enqueue(message);
            return Task.CompletedTask;
        }

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            uiAction();
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class =>
            NoOpDisposable.Instance;

        private sealed class NoOpDisposable : IDisposable
        {
            public static readonly NoOpDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
