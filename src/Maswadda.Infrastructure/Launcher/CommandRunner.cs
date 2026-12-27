using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>
/// Runs the command of a Command card for a hook, as its Run button does and only when the user of this computer wrote or allowed
/// that command on the card. A hook never allows a command. The event's text is not used: it must never reach a shell.
/// </summary>
public sealed class CommandRunner(CommandRuns runs, CommandApprovals approvals, PadVariables variables, IBoardRepository pads) : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.Command;

    public async Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        CommandElementCore core = CommandElementCore.Load(card.TextContent);
        return core.IsEmpty || await FolderAsync(core, card.BoardId, ct).ConfigureAwait(false) is not { } folder ? null
            : $"{CommandElementCore.Visible(variables.Fill(core.Command, card.BoardId))}\nin {CommandElementCore.Visible(folder)}";
    }

    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (runs.Find(card.Id) is { IsRunning: true })
        {
            return CardRunResult.Failed("It is still running.");
        }

        try
        {
            (string text, string folder, IReadOnlyList<string> secrets) = await PrepareAsync(card, ct).ConfigureAwait(false);
            CommandRun run = await runs.StartAsync(card.Id, text, folder, secrets, ct).ConfigureAwait(false);
            try
            {
                await run.Ended.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                run.Stop();
                throw;
            }

            CommandView view = run.Look();
            return view.WasStopped ? CardRunResult.Failed("stopped") : view.ExitCode == 0 ? CardRunResult.Ok("exit code 0") : CardRunResult.Failed($"exit code {view.ExitCode}");
        }
        catch (LauncherException ex)
        {
            return CardRunResult.Failed(ex.Message);
        }
    }

    /// <summary>The command of the card with its values, when the user of this computer wrote or allowed it there.</summary>
    /// <exception cref="LauncherException">It cannot run; the message says why.</exception>
    public async Task<(string Command, string Folder, IReadOnlyList<string> Secrets)> PrepareAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        CommandElementCore core = CommandElementCore.Load(card.TextContent);
        if (core.IsEmpty || await FolderAsync(core, card.BoardId, ct).ConfigureAwait(false) is not { } folder)
        {
            throw new LauncherException("It has no command or no folder.");
        }

        if (!await approvals.HasAsync(core.Mark, ct).ConfigureAwait(false))
        {
            throw new LauncherException("You did not write this command on this computer. Click Run on its card once and answer its question.");
        }

        (string text, IReadOnlyList<string> secrets, IReadOnlyList<string> missing) = FillForRun(variables, core.Command, card.BoardId);
        return missing.Count == 0 ? (text, folder, secrets) : throw new LauncherException($"No value for {string.Join(", ", missing)}.");
    }

    /// <summary>Puts the values in for one start alone; they are neither stored nor logged.</summary>
    public static (string Text, IReadOnlyList<string> Secrets, IReadOnlyList<string> Missing) FillForRun(PadVariables? variables, string command, Guid padId)
    {
        List<string> secrets = [];
        List<string> missing = [];
        string text = VariableSyntax.Replace(command, name =>
        {
            PadVariable? variable = variables?.Find(name, padId);
            string? value = variable is null ? null : variables!.Reveal(variable);
            if (value is null)
            {
                missing.Add(name);
            }
            else if (variable!.IsSecret)
            {
                secrets.Add(value);
            }

            return value;
        });
        return (text, secrets, missing);
    }

    private async Task<string?> FolderAsync(CommandElementCore core, Guid padId, CancellationToken ct) =>
        core.Data.Folder ?? ((await pads.GetByIdAsync(padId, ct).ConfigureAwait(false))?.ProjectFolder is { Length: > 0 } folder ? folder : null);
}
