using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Runs UI work inline on the calling thread (headless element tests).</summary>
public sealed class InlineUiDeliveryBus : IUiDeliveryBus
{
    public void Post<TMessage>(TMessage message) where TMessage : class
    {
    }

    public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

    public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        uiAction();
        return Task.CompletedTask;
    }

    public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new NoopSubscription();

    private sealed class NoopSubscription : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>Records published notifications and crashes.</summary>
public sealed class RecordingNotificationCenter : INotificationCenter
{
    public List<string> Published { get; } = [];

    public List<Exception> Crashes { get; } = [];

    public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null) =>
        Published.Add(title);

    public void ReportCrash(string context, Exception exception) => Crashes.Add(exception);
}

/// <summary>In-memory settings.</summary>
public sealed class InMemorySettingsService : ISettingsService
{
    public InMemorySettingsService(AppSettings? settings = null)
    {
        Current = settings ?? AppSettings.Default;
    }

    public AppSettings Current { get; private set; }

    public event Action<AppSettings>? SettingsChanged;

    public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        SettingsChanged?.Invoke(settings);
        return Task.CompletedTask;
    }

    public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        Current = AppSettings.Default;
        SettingsChanged?.Invoke(Current);
        return Task.FromResult(Current);
    }
}
