using Idrak.Abstraction;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>
/// Repo commands with Idrak's coding rules (<see cref="CodingTools.ExecuteAsync"/>: no shell, only the allowed
/// programs, git limited to read-only subcommands with refused options and no pager), executed by the ONE shared
/// sandbox (<see cref="ISandboxedCommandRunner"/>: allowlist, job object, scrubbed environment, output cap) plugged
/// into Idrak's <see cref="ICommandSandbox"/> extension point. Read-only git runs in the pinned folder; anything else
/// (build, test) runs in an isolated workspace (<see cref="IIsolatedWorkspaceFactory"/>: temp git worktree or
/// filtered copy) so the user's folder is never touched. Without the sandbox, Idrak's own process sandbox is used.
/// </summary>
public sealed class IdrakRepoCommandRunner(ISandboxedCommandRunner? runner = null, IIsolatedWorkspaceFactory? workspaces = null) : IRepoCommandRunner
{
    private const int MaxOutputCharacters = 12_000;

    public async Task<RepoCommandResult> RunAsync(
        string workingDirectory,
        string commandLine,
        IReadOnlyList<string> allowedPrograms,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        string program = Path.GetFileNameWithoutExtension(CommandLineText.Split(commandLine).FirstOrDefault() ?? string.Empty);
        bool inPlace = program.Equals("git", StringComparison.OrdinalIgnoreCase) || workspaces is null;
        IIsolatedWorkspace? workspace = inPlace
            ? null
            : await workspaces!.CreateFromFolderAsync(workingDirectory, new IsolatedWorkspaceOptions { Purpose = "mcp-repo-command" }, null, ct).ConfigureAwait(false);
        try
        {
            var tools = new CodingTools(workspace?.RootPath ?? workingDirectory, new CodingToolOptions
            {
                Commands = [.. allowedPrograms],
                CommandTimeout = timeout,
                MaxOutputCharacters = MaxOutputCharacters,
                Languages = CodingLanguages.None
            }, runner is null ? null : new SandboxBridge(runner, workspace?.TempDirectory));
            CommandResult result = await tools.ExecuteAsync(commandLine, ".", timeout, ct).ConfigureAwait(false);
            string where = workspace is null ? string.Empty : $"(ran in an isolated {workspace.Kind} workspace; your folder was not changed)\n";
            return new RepoCommandResult(result.ExitCode, result.TimedOut, where + result.Output, result.Duration, result.Refused);
        }
        finally
        {
            if (workspace is not null)
            {
                await workspace.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Idrak's sandbox contract over the shared sandboxed runner.</summary>
    internal sealed class SandboxBridge(ISandboxedCommandRunner runner, string? tempDirectory) : ICommandSandbox
    {
        public string Name => "maswadda";

        public string Summary => "Maswadda's shared sandbox: allowlist, job object, scrubbed environment, output cap.";

        public string? Check(CommandLimits limits) => null;

        public async ValueTask<CommandResult> RunAsync(IReadOnlyList<string> command, string directory, CommandLimits limits, CancellationToken cancellationToken = default)
        {
            string name = Path.GetFileNameWithoutExtension(command[0]);
            if (limits.Programs is { } programs && !programs.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return new CommandResult(null, false, $"'{name}' is not an allowed program (allowed: {string.Join(", ", programs)}).", TimeSpan.Zero, true);
            }

            IProgress<string>? live = limits.Output is { } output ? new Progress<string>(output) : null;
            SandboxRunResult result = await runner.RunAsync(new SandboxCommand(command[0], [.. command.Skip(1)], directory)
            {
                Timeout = limits.Time,
                MaxOutputChars = limits.MaxOutputCharacters,
                TempDirectory = tempDirectory,
                ExtraEnvironment = limits.Environment
            }, live, cancellationToken).ConfigureAwait(false);
            return result.WasRefused
                ? new CommandResult(null, false, result.Refusal!, TimeSpan.Zero, true)
                : new CommandResult(result.ExitCode, result.TimedOut, result.Output, result.Duration, false) { Stopped = result.Cancelled };
        }
    }
}
