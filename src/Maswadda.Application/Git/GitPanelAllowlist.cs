using Maswadda.Application.Validation;

namespace Maswadda.Application.Git;

/// <summary>
/// What the Git window may run: git only, and only commands that read, that change the index (stage and unstage) or that make
/// one commit from a message file. No command here can change a file of the folder, move or delete a branch, or use the network.
/// </summary>
public static class GitPanelAllowlist
{
    private static readonly HashSet<string> ReadingVerbs = new(StringComparer.Ordinal) { "rev-parse", "status", "diff", "diff-tree", "log" };

    private static readonly HashSet<string> AllowedConfig = new(StringComparer.OrdinalIgnoreCase) { "core.fsmonitor", "core.quotepath", "log.showSignature" };

    private static readonly string[] RefusedOptions = ["--output", "--ext-diff", "--textconv", "--no-index", "--show-signature", "-O"];

    public static CommandAllowlist Create() => new([new CommandAllowlist.Rule("git", Check, UserSelectable: false)]);

    private static string? Check(IReadOnlyList<string> args)
    {
        int i = 0;
        while (i < args.Count && args[i] is "--no-pager" or "--literal-pathspecs" or "-c")
        {
            if (args[i] == "-c" && (++i >= args.Count || !AllowedConfig.Contains(args[i].Split('=', 2)[0])))
            {
                return "this setting is not allowed.";
            }

            i++;
        }

        string[] rest = [.. args.Skip(i)];
        string[] options = [.. rest.Skip(1).TakeWhile(a => a != "--")];
        bool pathsFromFile = options.Count(a => a.StartsWith("--pathspec-from-file=", StringComparison.Ordinal)) == 1 && options.Contains("--pathspec-file-nul");
        bool allowed = rest.FirstOrDefault() switch
        {
            { } verb when ReadingVerbs.Contains(verb) => !options.Any(a => RefusedOptions.Any(o => a == o || a.StartsWith(o + "=", StringComparison.Ordinal))),
            "add" => pathsFromFile && options.Length == 3 && options[0] == "-A",
            "restore" => pathsFromFile && options.Length == 3 && options[0] == "--staged",
            "rm" => pathsFromFile && options.Length == 6 && options[..4] is ["--cached", "-r", "-f", "-q"],
            "config" => rest is ["config", "--local", "--get", "remote.origin.url"], // only where the folder came from
            "commit" => rest is ["commit", "-F", _],
            _ => false
        };
        return allowed ? null : $"git {rest.FirstOrDefault()} is not allowed in this form.";
    }
}
