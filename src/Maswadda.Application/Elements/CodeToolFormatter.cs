using System.Text;
using Maswadda.Application.Validation;

namespace Maswadda.Application.Elements;

/// <summary>
/// Formats code with a program of its language when the computer has one: Maswadda installs and downloads none. The
/// program works on a copy in a folder of its own, through the app's sandbox, and its answer is taken only when it
/// changed nothing but the layout.
/// </summary>
public sealed class CodeToolFormatter(ISandboxedCommandRunner commands, string? tempFolder = null)
{
    private const string Hidden = "maswadda_variable_";

    private static readonly Tool[] Tools =
    [
        new("dotnet", ".cs", "the .NET SDK (dotnet)", folder => ["format", "whitespace", folder, "--folder", "--verbosity", "quiet"], "csharp", "cs", "c#"),
        new("black", ".py", "black", _ => ["--quiet", "--skip-string-normalization", "--skip-magic-trailing-comma", "card.py"], "python", "py", "python3"),
        new("gofmt", ".go", "gofmt (comes with Go)", _ => ["-w", "card.go"], "go", "golang"),
        new("rustfmt", ".rs", "rustfmt (comes with Rust)", _ => ["--edition", "2021", "card.rs"], "rust", "rs"),
        Prettier(".js", "javascript", "js", "mjs", "cjs", "jsx"),
        Prettier(".ts", "typescript", "ts"),
        Prettier(".tsx", "tsx"),
        Prettier(".css", "css"),
        Prettier(".scss", "scss"),
        Prettier(".less", "less")
    ];

    /// <summary>Only these programs, and only with these arguments.</summary>
    public static CommandAllowlist Allowed { get; } = new(Tools.GroupBy(t => t.Program).Select(g => new CommandAllowlist.Rule(
        g.Key, arguments => g.Any(t => t.Arguments(arguments.Count > 2 ? arguments[2] : string.Empty).SequenceEqual(arguments)) ? null : "only formatting is allowed", UserSelectable: false)));

    /// <summary>True when a program could format <paramref name="language"/>, installed or not.</summary>
    public static bool Knows(string? language) => Find(language) is not null;

    /// <summary>What to install to have <paramref name="language"/> formatted; null when Maswadda knows no program for it.</summary>
    public static string? ToolName(string? language) => Find(language)?.Name;

    /// <summary>The formatted code, or null with the reason. <c>IsMissing</c> is true when the program is not on this computer.</summary>
    public async Task<(TidyResult Result, bool IsMissing)> FormatAsync(string code, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        Tool tool = Find(language) ?? throw new ArgumentException($"No program is known for {language}.", nameof(language));
        string folder = Path.Combine(tempFolder ?? Path.GetTempPath(), "MaswaddaFormat_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "card" + tool.Extension);
            List<string> variables = [];
            await File.WriteAllTextAsync(file, ContentTidy.HideVariables(code, variables, Hidden), new UTF8Encoding(false), ct).ConfigureAwait(false);
            // The user's own settings files higher up must not decide how a card looks.
            await File.WriteAllTextAsync(Path.Combine(folder, ".editorconfig"), "root = true\n", ct).ConfigureAwait(false);
            SandboxRunResult run = await commands.RunAsync(new SandboxCommand(tool.Program, tool.Arguments(folder), folder)
            {
                Timeout = TimeSpan.FromMinutes(1), MaxOutputChars = 20_000,
                ExtraEnvironment = new Dictionary<string, string> { ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_CLI_UI_LANGUAGE"] = "en" }
            }, ct: ct).ConfigureAwait(false);
            if (run.WasRefused)
            {
                return (TidyResult.Broken(run.Refusal!), true);
            }

            if (!run.Succeeded)
            {
                string why = run.TimedOut ? "it took longer than a minute" : FirstLine(run.Output, folder);
                return (TidyResult.Broken($"{tool.Program} could not format this code: {why}"), false);
            }

            string formatted = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
            for (int i = variables.Count - 1; i >= 0; i--)
            {
                formatted = formatted.Replace($"{Hidden}{i}_", variables[i], StringComparison.Ordinal);
            }

            formatted = ContentTidy.WithBreaksOf(formatted.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n'), code);
            return Same(code, formatted)
                ? (new TidyResult(formatted), false)
                : (TidyResult.Broken($"{tool.Program} would change more than the layout of this code, such as the order of its lines."), false);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something still reads it. It is in the temp folder, which Windows cleans.
            }
        }
    }

    /// <summary>The same letters, digits and signs in the same order; only spaces and the punctuation formatters add or drop may differ.</summary>
    private static bool Same(string before, string after) => Essence(before).SequenceEqual(Essence(after));

    private static IEnumerable<char> Essence(string text) => text.Where(c => !char.IsWhiteSpace(c) && c is not (',' or ';' or '(' or ')' or '"' or '\'')).Select(char.ToLowerInvariant);

    private static string FirstLine(string output, string folder)
    {
        string line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "it gave no reason";
        return line.Replace(folder + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static Tool? Find(string? language) => Array.Find(Tools, t => t.Languages.Contains(CodeLanguages.Normalize(language)));

    private static Tool Prettier(string extension, params string[] languages) =>
        new("prettier", extension, "prettier", _ => ["--write", "--no-config", "--no-editorconfig", "card" + extension], languages);

    private sealed record Tool(string Program, string Extension, string Name, Func<string, IReadOnlyList<string>> Arguments, params string[] Languages);
}
