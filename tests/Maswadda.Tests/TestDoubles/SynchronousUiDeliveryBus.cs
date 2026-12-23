using Maswadda.Application.Ports;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Delivery bus that runs every message and UI action inline on the calling thread.</summary>
public sealed class SynchronousUiDeliveryBus : IUiDeliveryBus
{
    private readonly Dictionary<Type, List<Delegate>> _subscriptions = [];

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
        if (!_subscriptions.TryGetValue(typeof(TMessage), out List<Delegate>? handlers))
        {
            handlers = [];
            _subscriptions[typeof(TMessage)] = handlers;
        }

        handlers.Add(handler);
        return new Subscription(() => handlers.Remove(handler));
    }

    private void Dispatch<TMessage>(TMessage message) where TMessage : class
    {
        if (_subscriptions.TryGetValue(typeof(TMessage), out List<Delegate>? handlers))
        {
            foreach (Action<TMessage> handler in handlers.OfType<Action<TMessage>>().ToArray())
            {
                handler(message);
            }
        }
    }

    private sealed class Subscription(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
