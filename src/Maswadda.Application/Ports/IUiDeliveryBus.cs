namespace Maswadda.Application.Ports;

/// <summary>Severity level for non-blocking UI status notifications delivered through the bus.</summary>
public enum ToastSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

/// <summary>Category for messages tracked in the Notification Center.</summary>
public enum NotificationCategory
{
    System = 0,
    Feature = 1,
    Update = 2,
    Communication = 3,
    Crash = 4
}

/// <summary>Immutable notification record stored in the Notification Center.</summary>
public sealed record NotificationItem(
    Guid Id,
    string Title,
    string Message,
    ToastSeverity Severity,
    NotificationCategory Category,
    DateTimeOffset Timestamp,
    string? Details = null,
    bool IsRead = false);

/// <summary>Event raised from any worker thread to surface a toast and log into the Notification Center.</summary>
public sealed record StatusToastMessage(
    string Message,
    ToastSeverity Severity = ToastSeverity.Info,
    string? Details = null,
    string? Title = null,
    NotificationCategory Category = NotificationCategory.System);

/// <summary>Event raised when background work updates or finishes processing a canvas item.</summary>
public sealed record CanvasItemUpdatedMessage(Guid BoardId, Guid ItemId, string Source);

/// <summary>Event raised periodically or on completion by background audio/media tasks.</summary>
public sealed record RecordingStateMessage(bool IsRecording, TimeSpan Elapsed, string? ErrorMessage = null);

/// <summary>Event raised when a background worker encounters a recoverable fault.</summary>
public sealed record BackgroundFaultMessage(string OperationName, string UserMessage, Exception? Exception = null);

/// <summary>Application-wide notification hub storing history and raising active toast notifications.</summary>
public interface INotificationCenter
{
    void Publish(
        string title,
        string message,
        ToastSeverity severity = ToastSeverity.Info,
        NotificationCategory category = NotificationCategory.System,
        string? details = null);

    void ReportCrash(string context, Exception exception);
}

/// <summary>
/// Thread-safe delivery bus bridging background/worker threads and the UI dispatcher thread.
/// Guarantees deliveries never crash callers or the UI thread.
/// </summary>
public interface IUiDeliveryBus
{
    /// <summary>Posts a typed message from any thread for asynchronous UI-thread delivery.</summary>
    void Post<TMessage>(TMessage message) where TMessage : class;

    /// <summary>Asynchronously delivers a typed message and completes once UI handlers finish.</summary>
    Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class;

    /// <summary>Marshals an arbitrary UI mutation onto the UI thread safely.</summary>
    Task RunOnUiAsync(Action uiAction, CancellationToken ct = default);

    /// <summary>
    /// Marshals an asynchronous UI mutation onto the UI thread and completes only after the whole of it (every await
    /// inside it) has finished, so <c>await RunOnUiAsync(async () =&gt; ...)</c> no longer runs as a fire-and-forget
    /// <c>async void</c> lambda. Exceptions thrown inside it propagate to the caller.
    /// </summary>
    async Task RunOnUiAsync(Func<Task> uiWork, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(uiWork);
        Task? pending = null;
        await RunOnUiAsync(() => { pending = uiWork(); }, ct).ConfigureAwait(false);
        if (pending is not null)
        {
            await pending.ConfigureAwait(false);
        }
    }

    /// <summary>Subscribes a UI-thread handler for messages of type <typeparamref name="TMessage"/>.</summary>
    IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class;
}
