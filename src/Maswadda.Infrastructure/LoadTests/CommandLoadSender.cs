using System.ComponentModel;
using Maswadda.Application.Launcher;
using Maswadda.Application.LoadTests;
using Maswadda.Infrastructure.Launcher;

namespace Maswadda.Infrastructure.LoadTests;

/// <summary>Starts one command over and over, as the Command card does: each in a job of its own, which ends with everything it started. What it writes is thrown away.</summary>
internal sealed class CommandLoadSender(string command, string folder, IReadOnlyList<string> secrets) : ILoadSender
{
    private readonly LauncherCommand _start = LauncherCommand.Create(new LauncherApp { Path = folder, StartCommand = command }, type: null);

    public async Task<LoadAnswer?> SendAsync(LoadBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ct.ThrowIfCancellationRequested();
        if (!budget.Take())
        {
            return null;
        }

        CommandRun run;
        try
        {
            run = new CommandRun(_start, job: null, secrets);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new LoadAnswer(0, "Windows could not start it");
        }

        using (run)
        {
            await run.Ended.WaitAsync(ct).ConfigureAwait(false);
            CommandView view = run.Look();
            return new LoadAnswer(view.Duration.TotalMilliseconds, view.ExitCode == 0 ? null : $"Exit code {view.ExitCode}");
        }
    }

    public void Dispose()
    {
        // Every run was ended by the call that started it.
    }
}
