using System.Threading.Channels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Coalesced background multimodal enrichment queue (L2.21): extracts text from bulk dropped cards one after another
/// on a single background worker, reporting unified progress through <see cref="IOperationTracker"/>. Every step runs
/// on tiny, CPU-friendly paths: images through line OCR (<see cref="ISpatialVisionWorkflowPort"/>: projection line
/// segmentation plus a tiny CRNN reader), PDFs through their native text layer (no model), and audio through a tiny
/// Whisper (<see cref="ISpatialAudioWorkflowPort"/>). Text cards already carry their text and are skipped.
/// </summary>
public sealed class IdrakBatchEnrichmentQueueService : IBatchEnrichmentQueuePort, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ISpatialVisionWorkflowPort _vision;
    private readonly IVisionOcrPort _pdfText;
    private readonly ISpatialAudioWorkflowPort _audio;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakBatchEnrichmentQueueService> _logger;

    private readonly Channel<BatchEnrichItemRequest> _channel = Channel.CreateUnbounded<BatchEnrichItemRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;
    private readonly Lock _stateLock = new();

    private int _queued;
    private int _completed;
    private int _failed;
    private bool _isRunning;
    private TaskCompletionSource? _idleTcs;
    private int _disposed;
    private readonly IEcoModePort? _ecoMode;
    private readonly List<BatchEnrichItemRequest> _pending = [];
    private readonly HashSet<Guid> _cancelled = [];
    private volatile bool _paused;
    private TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IdrakBatchEnrichmentQueueService(
        ISettingsService settingsService,
        ISpatialVisionWorkflowPort vision,
        IVisionOcrPort pdfText,
        ISpatialAudioWorkflowPort audio,
        IOperationTracker operations,
        ILogger<IdrakBatchEnrichmentQueueService> logger,
        IEcoModePort? ecoMode = null)
    {
        _ecoMode = ecoMode;
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _vision = vision ?? throw new ArgumentNullException(nameof(vision));
        _pdfText = pdfText ?? throw new ArgumentNullException(nameof(pdfText));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _workerTask = Task.Run(ProcessLoopAsync);
    }

    /// <inheritdoc />
    public BatchEnrichProgressSnapshot CurrentProgress
    {
        get
        {
            lock (_stateLock)
            {
                bool ecoHold = _ecoMode?.ShouldDeferBackgroundWork == true;
                return new BatchEnrichProgressSnapshot(_queued, _completed, _failed, _isRunning)
                {
                    IsPaused = _paused || ecoHold,
                    PauseReason = _paused ? "Paused" : ecoHold ? "Waiting: eco mode pauses background AI on battery" : null
                };
            }
        }
    }

    /// <inheritdoc />
    public event Action<BatchEnrichProgressSnapshot>? ProgressChanged;

    /// <inheritdoc />
    public event Action<BatchItemEnrichedEvent>? ItemEnriched;

    /// <inheritdoc />
    public void EnqueueItems(IEnumerable<BatchEnrichItemRequest> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        int added = 0;
        lock (_stateLock)
        {
            foreach (BatchEnrichItemRequest item in items)
            {
                if (_channel.Writer.TryWrite(item))
                {
                    _pending.Add(item);
                    _cancelled.Remove(item.ItemId);
                    _queued++;
                    added++;
                }
            }

            if (added > 0)
            {
                _idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _isRunning = true;
            }
        }

        if (added > 0)
        {
            PublishProgress();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<BatchEnrichItemRequest> PendingItems
    {
        get
        {
            lock (_stateLock)
            {
                return [.. _pending];
            }
        }
    }

    /// <inheritdoc />
    public void Pause()
    {
        lock (_stateLock)
        {
            if (_paused)
            {
                return;
            }

            _paused = true;
            _resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        PublishProgress();
    }

    /// <inheritdoc />
    public void Resume()
    {
        lock (_stateLock)
        {
            _paused = false;
            _resumed.TrySetResult();
        }

        PublishProgress();
    }

    /// <inheritdoc />
    public void Cancel(Guid itemId)
    {
        lock (_stateLock)
        {
            if (_pending.RemoveAll(i => i.ItemId == itemId) > 0)
            {
                _cancelled.Add(itemId);
                _queued = Math.Max(0, _queued - 1);
            }
        }

        PublishProgress();
    }

    /// <inheritdoc />
    public void CancelAll()
    {
        lock (_stateLock)
        {
            foreach (BatchEnrichItemRequest item in _pending)
            {
                _cancelled.Add(item.ItemId);
            }

            _pending.Clear();
            _queued = 0;
        }

        PublishProgress();
    }

    /// <inheritdoc />
    public Task FlushAsync(CancellationToken ct = default)
    {
        Task? waitTask;
        lock (_stateLock)
        {
            if (!_isRunning && _queued == 0)
            {
                return Task.CompletedTask;
            }

            _idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waitTask = _idleTcs.Task;
        }

        return waitTask.WaitAsync(ct);
    }

    private async Task ProcessLoopAsync()
    {
        CancellationToken ct = _shutdownCts.Token;
        try
        {
            while (await _channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                using IOperationHandle op = _operations.Begin("Batch Multimodal Enrichment", "Processing queued items...", 10);
                int batchProcessed = 0;

                while (_channel.Reader.TryPeek(out _))
                {
                    ct.ThrowIfCancellationRequested();

                    // The user paused the queue: wait for Resume (nothing runs meanwhile).
                    if (_paused)
                    {
                        op.Report(null, "Paused");
                        Task resumed;
                        lock (_stateLock)
                        {
                            resumed = _resumed.Task;
                        }

                        await resumed.WaitAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    // Eco mode: background AI waits while the machine is on battery (it resumes on mains power).
                    if (_ecoMode?.ShouldDeferBackgroundWork == true)
                    {
                        op.Report(null, "Waiting: eco mode pauses background AI on battery");
                        await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                        continue;
                    }

                    if (!_channel.Reader.TryRead(out BatchEnrichItemRequest? item))
                    {
                        break;
                    }

                    bool skip;
                    lock (_stateLock)
                    {
                        skip = _cancelled.Remove(item.ItemId);
                        _pending.Remove(item);
                    }

                    if (skip)
                    {
                        PublishProgress();
                        continue;
                    }

                    try
                    {
                        await ProcessSingleItemAsync(item, ct).ConfigureAwait(false);
                        lock (_stateLock)
                        {
                            _completed++;
                            _queued = Math.Max(0, _queued - 1);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Batch enrichment item {ItemId} failed.", item.ItemId);
                        lock (_stateLock)
                        {
                            _failed++;
                            _queued = Math.Max(0, _queued - 1);
                        }
                    }

                    batchProcessed++;
                    BatchEnrichProgressSnapshot snap = CurrentProgress;
                    int total = Math.Max(1, snap.Completed + snap.Failed + snap.Queued);
                    double pct = 10.0 + 88.0 * ((double)(snap.Completed + snap.Failed) / total);
                    op.Report(pct, $"Enriched {batchProcessed} item(s) ({snap.Queued} remaining)");
                    PublishProgress();
                }

                lock (_stateLock)
                {
                    if (_queued == 0)
                    {
                        _isRunning = false;
                        _idleTcs?.TrySetResult();
                        _idleTcs = null;
                    }
                }

                op.Complete($"Batch finished ({batchProcessed} processed)");
                PublishProgress();
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
    }

    private async Task ProcessSingleItemAsync(BatchEnrichItemRequest item, CancellationToken ct)
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableBatchDropEnrichment)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
        {
            return;
        }

        string? extracted = item.ItemType switch
        {
            CanvasItemType.Image => await ReadImageTextAsync(item.FilePath, ct).ConfigureAwait(false),
            CanvasItemType.Pdf => await ReadPdfTextAsync(item.FilePath, ct).ConfigureAwait(false),
            CanvasItemType.Audio => await ReadAudioTextAsync(item.FilePath, ct).ConfigureAwait(false),
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(extracted))
        {
            ItemEnriched?.Invoke(new BatchItemEnrichedEvent(item.BoardId, item.ItemId, extracted.Trim()));
        }
    }

    private async Task<string?> ReadImageTextAsync(string path, CancellationToken ct)
    {
        AiResult<OcrLineOverlayResult> lines = await _vision.ExtractInteractiveOcrLinesAsync(path, ct).ConfigureAwait(false);
        return lines.IsSuccess ? lines.Value!.FullText : null;
    }

    private async Task<string?> ReadPdfTextAsync(string path, CancellationToken ct)
    {
        // For PDFs the OCR port reads the native text layer (no model involved).
        AiResult<string> text = await _pdfText.ExtractTextOrDescribeAsync(path, ct).ConfigureAwait(false);
        return text.IsSuccess ? text.Value : null;
    }

    private async Task<string?> ReadAudioTextAsync(string path, CancellationToken ct)
    {
        AiResult<IReadOnlyList<TimestampedTranscriptSegment>> segments =
            await _audio.TranscribeWithTimestampsAsync(path, ct).ConfigureAwait(false);
        return segments.IsSuccess ? string.Join(" ", segments.Value!.Select(x => x.Text)) : null;
    }

    private void PublishProgress() => ProgressChanged?.Invoke(CurrentProgress);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        _shutdownCts.Cancel();
        try
        {
            _workerTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Ignore shutdown wait issues.
        }

        _shutdownCts.Dispose();
        lock (_stateLock)
        {
            _idleTcs?.TrySetCanceled();
            _idleTcs = null;
        }
    }
}
