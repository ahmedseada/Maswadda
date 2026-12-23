using Maswadda.App.Services;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.SystemServices;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Elements;

/// <summary>
/// App services that element view models and definitions may need beyond <see cref="ElementServices"/> (the secret
/// protector, the clock, the scheduled-alert service, the Mermaid renderer…). Definitions are created by the registry
/// with a parameterless constructor and <see cref="ElementDefinition.LoadCore"/> receives only stored text, so the
/// container is published here once at startup (<see cref="ElementAppServicesRegistration.UseElementAppServices"/>).
/// Every lookup is optional: in unit tests nothing is published and elements fall back to safe defaults or accept
/// explicit test doubles.
/// </summary>
// WAVE2-MERGE: D1-UI adds this for the new elements. If another branch adds a similar ambient lookup, keep one.
public static class ElementAppServices
{
    private static readonly IDateTimeProvider SystemClock = new SystemDateTimeProvider();
    private static IServiceProvider? _provider;

    /// <summary>Publishes the application container (called once by <see cref="App"/> after it is built).</summary>
    public static void Initialize(IServiceProvider? provider) => _provider = provider;

    /// <summary>The registered service, or null when none is registered or nothing was published (tests).</summary>
    public static T? Get<T>()
        where T : class
    {
        try
        {
            return _provider?.GetService(typeof(T)) as T;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The app clock (the system clock when nothing is published).</summary>
    public static IDateTimeProvider Clock => Get<IDateTimeProvider>() ?? SystemClock;
}

/// <summary>DI wiring for the services behind the Secret, Mermaid, Timer and Reminder elements.</summary>
public static class ElementAppServicesRegistration
{
    /// <summary>Registers the element notification service, the scheduled-alert service and the Mermaid renderer.</summary>
    public static IServiceCollection AddElementAppServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<TrayBalloonNotifier>();
        services.AddSingleton<IElementNotificationService, ElementNotificationService>();
        services.AddSingleton<IScheduledAlertTarget, BoardScheduledAlertTarget>();
        services.AddSingleton<IUiWakeTimer, DispatcherWakeTimer>();
        services.AddSingleton<ScheduledAlertService>();
        services.AddSingleton<MermaidRenderService>();
        services.AddSingleton<ISecretClipboard, WpfSecretClipboard>();
        return services;
    }

    /// <summary>Publishes the container to elements (call before the first pad loads).</summary>
    public static void UseElementAppServices(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ElementAppServices.Initialize(provider);
    }

    /// <summary>
    /// Starts the Timer/Reminder scheduler once the window and the first pad are up; its first check reports reminders
    /// that fell due while the app was closed.
    /// </summary>
    public static void StartElementAlerts(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider.GetService<ScheduledAlertService>()?.Start();
    }
}
