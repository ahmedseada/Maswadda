using System.ComponentModel;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

using Maswadda.App.Validation;
using Maswadda.Infrastructure.Launcher;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>The app's timers and reminders as signals for the Event cards: the ONE scheduler, no timer of their own.</summary>
public sealed class ScheduledTimeSignals(ScheduledAlertService scheduler, IUiDeliveryBus bus) : ITimeSignals
{
    public IDisposable EveryMinute(Action tick) => new OnUi(bus, () => scheduler.SubscribeLive(tick, LiveTickRate.Minute));

    public IDisposable Alerts(Action<ScheduledAlert> due) => new OnUi(bus, () =>
    {
        scheduler.Alerted += due;
        return new End(() => scheduler.Alerted -= due);
    });

    /// <summary>The scheduler lives on the thread of the window; the engine does not wait for it.</summary>
    private sealed class OnUi : IDisposable
    {
        private readonly IUiDeliveryBus _bus;
        private IDisposable? _subscription;
        private bool _ended;

        public OnUi(IUiDeliveryBus bus, Func<IDisposable> subscribe)
        {
            _bus = bus;
            _ = bus.RunOnUiAsync(() =>
            {
                if (!_ended)
                {
                    _subscription = subscribe();
                }
            });
        }

        public void Dispose() => _ = _bus.RunOnUiAsync(() =>
        {
            _ended = true;
            _subscription?.Dispose();
            _subscription = null;
        });
    }

    private sealed class End(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}

/// <summary>The open pad, also in app windows, for a hook that writes to one of its cards or has something to say.</summary>
public sealed class AutomationWindow(BoardViewModel board, IUiDeliveryBus bus, INotificationCenter notifications, Func<IEnumerable<BoardViewModel>>? appWindows = null) : IAutomationWindow
{
    public Task CommitEditsAsync(Guid padId, Guid cardId) => bus.RunOnUiAsync(async () =>
    {
        foreach (BoardViewModel open in (appWindows?.Invoke() ?? []).Prepend(board).ToList())
        {
            if (open.ActiveBoard?.Id == padId && open.Items.FirstOrDefault(i => i.Id == cardId) is { IsEditing: true } card)
            {
                await ((IElementHost)open).CommitElementEditAsync(card); // saved, and still being edited
            }
        }
    });

    public void Notify(string title, string text, Guid padId, Guid cardId) =>
        notifications.Publish(title, text, ToastSeverity.Info, NotificationCategory.Feature);

    public async Task<RepositoryControlSwitch?> ChangesOfAsync(Guid padId, Guid cardId)
    {
        RepositoryControlSwitch? found = null;
        await bus.RunOnUiAsync(() => found = (appWindows?.Invoke() ?? []).Prepend(board).Where(b => b.ActiveBoard?.Id == padId && !b.IsGuestPad)
            .SelectMany(b => b.Items).OfType<RepositoryElementViewModel>().FirstOrDefault(c => c.Id == cardId)?.Control).ConfigureAwait(false);
        return found;
    }
}

/// <summary>Builds and starts the engine behind the Event and Hook cards, and tells it which pads are open.</summary>
public static class AutomationHost
{
    public static IServiceCollection AddAutomation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ITimeSignals, ScheduledTimeSignals>();
        services.AddSingleton<IAutomationWindow>(sp => new AutomationWindow(
            sp.GetRequiredService<BoardViewModel>(), sp.GetRequiredService<IUiDeliveryBus>(), sp.GetRequiredService<INotificationCenter>(),
            () => sp.GetService<AppWindows.AppWindowsHost>()?.Windows.Select(w => w.ViewModel.Board) ?? []));
        services.AddSingleton<ICardRunner, ApiRequestRunner>();
        services.AddSingleton<ICardRunner>(sp => sp.GetRequiredService<RequestChainRunner>());
        services.AddSingleton<ICardRunner, EnvironmentRunner>();
        services.AddSingleton<ICardRunner, CommandRunner>();
        services.AddSingleton<ICardRunner, McpToolRunner>();
        services.AddSingleton<CardHooksHost>();
        services.AddSingleton(sp => new AgentRuns(sp.GetService<IUiStateStore>()));
        services.AddSingleton(sp => new AutomationEngine(new AutomationParts(
            new AutomationSwitches(sp.GetRequiredService<IUiStateStore>()),
            sp.GetRequiredService<ICanvasItemRepository>(),
            sp.GetRequiredService<IConnectionRepository>(),
            sp.GetRequiredService<IBoardRepository>(),
            sp.GetRequiredService<ICanvasChangeHistory>(),
            sp.GetRequiredService<IDateTimeProvider>(),
            new HookActions(
                sp.GetRequiredService<ICanvasItemRepository>(), sp.GetRequiredService<IConnectionRepository>(), sp.GetRequiredService<ICanvasChangeHistory>(),
                sp.GetRequiredService<IDateTimeProvider>(), sp.GetRequiredService<IAutomationWindow>(), sp.GetService<IAiTextAssistant>(), sp.GetService<ICardLanguagePort>()),
            sp.GetRequiredService<ILogger<AutomationEngine>>())
        {
            Runners = [.. sp.GetServices<ICardRunner>()],
            Time = sp.GetService<ITimeSignals>(),
            Models = sp.GetService<IModelEventSource>(),
            Agents = sp.GetRequiredService<AgentRuns>(),
            Repositories = new RepositoryEvents(sp.GetServices<IRepositoryPort>(), sp.GetRequiredService<IDateTimeProvider>(), sp.GetServices<IRepositorySignIn>()),
            Changes = sp.GetService<RepositoryControl>(),
            Window = sp.GetRequiredService<IAutomationWindow>(),
            Git = new GitRepository(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create()))
        }));
        return services;
    }

    /// <summary>Once the window and the first pad are up. Nothing is watched when no card is switched on.</summary>
    public static void StartAutomation(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.GetService<AutomationEngine>() is not { } engine || provider.GetService<MainViewModel>() is not { } main)
        {
            return;
        }

        Follow(engine, main, provider.GetService<AppWindows.AppWindowsHost>());
        ILogger? logger = provider.GetService<ILogger<AutomationEngine>>();
        _ = Task.Run(async () =>
        {
            try
            {
                await engine.StartAsync();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "The Event and Hook cards could not be started.");
            }
        });
    }

    private static void Follow(AutomationEngine engine, MainViewModel main, AppWindows.AppWindowsHost? apps)
    {
        void Tell()
        {
            HashSet<Guid> open = [.. main.OpenPads.Select(t => t.PadId)];
            if (main.Board.ActiveBoard is { } active)
            {
                open.Add(active.Id);
            }

            open.UnionWith(apps?.OpenPads ?? []); // the one engine works for all windows

            engine.SetOpenPads(open);
        }

        if (apps is not null)
        {
            apps.OpenPadsChanged += (_, _) => Tell();
        }

        main.OpenPads.CollectionChanged += (_, _) => Tell();
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPad))
            {
                Tell();
            }
        };
        main.PadDeleted += (_, pad) => engine.ForgetPad(pad);
        main.Board.PropertyChanged += (object? _, PropertyChangedEventArgs e) =>
        {
            if (e.PropertyName == nameof(BoardViewModel.ProjectFolder))
            {
                engine.Recheck();
            }
        };
        Tell();
    }
}
