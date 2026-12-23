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

    public IdrakBatchEnrichmentQueueService(
        ISettingsService settingsService,
        ISpatialVisionWorkflowPort vision,
        IVisionOcrPort pdfText,
        ISpatialAudioWorkflowPort audio,
        IOperationTracker operations,
        ILogger<IdrakBatchEnrichmentQueueService> logger)
    {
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
                return new BatchEnrichProgressSnapshot(_queued, _completed, _failed, _isRunning);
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

                while (_channel.Reader.TryRead(out BatchEnrichItemRequest? item))
                {
                    ct.ThrowIfCancellationRequested();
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
