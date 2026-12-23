namespace Maswadda.Application.Validation;

/// <summary>
/// The programs the sandbox may start and, per program, the argument shapes it may receive. Nothing else runs:
/// no shells (cmd, PowerShell, bash), no inline code (<c>python -c</c>, <c>node -e</c>), no "run anything" verbs
/// (<c>dotnet exec</c>, <c>npm exec</c>, <c>go test -exec</c>, <c>cargo --config</c>). Programs are resolved to an
/// absolute path on PATH (never inside the folder being tested, so a planted <c>dotnet.exe</c> is ignored) or given
/// as an absolute path to an allowlisted program (e.g. a project's own virtual-env python).
/// </summary>
public sealed class CommandAllowlist
{
    private static readonly string[] ExecutableExtensions = [".com", ".exe", ".bat", ".cmd"];
    private static readonly char[] BatchUnsafeCharacters = ['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n'];

    /// <summary>Branches an isolated workspace may create and delete in a user's repository.</summary>
    public const string WorkspaceBranchPrefix = "maswadda/";

    private readonly Dictionary<string, Rule> _rules;
    private readonly Func<string, string?> _environment;
    private readonly Func<string, bool> _fileExists;

    /// <summary>One allowed program: its name (no extension) and the check its arguments must pass.</summary>
    /// <param name="Name">File name without extension, e.g. <c>dotnet</c>.</param>
    /// <param name="CheckArguments">Returns null when the arguments are allowed, else the reason they are not.</param>
    /// <param name="UserSelectable">Offered in the per-folder override (git is internal: workspace preparation only).</param>
    public sealed record Rule(string Name, Func<IReadOnlyList<string>, string?> CheckArguments, bool UserSelectable = true);

    public CommandAllowlist(
        IEnumerable<Rule> rules,
        Func<string, string?>? environment = null,
        Func<string, bool>? fileExists = null)
    {
        _rules = rules.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _fileExists = fileExists ?? File.Exists;
    }

    /// <summary>The build/test programs plus the internal git subset used to prepare isolated workspaces.</summary>
    public static CommandAllowlist Default { get; } = new(DefaultRules());

    /// <summary>Programs a user may pick for a per-folder override.</summary>
    public IReadOnlyList<string> UserSelectableExecutables =>
        _rules.Values.Where(r => r.UserSelectable).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    public bool IsAllowedName(string executable) => _rules.ContainsKey(NameOf(executable));

    /// <summary>
    /// Checks a command and resolves its program. Returns null and the absolute program path when it may run;
    /// otherwise the reason it may not (and a null path).
    /// </summary>
    public string? Validate(SandboxCommand command, out string? resolvedPath)
    {
        resolvedPath = null;
        ArgumentNullException.ThrowIfNull(command);

        string executable = command.Executable?.Trim() ?? string.Empty;
        if (executable.Length == 0)
        {
            return "No program was given.";
        }

        if (executable.IndexOfAny(['\0', '\r', '\n', '"', '*', '?', '|', '<', '>']) >= 0)
        {
            return $"'{executable}' is not a program name.";
        }

        string extension = Path.GetExtension(executable);
        if (extension.Length > 0 && !ExecutableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return $"'{executable}' is not an allowed program (only {string.Join(", ", _rules.Keys.Order())}).";
        }

        if (!_rules.TryGetValue(NameOf(executable), out Rule? rule))
        {
            return $"'{Path.GetFileName(executable)}' is not on the sandbox allowlist (allowed: {string.Join(", ", _rules.Keys.Order())}). Shells and other programs never run.";
        }

        foreach (string argument in command.Arguments)
        {
            if (argument is null || argument.IndexOfAny(['\0', '\r', '\n']) >= 0)
            {
                return "Arguments may not contain line breaks or NUL characters.";
            }
        }

        if (rule.CheckArguments(command.Arguments) is { } argumentRefusal)
        {
            return $"{rule.Name}: {argumentRefusal}";
        }

        if (string.IsNullOrWhiteSpace(command.WorkingDirectory) || !Path.IsPathFullyQualified(command.WorkingDirectory))
        {
            return "The working folder must be an absolute path.";
        }

        string? path = Resolve(executable, command.WorkingDirectory, out string? resolveRefusal);
        if (path is null)
        {
            return resolveRefusal;
        }

        string resolvedExtension = Path.GetExtension(path);
        if ((resolvedExtension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || resolvedExtension.Equals(".bat", StringComparison.OrdinalIgnoreCase)) &&
            command.Arguments.Any(a => a.IndexOfAny(BatchUnsafeCharacters) >= 0))
        {
            return $"{rule.Name} is a batch script, so its arguments may not contain & | < > ^ % ! or quotes.";
        }

        resolvedPath = path;
        return null;
    }

    private string? Resolve(string executable, string workingDirectory, out string? refusal)
    {
        refusal = null;
        if (Path.IsPathFullyQualified(executable))
        {
            if (IsInside(executable, workingDirectory))
            {
                refusal = $"'{executable}' is inside the folder being tested; only installed programs run.";
                return null;
            }

            if (!_fileExists(executable))
            {
                refusal = $"'{executable}' does not exist.";
                return null;
            }

            return Path.GetFullPath(executable);
        }

        if (executable.IndexOfAny(['\\', '/', ':']) >= 0)
        {
            refusal = $"'{executable}' must be a bare program name or an absolute path.";
            return null;
        }

        string[] candidates = Path.HasExtension(executable)
            ? [executable]
            : ExecutableExtensions.Select(ext => executable + ext).ToArray();

        foreach (string directory in (_environment("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string folder = directory.Trim('"');
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder) || IsInside(folder, workingDirectory))
            {
                continue; // "." and relative entries would find programs planted in the tested folder.
            }

            foreach (string candidate in candidates)
            {
                string full = Path.Combine(folder, candidate);
                if (_fileExists(full))
                {
                    return full;
                }
            }
        }

        refusal = $"'{executable}' was not found on PATH. Install it, or choose another command in Override.";
        return null;
    }

    private static bool IsInside(string path, string folder)
    {
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string root = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static string NameOf(string executable) => Path.GetFileNameWithoutExtension(executable.Trim()).ToLowerInvariant();

    // ---- default rules -------------------------------------------------------------------------------------

    public static IReadOnlyList<Rule> DefaultRules() =>
    [
        new("dotnet", DotNetArguments),
        new("python", PythonArguments),
        new("python3", PythonArguments),
        new("py", PythonArguments),
        new("pytest", _ => null),
        new("npm", PackageManagerArguments),
        new("pnpm", PackageManagerArguments),
        new("yarn", PackageManagerArguments),
        new("node", NodeArguments),
        new("cargo", CargoArguments),
        new("go", GoArguments),
        new("git", GitArguments, UserSelectable: false)
    ];

    private static readonly HashSet<string> DotNetVerbs = new(StringComparer.OrdinalIgnoreCase) { "build", "test", "restore", "--version", "--info", "--list-sdks" };
    private static readonly string[] DotNetLoggerPrefixes = ["trx", "console", "junit", "html"];

    private static string? DotNetArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !DotNetVerbs.Contains(args[0]))
        {
            return $"only {string.Join(", ", DotNetVerbs)} are allowed (not '{(args.Count == 0 ? string.Empty : args[0])}').";
        }

        for (int i = 1; i < args.Count; i++)
        {
            string a = args[i];
            string lower = a.ToLowerInvariant();
            if (lower.StartsWith("-logger", StringComparison.Ordinal) || lower.StartsWith("/logger", StringComparison.Ordinal) ||
                lower.StartsWith("-l:", StringComparison.Ordinal) || lower.StartsWith("/l:", StringComparison.Ordinal) ||
                lower.StartsWith("-distributedlogger", StringComparison.Ordinal) || lower.StartsWith("/distributedlogger", StringComparison.Ordinal) ||
                lower.StartsWith("-dl:", StringComparison.Ordinal) || lower.StartsWith("/dl:", StringComparison.Ordinal) ||
                lower.StartsWith("--test-adapter-path", StringComparison.Ordinal) || lower.StartsWith("-a:", StringComparison.Ordinal))
            {
                return $"'{a}' loads custom code and is not allowed.";
            }

            if (lower is "--logger" or "-l")
            {
                string value = i + 1 < args.Count ? args[i + 1].ToLowerInvariant() : string.Empty;
                if (!DotNetLoggerPrefixes.Any(p => value.StartsWith(p, StringComparison.Ordinal)))
                {
                    return $"only the {string.Join(", ", DotNetLoggerPrefixes)} test loggers are allowed.";
                }

                i++;
            }
        }

        return null;
    }

    private static readonly HashSet<string> PythonModules = new(StringComparer.Ordinal) { "pytest", "unittest", "py_compile", "compileall" };
    private static readonly HashSet<string> PythonLeadingFlags = new(StringComparer.Ordinal) { "-B", "-u", "-q" };

    private static string? PythonArguments(IReadOnlyList<string> args)
    {
        int i = 0;
        while (i < args.Count && PythonLeadingFlags.Contains(args[i]))
        {
            i++;
        }

        if (i < args.Count && args[i] is "--version" or "-V")
        {
            return null;
        }

        if (i + 1 < args.Count && args[i] == "-m" && PythonModules.Contains(args[i + 1]))
        {
            return null;
        }

        return $"only '-m {string.Join("|", PythonModules)}' is allowed (no -c or scripts).";
    }

    private static readonly HashSet<string> PackageScripts = new(StringComparer.Ordinal) { "test", "build", "lint", "typecheck", "check", "compile" };

    private static string? PackageManagerArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return "a script name is required (e.g. 'test').";
        }

        if (args[0] is "test" or "t" or "--version" or "-v")
        {
            return null;
        }

        if (args[0] == "run" && args.Count > 1 && PackageScripts.Contains(args[1]))
        {
            return null;
        }

        return $"only 'test' or 'run {string.Join("|", PackageScripts)}' are allowed.";
    }

    private static readonly string[] NodeRefusedFlags =
        ["-e", "--eval", "-p", "--print", "-r", "--require", "--import", "--loader", "--experimental-loader", "-i", "--interactive", "--inspect", "--inspect-brk", "-c"];

    private static string? NodeArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] is not ("--test" or "--check" or "--version" or "-v"))
        {
            return "only 'node --test' or 'node --check' are allowed.";
        }

        foreach (string a in args)
        {
            string flag = a.Split('=', 2)[0];
            if (NodeRefusedFlags.Contains(flag, StringComparer.Ordinal))
            {
                return $"'{flag}' runs custom code and is not allowed.";
            }
        }

        return null;
    }

    private static string? CargoArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] is not ("build" or "test" or "check" or "--version"))
        {
            return "only build, test, check are allowed.";
        }

        return args.Any(a => a.StartsWith("--config", StringComparison.Ordinal) || a.StartsWith("-Z", StringComparison.Ordinal))
            ? "--config and -Z can run other programs and are not allowed."
            : null;
    }

    private static string? GoArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] is not ("build" or "test" or "vet" or "version"))
        {
            return "only build, test, vet are allowed.";
        }

        return args.Any(a => a.Split('=', 2)[0] is "-exec" or "--exec" or "-toolexec" or "--toolexec" or "-vettool" or "--vettool")
            ? "-exec, -toolexec and -vettool run other programs and are not allowed."
            : null;
    }

    private static readonly HashSet<string> GitConfigKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "core.hooksPath", "core.fsmonitor", "core.autocrlf", "core.longpaths", "advice.detachedHead", "core.quotepath"
    };

    private static string? GitArguments(IReadOnlyList<string> args)
    {
        int i = 0;
        while (i < args.Count)
        {
            if (args[i] == "-C" && i + 1 < args.Count)
            {
                i += 2;
            }
            else if (args[i] == "-c" && i + 1 < args.Count)
            {
                string key = args[i + 1].Split('=', 2)[0];
                if (!GitConfigKeys.Contains(key))
                {
                    return $"git -c {key} is not allowed.";
                }

                i += 2;
            }
            else if (args[i] == "--no-pager")
            {
                i++;
            }
            else
            {
                break;
            }
        }

        if (i >= args.Count)
        {
            return "a git subcommand is required.";
        }

        string verb = args[i];
        string? next = i + 1 < args.Count ? args[i + 1] : null;
        bool allowed = verb switch
        {
            "rev-parse" or "ls-files" or "status" or "apply" or "--version" => true,
            "diff" => !args.Skip(i + 1).Any(a => a is "--ext-diff" or "--textconv"),
            "worktree" => next is "add" or "remove" or "prune" or "list",
            // Only the branch a workspace created for itself may be deleted.
            "branch" => next is "-D" && i + 2 < args.Count && args[i + 2].StartsWith(WorkspaceBranchPrefix, StringComparison.Ordinal) && i + 3 == args.Count,
            _ => false
        };

        return allowed ? null : $"git {verb}{(verb is "worktree" or "branch" ? " " + next : string.Empty)} is not allowed (workspace preparation uses read-only git and worktree add/remove only).";
    }
}
