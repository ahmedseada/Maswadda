namespace Maswadda.Application.Ports;

/// <summary>Lifecycle state of a tracked background or UI operation.</summary>
public enum OperationState
{
    Running = 0,
    Completed = 1,
    Failed = 2,
    Cancelled = 3
}

/// <summary>Snapshot of a running or recently finished operation shown in the UI progress tracker.</summary>
public sealed record TrackedOperation(
    Guid Id,
    string Title,
    string? Detail,
    double? ProgressPercent,
    OperationState State,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt)
{
    public bool IsIndeterminate => ProgressPercent is null;
}

/// <summary>Bus event delivered whenever a tracked operation starts, advances, or finishes.</summary>
public sealed record OperationProgressMessage(TrackedOperation Operation);

/// <summary>Scoped handle for reporting progress and completion of a single operation.</summary>
public interface IOperationHandle : IDisposable
{
    Guid OperationId { get; }
    void Report(double? progressPercent, string? detail = null);
    void Complete(string? detail = null);
    void Fail(string errorMessage, Exception? exception = null);
}

/// <summary>Tracks active operations across worker threads and publishes progress through <see cref="IUiDeliveryBus"/>.</summary>
public interface IOperationTracker
{
    IReadOnlyList<TrackedOperation> ActiveOperations { get; }
    IOperationHandle Begin(string title, string? detail = null, double? initialProgress = null);
}
