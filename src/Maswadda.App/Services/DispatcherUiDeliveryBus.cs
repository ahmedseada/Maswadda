using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>
/// Thread-safe UI delivery bus backed by an unbounded MPSC <see cref="Channel{T}"/>
/// that batches work onto the WPF <see cref="Dispatcher"/> and isolates every subscriber failure.
/// </summary>
public sealed class DispatcherUiDeliveryBus : IUiDeliveryBus, IAsyncDisposable
{
    private const int MaxBatchSize = 64;

    private readonly ILogger<DispatcherUiDeliveryBus> _logger;
    private readonly Channel<DeliveryEnvelope> _channel;
    private readonly Dictionary<Type, List<Delegate>> _subscribers = [];
    private readonly Lock _subscriberLock = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _pumpTask;
    private int _disposed;

    public DispatcherUiDeliveryBus(ILogger<DispatcherUiDeliveryBus> logger)
    {
        _logger = logger;
        _channel = Channel.CreateUnbounded<DeliveryEnvelope>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _pumpTask = Task.Run(PumpLoopAsync);
    }

    /// <inheritdoc />
    public void Post<TMessage>(TMessage message) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var envelope = new DeliveryEnvelope(() => DispatchToSubscribers(message), null);
        if (!_channel.Writer.TryWrite(envelope))
        {
            _logger.LogDebug("Dropped posted message {MessageType} because delivery bus is closed.", typeof(TMessage).Name);
        }
    }

    /// <inheritdoc />
    public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(message);
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration ctr = default;
        if (ct.CanBeCanceled)
        {
            ctr = ct.Register(static state =>
            {
                if (state is TaskCompletionSource source)
                {
                    source.TrySetCanceled();
                }
            }, tcs);
        }

        var envelope = new DeliveryEnvelope(() => DispatchToSubscribers(message), tcs, ctr);
        if (!_channel.Writer.TryWrite(envelope))
        {
            envelope.Complete();
        }

        return tcs.Task;
    }

    /// <inheritdoc />
    public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(uiAction);
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration ctr = default;
        if (ct.CanBeCanceled)
        {
            ctr = ct.Register(static state =>
            {
                if (state is TaskCompletionSource source)
                {
                    source.TrySetCanceled();
                }
            }, tcs);
        }

        var envelope = new DeliveryEnvelope(uiAction, tcs, ctr);
        if (!_channel.Writer.TryWrite(envelope))
        {
            envelope.Complete();
        }

        return tcs.Task;
    }

    /// <inheritdoc />
    public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        Type key = typeof(TMessage);

        lock (_subscriberLock)
        {
            if (!_subscribers.TryGetValue(key, out List<Delegate>? list))
            {
                list = [];
                _subscribers[key] = list;
            }

            list.Add(handler);
        }

        return new SubscriptionToken(this, key, handler);
    }

    private void Unsubscribe(Type messageType, Delegate handler)
    {
        lock (_subscriberLock)
        {
            if (_subscribers.TryGetValue(messageType, out List<Delegate>? list))
            {
                list.Remove(handler);
                if (list.Count == 0)
                {
                    _subscribers.Remove(messageType);
                }
            }
        }
    }

    private async Task PumpLoopAsync()
    {
        var batch = new List<DeliveryEnvelope>(MaxBatchSize);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < MaxBatchSize && _channel.Reader.TryRead(out DeliveryEnvelope? item))
                {
                    batch.Add(item);
                }

                if (batch.Count == 0)
                {
                    continue;
                }

                await DispatchBatchAsync(batch).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected failure in UI delivery bus pump loop.");
        }
        finally
        {
            while (_channel.Reader.TryRead(out DeliveryEnvelope? remaining))
            {
                remaining.Complete();
            }
        }
    }

    private async Task DispatchBatchAsync(List<DeliveryEnvelope> batch)
    {
        Dispatcher? dispatcher = TryGetActiveDispatcher();
        if (dispatcher is not null)
        {
            try
            {
                await dispatcher.InvokeAsync(
                    () => ExecuteBatchSafely(batch),
                    DispatcherPriority.Normal,
                    _shutdownCts.Token);
                return;
            }
            catch (OperationCanceledException)
            {
                CompleteBatchWithoutExecuting(batch);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dispatcher invocation failed for UI delivery batch.");
                CompleteBatchWithoutExecuting(batch);
                return;
            }
        }

        // Unit-test / headless fallback when Application.Current is null.
        ExecuteBatchSafely(batch);
    }

    private static Dispatcher? TryGetActiveDispatcher()
    {
        try
        {
            Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return null;
            }

            return dispatcher;
        }
        catch
        {
            return null;
        }
    }

    private void ExecuteBatchSafely(List<DeliveryEnvelope> batch)
    {
        foreach (DeliveryEnvelope envelope in batch)
        {
            try
            {
                if (!envelope.IsCanceled)
                {
                    envelope.Action();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception inside UI delivery action.");
            }
            finally
            {
                envelope.Complete();
            }
        }
    }

    private static void CompleteBatchWithoutExecuting(List<DeliveryEnvelope> batch)
    {
        foreach (DeliveryEnvelope envelope in batch)
        {
            envelope.Complete();
        }
    }

    private void DispatchToSubscribers<TMessage>(TMessage message) where TMessage : class
    {
        Delegate[] snapshot;
        lock (_subscriberLock)
        {
            if (!_subscribers.TryGetValue(typeof(TMessage), out List<Delegate>? list) || list.Count == 0)
            {
                return;
            }

            snapshot = list.ToArray();
        }

        foreach (Delegate rawHandler in snapshot)
        {
            try
            {
                if (rawHandler is Action<TMessage> typedHandler)
                {
                    typedHandler(message);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UI subscriber threw while handling {MessageType}.", typeof(TMessage).Name);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        try
        {
            await _pumpTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring pump shutdown exception.");
        }
        finally
        {
            _shutdownCts.Dispose();
        }
    }

    private sealed class DeliveryEnvelope(
        Action action,
        TaskCompletionSource? completion,
        CancellationTokenRegistration registration = default)
    {
        public Action Action { get; } = action;
        public bool IsCanceled => completion?.Task.IsCanceled ?? false;

        public void Complete()
        {
            registration.Dispose();
            completion?.TrySetResult();
        }
    }

    private sealed class SubscriptionToken(DispatcherUiDeliveryBus owner, Type messageType, Delegate handler) : IDisposable
    {
        private int _unsubscribed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _unsubscribed, 1) == 0)
            {
                owner.Unsubscribe(messageType, handler);
            }
        }
    }
}
