using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Finds the line that starts a function, so <see cref="SnippetWriter"/> knows which lines a snippet replaces. It reads
/// text only: it says nothing about what the code does, and nothing here is shown to the user.
/// </summary>
internal static partial class FunctionDefinitionLine
{
    /// <summary>Matches a function/method definition line for <paramref name="language"/> (groups: name, params).</summary>
    public static Match Match(string language, string line) => language switch
    {
        "python" => PythonDefRegex().Match(line),
        "javascript" or "typescript" => JsDefRegex().Match(line),
        "rust" => RustDefRegex().Match(line),
        _ => CStyleDefRegex().Match(line) is { Success: true } m && !ControlKeywords.Contains(m.Groups["name"].Value) ? m : System.Text.RegularExpressions.Match.Empty
    };

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "new", "else", "nameof", "typeof", "sizeof", "when", "fixed"
    };

    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|static|async|override|virtual|sealed|abstract|final|synchronized|extern|unsafe|new|partial)\s+)*(?<ret>[\w<>\[\],.?]+)\s+(?<name>[A-Za-z_]\w*)\s*(?:<[^>()]+>)?\s*\((?<params>[^)]*)\)\s*(?:\{|=>|$|throws|where|:)")]
    private static partial Regex CStyleDefRegex();

    [GeneratedRegex(@"^\s*(?:async\s+)?def\s+(?<name>\w+)\s*\((?<params>[^)]*)\)")]
    private static partial Regex PythonDefRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?(?:function\s*\*?\s*(?<name>\w+)\s*\((?<params>[^)]*)\)|(?:const|let|var)\s+(?<name>\w+)\s*=\s*(?:async\s*)?(?:function\s*)?\((?<params>[^)]*)\)\s*(?:=>|\{)|(?:public\s+|private\s+|protected\s+|static\s+|async\s+)*(?<name>(?!if\b|for\b|while\b|switch\b|catch\b|return\b)[A-Za-z_]\w*)\s*\((?<params>[^)]*)\)\s*(?::\s*[\w<>\[\]|]+\s*)?\{)")]
    private static partial Regex JsDefRegex();

    [GeneratedRegex(@"^\s*(?:pub(?:\([^)]*\))?\s+)?(?:async\s+)?(?:unsafe\s+)?fn\s+(?<name>\w+)\s*(?:<[^>]*>)?\s*\((?<params>[^)]*)\)")]
    private static partial Regex RustDefRegex();
}
