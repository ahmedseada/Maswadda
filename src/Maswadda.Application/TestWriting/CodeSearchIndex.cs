using System.Text.RegularExpressions;

namespace Maswadda.Application.TestWriting;

/// <summary>A file a code search found, with the symbols that matched.</summary>
public sealed record CodeSearchHit(string RelativePath, double Score, IReadOnlyList<string> MatchedSymbols, bool IsTestFile);

/// <summary>A declared symbol (type, function, method) and the line that declares it.</summary>
public sealed record CodeSymbol(string Name, string Kind, int Line, string Signature);

/// <summary>
/// Code-aware search over one repository (read-only): ranks files for a task's text.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent E1's hybrid search port (L3.08, BM25 + embeddings) should implement this interface (or replace it)
/// when it is on main; <see cref="SymbolFileIndex"/> is the minimal model-free fallback.
/// </remarks>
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
public sealed class SymbolFileIndexFactory : ICodeSearchIndexFactory
{
    public ICodeSearchIndex Create(string root, CancellationToken ct = default) => SymbolFileIndex.Build(root, ct);
}

/// <summary>
/// Minimal code-aware index: source files, their declared symbols (by language-aware patterns) and identifier counts.
/// A query scores files by symbol names (strongest), path segments and identifier occurrences. Nothing is written.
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

    private SymbolFileIndex(Dictionary<string, Entry> entries)
    {
        _entries = entries;
    }

    /// <summary>Indexed files ('/'-separated, relative).</summary>
    public IReadOnlyCollection<string> Files => _entries.Keys;

    public static SymbolFileIndex Build(string root, CancellationToken ct = default)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in TestFrameworkDetector.ListFiles(root))
        {
            ct.ThrowIfCancellationRequested();
            if (entries.Count >= MaxFiles)
            {
                break;
            }

            if (!SourceExtensions.Contains(Path.GetExtension(relative)))
            {
                continue;
            }

            string text = TestFrameworkDetector.SafeRead(Path.Combine(root, relative), MaxFileBytes);
            if (text.Length == 0)
            {
                continue;
            }

            entries[relative] = new Entry(relative, ExtractSymbols(relative, text), CountIdentifiers(text), LooksLikeTest(relative));
        }

        return new SymbolFileIndex(entries);
    }

    public Task<IReadOnlyList<CodeSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct = default)
    {
        HashSet<string> terms = Terms(query);
        if (terms.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CodeSearchHit>>([]);
        }

        var hits = new List<CodeSearchHit>();
        foreach (Entry entry in _entries.Values)
        {
            ct.ThrowIfCancellationRequested();
            double score = 0;
            var matched = new List<string>();
            foreach (CodeSymbol symbol in entry.Symbols)
            {
                HashSet<string> parts = Terms(symbol.Name);
                int overlap = parts.Count(terms.Contains);
                if (overlap > 0)
                {
                    score += 5.0 * overlap / Math.Max(1, parts.Count) + (terms.Contains(symbol.Name.ToLowerInvariant()) ? 4 : 0);
                    matched.Add(symbol.Name);
                }
            }

            HashSet<string> pathTerms = Terms(entry.Path.Replace('/', ' ').Replace('.', ' '));
            score += 3.0 * pathTerms.Count(terms.Contains);
            foreach (string term in terms)
            {
                if (entry.Identifiers.TryGetValue(term, out int count))
                {
                    score += Math.Log(1 + count);
                }
            }

            if (score > 0)
            {
                hits.Add(new CodeSearchHit(entry.Path, Math.Round(score, 2), matched.Distinct(StringComparer.Ordinal).Take(8).ToList(), entry.IsTest));
            }
        }

        IReadOnlyList<CodeSearchHit> top = hits.OrderByDescending(h => h.Score).ThenBy(h => h.RelativePath, StringComparer.OrdinalIgnoreCase).Take(Math.Max(1, maxResults)).ToList();
        return Task.FromResult(top);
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
            if (line.Length > 400)
            {
                continue;
            }

            Match match = pattern.Match(line);
            if (match.Success && match.Groups["name"].Success)
            {
                string name = match.Groups["name"].Value;
                if (name is "if" or "for" or "while" or "switch" or "catch" or "using" or "return" or "new" or "foreach" or "lock")
                {
                    continue;
                }

                symbols.Add(new CodeSymbol(name, match.Groups["kind"].Success ? match.Groups["kind"].Value : "member", i + 1, line.Trim().TrimEnd('{').Trim()));
            }
        }

        return symbols;
    }

    private static Dictionary<string, int> CountIdentifiers(string text)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match word in Word().Matches(text))
        {
            foreach (string term in Terms(word.Value))
            {
                counts[term] = counts.TryGetValue(term, out int c) ? c + 1 : 1;
            }

            if (counts.Count > 5000)
            {
                break;
            }
        }

        return counts;
    }

    private static bool LooksLikeTest(string path)
    {
        string file = Path.GetFileName(path);
        return file.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith("Test.cs", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || file.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase)
            || file.Contains(".test.", StringComparison.OrdinalIgnoreCase) || file.Contains(".spec.", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase)
            || path.Split('/').Any(p => p.Equals("tests", StringComparison.OrdinalIgnoreCase) || p.Equals("__tests__", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record Entry(string Path, IReadOnlyList<CodeSymbol> Symbols, Dictionary<string, int> Identifiers, bool IsTest);

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])")]
    private static partial Regex CamelPart();

    [GeneratedRegex(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|async|override|virtual|readonly|unsafe|extern|new|required)\s+)*(?:(?<kind>class|interface|record|struct|enum)\s+(?<name>[A-Za-z_]\w*)|[\w<>\[\],.?]+\s+(?<name>[A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*\()")]
    private static partial Regex CSharpSymbol();

    [GeneratedRegex(@"^\s*(?:async\s+)?(?<kind>def|class)\s+(?<name>[A-Za-z_]\w*)")]
    private static partial Regex PythonSymbol();

    [GeneratedRegex(@"^\s*(?:pub(?:\([^)]*\))?\s+)?(?:async\s+)?(?<kind>fn|struct|enum|trait|impl)\s+(?<name>[A-Za-z_]\w*)")]
    private static partial Regex RustSymbol();

    [GeneratedRegex(@"^\s*(?:(?<kind>func)\s+(?:\([^)]*\)\s*)?(?<name>[A-Za-z_]\w*)|(?<kind>type)\s+(?<name>[A-Za-z_]\w*))")]
    private static partial Regex GoSymbol();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?(?:(?<kind>function|class|interface|type)\s+(?<name>[A-Za-z_$][\w$]*)|(?:const|let|var)\s+(?<name>[A-Za-z_$][\w$]*)\s*=\s*(?:async\s*)?(?:\([^)]*\)|[A-Za-z_$][\w$]*)\s*=>)")]
    private static partial Regex JsSymbol();
}
