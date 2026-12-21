using System.Collections.Concurrent;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services;

/// <summary>Thread-safe operation progress tracker publishing updates over <see cref="IUiDeliveryBus"/>.</summary>
public sealed class OperationTracker : IOperationTracker
{
    private readonly ConcurrentDictionary<Guid, TrackedOperation> _active = new();
    private readonly IUiDeliveryBus? _bus;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<OperationTracker> _logger;

    public OperationTracker(
        IDateTimeProvider clock,
        ILogger<OperationTracker> logger,
        IUiDeliveryBus? bus = null)
    {
        _clock = clock;
        _logger = logger;
        _bus = bus;
    }

    public IReadOnlyList<TrackedOperation> ActiveOperations =>
        _active.Values.OrderBy(o => o.StartedAt).ToList();

    public IOperationHandle Begin(string title, string? detail = null, double? initialProgress = null)
    {
        DateTimeOffset now = _clock.UtcNow;
        double? clamped = initialProgress is double p ? Math.Clamp(p, 0.0, 100.0) : null;
        TrackedOperation op = new(
            Guid.NewGuid(),
            string.IsNullOrWhiteSpace(title) ? "Working..." : title.Trim(),
            detail,
            clamped,
            OperationState.Running,
            now,
            now);

        _active[op.Id] = op;
        Publish(op);
        return new Handle(this, op);
    }

    private void Update(Guid id, double? progressPercent, string? detail)
    {
        if (!_active.TryGetValue(id, out TrackedOperation? current))
        {
            return;
        }

        double? clamped = progressPercent is double p ? Math.Clamp(p, 0.0, 100.0) : current.ProgressPercent;
        TrackedOperation updated = current with
        {
            ProgressPercent = clamped,
            Detail = detail ?? current.Detail,
            UpdatedAt = _clock.UtcNow
        };
        _active[id] = updated;
        Publish(updated);
    }

    private void Finish(Guid id, OperationState finalState, string? detail, Exception? exception)
    {
        if (!_active.TryRemove(id, out TrackedOperation? current))
        {
            return;
        }

        TrackedOperation finished = current with
        {
            State = finalState,
            ProgressPercent = finalState == OperationState.Completed ? 100.0 : current.ProgressPercent,
            Detail = detail ?? current.Detail,
            UpdatedAt = _clock.UtcNow
        };

        if (finalState == OperationState.Failed)
        {
            _logger.LogError(exception, "Operation {Title} ({OperationId}) failed: {Detail}",
                finished.Title, finished.Id, finished.Detail);
        }

        Publish(finished);
    }

    private void Publish(TrackedOperation op)
    {
        try
        {
            _bus?.Post(new OperationProgressMessage(op));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to publish operation progress for {OperationId}", op.Id);
        }
    }

    private sealed class Handle : IOperationHandle
    {
        private readonly OperationTracker _owner;
        private int _finished;

        public Handle(OperationTracker owner, TrackedOperation op)
        {
            _owner = owner;
            OperationId = op.Id;
        }

        public Guid OperationId { get; }

        public void Report(double? progressPercent, string? detail = null)
        {
            if (Volatile.Read(ref _finished) == 0)
            {
                _owner.Update(OperationId, progressPercent, detail);
            }
        }

        public void Complete(string? detail = null)
        {
            if (Interlocked.Exchange(ref _finished, 1) == 0)
            {
                _owner.Finish(OperationId, OperationState.Completed, detail, null);
            }
        }

        public void Fail(string errorMessage, Exception? exception = null)
        {
            if (Interlocked.Exchange(ref _finished, 1) == 0)
            {
                _owner.Finish(OperationId, OperationState.Failed, errorMessage, exception);
            }
        }

        public void Dispose() => Complete();
    }
}
