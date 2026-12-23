using Idrak.Abstraction;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>
/// Repo commands with Idrak's coding rules (<see cref="CodingTools.ExecuteAsync"/>: no shell, only the allowed
/// programs, git limited to read-only subcommands with refused options and no pager) executed by Maswadda's one
/// sandboxed runner (<see cref="ISandboxedCommandRunner"/>: job object, scrubbed environment, output cap), plugged into
/// Idrak's <see cref="ICommandSandbox"/> extension point. Read-only git runs in place; anything else (build, test) runs
/// in an isolated temporary copy of the pinned folder. Without the runner, Idrak's own process sandbox is used.
/// </summary>
public sealed class IdrakRepoCommandRunner(ISandboxedCommandRunner? runner = null) : IRepoCommandRunner
{
    private const int MaxOutputCharacters = 12_000;

    public async Task<RepoCommandResult> RunAsync(
        string workingDirectory,
        string commandLine,
        IReadOnlyList<string> allowedPrograms,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        var tools = new CodingTools(workingDirectory, new CodingToolOptions
        {
            Commands = [.. allowedPrograms],
            CommandTimeout = timeout,
            MaxOutputCharacters = MaxOutputCharacters,
            Languages = CodingLanguages.None
        }, runner is null ? null : new SandboxBridge(runner));
        CommandResult result = await tools.ExecuteAsync(commandLine, ".", timeout, ct).ConfigureAwait(false);
        return new RepoCommandResult(result.ExitCode, result.TimedOut, result.Output, result.Duration, result.Refused);
    }

    /// <summary>Idrak's sandbox contract over Maswadda's runner.</summary>
    internal sealed class SandboxBridge(ISandboxedCommandRunner runner) : ICommandSandbox
    {
        public string Name => "maswadda";

        public string Summary => "Maswadda's sandboxed runner: job object, scrubbed environment, isolated copy for builds and tests.";

        public string? Check(CommandLimits limits) => null;

        public async ValueTask<CommandResult> RunAsync(IReadOnlyList<string> command, string directory, CommandLimits limits, CancellationToken cancellationToken = default)
        {
            bool git = Path.GetFileNameWithoutExtension(command[0]).Equals("git", StringComparison.OrdinalIgnoreCase);
            SandboxedCommandResult result = await runner.RunAsync(new SandboxedCommandRequest
            {
                Executable = command[0],
                Arguments = [.. command.Skip(1)],
                WorkingDirectory = directory,
                AllowedRoots = [limits.Root ?? directory],
                AllowedExecutables = limits.Programs ?? [Path.GetFileNameWithoutExtension(command[0])],
                Timeout = limits.Time,
                MaxOutputCharacters = limits.MaxOutputCharacters,
                Isolation = git ? SandboxIsolation.InPlace : SandboxIsolation.IsolatedCopy,
                Environment = limits.Environment,
                OutputLine = limits.Output,
                Requester = "MCP repo command"
            }, cancellationToken).ConfigureAwait(false);
            return new CommandResult(result.ExitCode, result.TimedOut, result.Output, result.Duration, result.Refused);
        }
    }
}
