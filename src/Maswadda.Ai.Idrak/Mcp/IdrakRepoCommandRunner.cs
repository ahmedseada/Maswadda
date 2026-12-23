using Idrak.Abstraction;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>
/// Runs repo commands through Idrak's coding sandbox (<see cref="CodingTools.ExecuteAsync"/>): no shell, only the
/// allowed programs, git limited to read-only subcommands with refused options and no pager, a timeout, and output cut
/// in the middle when long.
/// </summary>
public sealed class IdrakRepoCommandRunner : IRepoCommandRunner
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
        });
        CommandResult result = await tools.ExecuteAsync(commandLine, ".", timeout, ct).ConfigureAwait(false);
        return new RepoCommandResult(result.ExitCode, result.TimedOut, result.Output, result.Duration, result.Refused);
    }
}
