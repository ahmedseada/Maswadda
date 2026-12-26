using Maswadda.Application.Ports;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Delivery bus that runs every message and UI action on the test's thread, at once when it is called there.</summary>
public sealed class SynchronousUiDeliveryBus : IUiDeliveryBus
{
    private readonly TestThread? _window = TestThread.OfThisTest;

    private readonly Dictionary<Type, List<Delegate>> _subscriptions = [];

    public void Post<TMessage>(TMessage message) where TMessage : class => _ = _window.DoAsync(() => Dispatch(message), CancellationToken.None);

    public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class =>
        _window.DoAsync(() => Dispatch(message), ct);

    /// <summary>The thread of the window, for a test that has one of its own; else the test's thread is the window's.</summary>
    public System.Windows.Threading.Dispatcher? Window { get; set; }

    public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) =>
        Window is { } window && !window.CheckAccess()
            ? window.InvokeAsync(uiAction, System.Windows.Threading.DispatcherPriority.Normal, ct).Task
            : _window.DoAsync(uiAction, ct);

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
        if (Window is { } window && !window.CheckAccess())
        {
            window.Invoke(() => Dispatch(message));
            return;
        }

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
