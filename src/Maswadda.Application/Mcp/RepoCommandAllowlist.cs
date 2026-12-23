using Maswadda.Application.Validation;

namespace Maswadda.Application.Mcp;

/// <summary>
/// The allowlist the shared sandbox (<see cref="ISandboxedCommandRunner"/>) checks for maswadda_repo_command: the
/// validation defaults (dotnet build/test, npm, cargo, ...) with git limited to read-only inspection (status, diff,
/// log, show, ls-files, grep, blame) and the pager/monitor switches Idrak's coding rules put before the subcommand.
/// Defence in depth: Idrak's <c>CodingTools</c> already refuses dangerous git options before the sandbox sees them.
/// </summary>
public static class RepoCommandAllowlist
{
    public static IReadOnlyList<string> ReadOnlyGitVerbs { get; } = ["status", "diff", "log", "show", "ls-files", "grep", "blame"];

    private static readonly string[] RefusedGitOptions =
        ["--output", "--ext-diff", "--textconv", "--exec", "--upload-pack", "--receive-pack", "--no-index", "--contents", "--open-files-in-pager", "--config-env"];

    private static readonly HashSet<string> AllowedGitConfig = new(StringComparer.OrdinalIgnoreCase) { "core.pager", "core.fsmonitor", "core.quotepath" };

    public static CommandAllowlist Create() =>
        new([.. CommandAllowlist.DefaultRules().Where(r => r.Name != "git"), new CommandAllowlist.Rule("git", GitArguments, UserSelectable: false)]);

    private static string? GitArguments(IReadOnlyList<string> args)
    {
        int i = 0;
        while (i < args.Count && args[i] is "--no-pager" or "-c")
        {
            if (args[i] == "-c")
            {
                if (i + 1 >= args.Count || !AllowedGitConfig.Contains(args[i + 1].Split('=', 2)[0]))
                {
                    return $"git -c {(i + 1 < args.Count ? args[i + 1] : string.Empty)} is not allowed.";
                }

                i += 2;
                continue;
            }

            i++;
        }

        if (i >= args.Count || !ReadOnlyGitVerbs.Contains(args[i]))
        {
            return $"only read-only git ({string.Join(", ", ReadOnlyGitVerbs)}) is allowed.";
        }

        string? refused = args.Skip(i + 1).TakeWhile(a => a != "--")
            .FirstOrDefault(a => RefusedGitOptions.Any(o => a.Equals(o, StringComparison.Ordinal) || a.StartsWith(o + "=", StringComparison.Ordinal)) || a == "-O");
        return refused is null ? null : $"git option '{refused}' can write files or start programs and is not allowed.";
    }
}
