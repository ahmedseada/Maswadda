using Maswadda.App.Services;
using Maswadda.App.Validation;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.SystemServices;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Elements;

/// <summary>
/// DI wiring for the app services behind the Secret, Mermaid, Timer and Reminder elements. Elements reach them through
/// <c>CanvasItemViewModel.GetAppService&lt;T&gt;()</c> (definitions: <c>context.Board.AppServices</c>).
/// </summary>
public static class ElementAppServicesRegistration
{
    /// <summary>The system clock, for definitions that load a clock-based core without app services (copy, search).</summary>
    public static IDateTimeProvider SystemClock { get; } = new SystemDateTimeProvider();

    /// <summary>Registers the ONE element notification service, the ONE scheduled-alert service and the Mermaid renderer.</summary>
    public static IServiceCollection AddElementAppServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<TrayBalloonNotifier>();
        services.AddSingleton<IElementNotificationService, ElementNotificationService>();
        services.AddSingleton<IScheduledAlertTarget, BoardScheduledAlertTarget>();
        services.AddSingleton<IUiWakeTimer, DispatcherWakeTimer>();
        services.AddSingleton<ScheduledAlertService>();
        services.AddSingleton<MermaidRenderService>();
        services.AddSingleton(_ => new CodeToolFormatter(new ProcessSandboxedCommandRunner(CodeToolFormatter.Allowed)));
        services.AddSingleton<ISecretClipboard, WpfSecretClipboard>();
        services.AddAutomation();
        return services;
    }

    /// <summary>
    /// Starts the Timer/Reminder scheduler once the window and the first pad are up; its first check reports reminders
    /// that fell due while the app was closed.
    /// </summary>
    public static void StartElementAlerts(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider.GetService<ScheduledAlertService>()?.Start();
        provider.StartAutomation();
        _ = provider.GetService<TestServerRuns>()?.CleanUpAsync(); // what a crash left of them
    }
}
