using Maswadda.App.Actions;
using Maswadda.App.Launcher.Tools;
using Maswadda.App.ViewModels;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>"Start …" for every environment and "Stop all services" in the command palette, also without a card on the pad.</summary>
public sealed class EnvironmentCommands(MainViewModel main, LauncherCatalog catalog, LauncherRunner runner, INotificationCenter notifications, LauncherToolsHost tools)
{
    public void Attach()
    {
        main.CommandEntryProviders.Add(CommandEntries);
        tools.AppOf = id => runner.AppOf(id)?.Name;

        // Only reads: what was set up, and which services still run.
        _ = Task.Run(async () =>
        {
            try
            {
                await runner.LoadAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                notifications.ReportCrash("Environment", ex);
            }
        });
    }

    public IEnumerable<QuickOpenEntry> CommandEntries()
    {
        LauncherData data = catalog.Data;
        foreach (LauncherEnvironment environment in data.Environments)
        {
            yield return Entry($"Launch {environment.Name}", "Starts the services of this environment one after another", () => LaunchAsync(environment));
        }

        if (data.Apps.Any(a => runner.StatusOf(a.Id).IsAlive))
        {
            yield return Entry("Stop all services", "Ends every service that Maswadda started, with everything it started", StopAllAsync);
        }
    }

    private QuickOpenEntry Entry(string title, string text, Func<Task> run)
    {
        var command = new AsyncRelayCommand(run, onError: ex => notifications.ReportCrash(title, ex));
        return new QuickOpenEntry(QuickOpenKind.Command, "CMD", title, text, null, () => command.Execute(null)) { Group = QuickOpenViewModel.CommandsGroup };
    }

    private async Task LaunchAsync(LauncherEnvironment environment)
    {
        LauncherLaunchResult result = await runner.LaunchAsync(environment.Apps, main.Board.ActiveBoard?.Id ?? Guid.Empty);
        Report(environment.Name, result.Problems, $"{result.Started} started.");
    }

    private async Task StopAllAsync() =>
        Report("Environment", await runner.StopAllAsync([.. catalog.Data.Apps.Where(a => runner.StatusOf(a.Id).IsAlive).Select(a => a.Id)]), "Every service is stopped.");

    private void Report(string title, IReadOnlyList<string> problems, string done) =>
        notifications.Publish(title, problems.Count == 0 ? done : string.Join('\n', problems), problems.Count == 0 ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Feature);
}
