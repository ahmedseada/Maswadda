using System.Text.RegularExpressions;
using Maswadda.Application.Ports;

namespace Maswadda.Application.TestWriting;

/// <summary>A file a code search found, with the symbols that matched.</summary>
public sealed record CodeSearchHit(string RelativePath, double Score, IReadOnlyList<string> MatchedSymbols, bool IsTestFile);

/// <summary>A declared symbol (type, function, method) and the line that declares it.</summary>
public sealed record CodeSymbol(string Name, string Kind, int Line, string Signature);

/// <summary>
/// Code-aware search over one repository (read-only): ranks files for a task's text.
/// </summary>
public interface ICodeSearchIndex
{
    /// <summary>The files most relevant to <paramref name="query"/>, best first.</summary>
    Task<IReadOnlyList<CodeSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct = default);

    /// <summary>The symbols declared in <paramref name="relativePath"/> (empty when unknown).</summary>
    IReadOnlyList<CodeSymbol> SymbolsOf(string relativePath);
}

/// <summary>Builds an index for a repository folder.</summary>
public interface ICodeSearchIndexFactory
{
    ICodeSearchIndex Create(string root, CancellationToken ct = default);
}

/// <summary>Default factory: the model-free <see cref="SymbolFileIndex"/>.</summary>
public sealed class SymbolFileIndexFactory(IKeywordSearchPort keywords) : ICodeSearchIndexFactory
{
    public ICodeSearchIndex Create(string root, CancellationToken ct = default) => SymbolFileIndex.Build(root, keywords, ct);
}

/// <summary>
/// Minimal code-aware index: source files and their declared symbols (by language-aware patterns), ranked by
/// <see cref="IKeywordSearchPort"/> over the files' identifiers. Nothing is written.
/// </summary>
public sealed partial class SymbolFileIndex : ICodeSearchIndex
{
    private const int MaxFiles = 3000;
    private const int MaxFileBytes = 400 * 1024;

    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".py", ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".rs", ".go", ".java", ".kt"
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "of", "to", "in", "on", "for", "with", "when", "is", "are", "be", "it", "its", "that",
        "this", "should", "must", "can", "not", "no", "by", "as", "at", "from", "into", "if", "then", "than", "returns", "return",
        "given", "test", "tests", "code", "file", "files", "add", "make", "use", "new", "all", "any", "each", "every", "has", "have"
    };

    private readonly Dictionary<string, Entry> _entries;
    private readonly IReadOnlyList<Entry> _ranked;
    private readonly Func<string, int, IReadOnlyList<ScoredIndex>> _search;

    private SymbolFileIndex(IReadOnlyList<Entry> entries, Func<string, int, IReadOnlyList<ScoredIndex>> search, bool isPartial)
    {
        IsPartial = isPartial;
        _entries = entries.ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        _ranked = entries;
        _search = search;
    }

    /// <summary>Indexed files ('/'-separated, relative).</summary>
    public IReadOnlyCollection<string> Files => _entries.Keys;

    /// <summary>True when the repository has more source files than are indexed.</summary>
    public bool IsPartial { get; }

    /// <param name="root">The repository folder.</param>
    /// <param name="keywords">Ranks the files.</param>
    /// <param name="files">Its files when already listed ('/'-separated, relative); null to list them here.</param>
    /// <param name="moreExtensions">File types to index besides source code.</param>
    public static SymbolFileIndex Build(
        string root, IKeywordSearchPort keywords, CancellationToken ct = default, IReadOnlyList<string>? files = null, IReadOnlyCollection<string>? moreExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        var entries = new List<Entry>();
        var texts = new List<string>();
        bool isPartial = false;
        foreach (string relative in files ?? TestFrameworkDetector.ListFiles(root))
        {
            ct.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(relative);
            if (!SourceExtensions.Contains(extension) && moreExtensions?.Contains(extension, StringComparer.OrdinalIgnoreCase) != true)
            {
                continue;
            }

            if (entries.Count >= MaxFiles)
            {
                isPartial = true;
                break;
            }

            string text = TestFrameworkDetector.SafeRead(Path.Combine(root, relative), MaxFileBytes);
            if (text.Length == 0)
            {
                continue;
            }

            entries.Add(new Entry(relative, ExtractSymbols(relative, text), LooksLikeTest(relative)));
            texts.Add(SearchText(text));
        }

        return new SymbolFileIndex(entries, keywords.Index(texts), isPartial);
    }

    public Task<IReadOnlyList<CodeSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct = default)
    {
        HashSet<string> terms = Terms(query);
        if (terms.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CodeSearchHit>>([]);
        }

        List<CodeSearchHit> top = [];
        foreach (ScoredIndex hit in _search(string.Join(' ', terms), Math.Max(1, maxResults)))
        {
            Entry entry = _ranked[hit.Index];
            List<string> matched = [.. entry.Symbols.Select(s => s.Name).Where(n => Terms(n).Any(terms.Contains)).Distinct(StringComparer.Ordinal).Take(8)];
            top.Add(new CodeSearchHit(entry.Path, Math.Round(hit.Score, 2), matched, entry.IsTest));
        }

        return Task.FromResult<IReadOnlyList<CodeSearchHit>>(top);
    }

    public IReadOnlyList<CodeSymbol> SymbolsOf(string relativePath) =>
        _entries.TryGetValue(relativePath.Replace('\\', '/'), out Entry? entry) ? entry.Symbols : [];

    /// <summary>Lower-case search terms: words split on case changes, underscores and punctuation, without stop words.</summary>
    public static HashSet<string> Terms(string? text)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return terms;
        }

        foreach (Match word in Word().Matches(text))
        {
            string raw = word.Value;
            if (raw.Length >= 3 && !StopWords.Contains(raw))
            {
                terms.Add(raw.ToLowerInvariant());
            }

            foreach (Match part in CamelPart().Matches(raw))
            {
                string p = part.Value.ToLowerInvariant();
                if (p.Length >= 3 && !StopWords.Contains(p))
                {
                    terms.Add(p);
                }
            }
        }

        return terms;
    }

    /// <summary>Whether <see cref="ExtractSymbols"/> knows the language of this file.</summary>
    public static bool CanParse(string relativePath) => SourceExtensions.Contains(Path.GetExtension(relativePath));

    /// <summary>A file of tests, by its name or folder.</summary>
    public static bool IsTestFile(string relativePath) => LooksLikeTest(relativePath);

    /// <summary>Declared types and functions of a source file (by language-aware patterns; good enough for ranking and summaries).</summary>
    public static IReadOnlyList<CodeSymbol> ExtractSymbols(string relativePath, string text)
    {
        Regex pattern = Path.GetExtension(relativePath).ToLowerInvariant() switch
        {
            ".cs" or ".java" or ".kt" => CSharpSymbol(),
            ".py" => PythonSymbol(),
            ".rs" => RustSymbol(),
            ".go" => GoSymbol(),
            _ => JsSymbol()
        };

        var symbols = new List<CodeSymbol>();
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length && symbols.Count < 200; i++)
        {
            string line = lines[i];
            if (line.Length > 400 || NoDeclaration().IsMatch(line))
            {
                continue;
            }

            Match match = pattern.Match(line);
            if (match.Success && match.Groups["name"].Success)
            {
                string name = match.Groups["name"].Value;
                if (name is "if" or "for" or "while" or "switch" or "catch" or "with" or "function" or "using" or "return" or "new" or "foreach" or "lock")
                {
                    continue;
                }

                symbols.Add(new CodeSymbol(name, match.Groups["kind"].Success ? match.Groups["kind"].Value : "member", i + 1, line.Trim().TrimEnd('{').Trim()));
            }
        }

        return symbols;
    }

    /// <summary>The text BM25 reads: each identifier as its <see cref="Terms"/>, since BM25 splits words only at punctuation.</summary>
    private static string SearchText(string text) => string.Join(' ', Word().Matches(text).SelectMany(w => Terms(w.Value)));

    private static bool LooksLikeTest(string path)
    {
        string file = Path.GetFileName(path);
        return file.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith("Test.cs", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || file.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase)
            || file.Contains(".test.", StringComparison.OrdinalIgnoreCase) || file.Contains(".spec.", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase)
            || path.Split('/').Any(p => p.Equals("tests", StringComparison.OrdinalIgnoreCase) || p.Equals("__tests__", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record Entry(string Path, IReadOnlyList<CodeSymbol> Symbols, bool IsTest);

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])")]
    private static partial Regex CamelPart();

    [GeneratedRegex(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|async|override|virtual|readonly|unsafe|extern|new|required)\s+)*(?:(?<kind>class|interface|record(?=\s+(?:struct|class)\s)|record|struct|enum)(?:(?<=record)\s+(?:struct|class))?\s+(?<name>[A-Za-z_]\w*)|[\w<>\[\],.?]+\s+(?<name>[A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*\()")]
    private static partial Regex CSharpSymbol();

    // "return Total(x);" and "new Shop(x)" look like a type and a name.
    [GeneratedRegex(@"^\s*(?:(?:return|await|throw|else|yield|case|in|is|and|or|not|do|goto)\b|new\s+[\w.<>]+\s*\()")]
    private static partial Regex NoDeclaration();

    [GeneratedRegex(@"^\s*(?:async\s+)?(?<kind>def|class)\s+(?<name>[A-Za-z_]\w*)")]
    private static partial Regex PythonSymbol();

    [GeneratedRegex(@"^\s*(?:pub(?:\([^)]*\))?\s+)?(?:async\s+)?(?<kind>fn|struct|enum|trait|impl)\s+(?<name>[A-Za-z_]\w*)")]
    private static partial Regex RustSymbol();

    [GeneratedRegex(@"^\s*(?:(?<kind>func)\s+(?:\([^)]*\)\s*)?(?<name>[A-Za-z_]\w*)|(?<kind>type)\s+(?<name>[A-Za-z_]\w*))")]
    private static partial Regex GoSymbol();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:declare\s+)?(?:abstract\s+)?(?:const\s+(?=enum))?(?:async\s+)?(?:(?<kind>function|class|interface|type|enum)\s+(?<name>[A-Za-z_$][\w$]*)|(?:const|let|var)\s+(?<name>[A-Za-z_$][\w$]*)\s*=\s*(?:async\s*)?(?:\([^)]*\)|[A-Za-z_$][\w$]*)\s*=>)|^\s+(?:(?:public|private|protected|static|override|async|get|set)\s+)*(?<name>[A-Za-z_$][\w$]*)\s*(?:<[^>]*>)?\([^)]*\)\s*(?::[^{;=]+)?\{\s*\r?$")]
    private static partial Regex JsSymbol();
}
