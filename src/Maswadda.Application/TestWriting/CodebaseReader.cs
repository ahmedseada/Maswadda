using System.Text;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.TestWriting;

/// <summary>A file under test: its symbols and the excerpt given to the model.</summary>
public sealed record CodeUnderTestFile(string RelativePath, IReadOnlyList<CodeSymbol> Symbols, string Excerpt, double Score);

/// <summary>What reading the codebase produced (read-only): framework, relevant files, a summary and a style example.</summary>
public sealed record TestWriterAnalysis(
    TestFrameworkInfo Framework,
    IReadOnlyList<CodeUnderTestFile> CodeUnderTest,
    IReadOnlyList<string> RelatedTests,
    string? ExampleTestExcerpt,
    string Subject,
    string Summary)
{
    /// <summary>The code excerpts for a prompt, at most <paramref name="maxChars"/> characters.</summary>
    public string CodeContext(int maxChars)
    {
        var text = new StringBuilder();
        foreach (CodeUnderTestFile file in CodeUnderTest)
        {
            string block = $"File {file.RelativePath}:\n{StagedWriterPrompts.Fence(file.Excerpt)}{StagedWriterPrompts.LanguageHint(file.RelativePath)}\n{file.Excerpt.TrimEnd()}\n{StagedWriterPrompts.Fence(file.Excerpt)}\n";
            if (text.Length + block.Length > maxChars)
            {
                string signatures = $"File {file.RelativePath} (signatures only):\n" + string.Join('\n', file.Symbols.Take(25).Select(s => "  " + s.Signature)) + "\n";
                if (text.Length + signatures.Length <= maxChars)
                {
                    text.Append(signatures);
                }

                continue;
            }

            text.Append(block);
        }

        return text.ToString();
    }
}

/// <summary>
/// Reads a repository for the test writer without changing it: detects the test framework, finds the code the task is
/// about with the code index (files the task names first), and summarises it (declared symbols, excerpts).
/// </summary>
public static class CodebaseReader
{
    private const int MaxFiles = 5;
    private const int WholeFileChars = 3000;
    private const int ExcerptChars = 2400;

    public static async Task<TestWriterAnalysis> ReadAsync(string root, CodeTaskPacket packet, ICodeSearchIndexFactory indexFactory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(indexFactory);
        TestFrameworkInfo framework = TestFrameworkDetector.Detect(root);
        ICodeSearchIndex index = indexFactory.Create(root, ct);
        string query = string.Join('\n', new[] { packet.Goal }
            .Concat(packet.AcceptanceCriteria)
            .Concat(packet.Errors.Select(e => e.Headline))
            .Concat(packet.Files.Select(f => f.DisplayPath))
            .Concat(packet.Snippets.Select(s => s.Code.Length > 400 ? s.Code[..400] : s.Code)));
        IReadOnlyList<CodeSearchHit> hits = await index.SearchAsync(query, 20, ct).ConfigureAwait(false);
        var policy = new TestPathPolicy(framework);

        // Files the task names come first, then the best-ranked product files.
        var chosen = new List<(string Path, double Score)>();
        foreach (ResolvedFileExcerpt file in packet.Files.Where(f => f.IsResolved && f.RelativePath is not null))
        {
            string path = file.RelativePath!.Replace('\\', '/');
            if (!policy.IsTestPath(path) && File.Exists(Path.Combine(root, path)) && !chosen.Any(c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                chosen.Add((path, 100));
            }
        }

        foreach (CodeSearchHit hit in hits.Where(h => !h.IsTestFile && !policy.IsTestPath(h.RelativePath)))
        {
            if (chosen.Count >= MaxFiles)
            {
                break;
            }

            if (!chosen.Any(c => c.Path.Equals(hit.RelativePath, StringComparison.OrdinalIgnoreCase)))
            {
                chosen.Add((hit.RelativePath, hit.Score));
            }
        }

        var files = new List<CodeUnderTestFile>();
        foreach ((string path, double score) in chosen.Take(MaxFiles))
        {
            ct.ThrowIfCancellationRequested();
            string text = TestFrameworkDetector.SafeRead(Path.Combine(root, path));
            IReadOnlyList<CodeSymbol> symbols = index.SymbolsOf(path) is { Count: > 0 } known ? known : SymbolFileIndex.ExtractSymbols(path, text);
            files.Add(new CodeUnderTestFile(path, symbols, Excerpt(text, symbols, query), score));
        }

        List<string> relatedTests = hits.Where(h => h.IsTestFile || policy.IsTestPath(h.RelativePath)).Select(h => h.RelativePath).Take(5).ToList();
        string? exampleFile = relatedTests.FirstOrDefault() ?? framework.ExampleTestFile;
        string? example = exampleFile is null ? null : Head(TestFrameworkDetector.SafeRead(Path.Combine(root, exampleFile)), 1800);
        string subject = Subject(files);
        return new TestWriterAnalysis(framework, files, relatedTests, example, subject, Summarize(framework, files, relatedTests));
    }

    /// <summary>The name new test files are named after: the main type of the most relevant file, or its file name.</summary>
    public static string Subject(IReadOnlyList<CodeUnderTestFile> files)
    {
        CodeUnderTestFile? first = files.FirstOrDefault();
        if (first is null)
        {
            return "Task";
        }

        CodeSymbol? type = first.Symbols.FirstOrDefault(s => s.Kind is "class" or "record" or "struct" or "interface");
        return type?.Name ?? Path.GetFileNameWithoutExtension(first.RelativePath);
    }

    /// <summary>The plain-text summary of the code under test shown in the panel.</summary>
    public static string Summarize(TestFrameworkInfo framework, IReadOnlyList<CodeUnderTestFile> files, IReadOnlyList<string> relatedTests)
    {
        var text = new StringBuilder();
        text.AppendLine(framework.Headline + ".");
        foreach (string evidence in framework.Evidence)
        {
            text.Append("  · ").AppendLine(evidence);
        }

        if (files.Count == 0)
        {
            text.AppendLine("No code under test was found for the task's words: name the files or classes in the task for a better plan.");
        }
        else
        {
            text.AppendLine("Code under test (read-only):");
            foreach (CodeUnderTestFile file in files)
            {
                text.Append("  ").Append(file.RelativePath);
                List<string> names = file.Symbols.Take(6).Select(s => s.Name).Distinct(StringComparer.Ordinal).ToList();
                if (names.Count > 0)
                {
                    text.Append(" — ").Append(string.Join(", ", names)).Append(file.Symbols.Count > 6 ? ", …" : string.Empty);
                }

                text.AppendLine();
            }
        }

        if (relatedTests.Count > 0)
        {
            text.Append("Related tests: ").AppendLine(string.Join(", ", relatedTests));
        }

        return text.ToString().TrimEnd();
    }

    private static string Excerpt(string text, IReadOnlyList<CodeSymbol> symbols, string query)
    {
        if (text.Length <= WholeFileChars)
        {
            return text;
        }

        // Signatures of everything, plus the lines around the symbols the task mentions.
        HashSet<string> terms = SymbolFileIndex.Terms(query);
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var excerpt = new StringBuilder();
        excerpt.AppendLine("// Declarations in this file:");
        foreach (CodeSymbol symbol in symbols.Take(40))
        {
            excerpt.Append("//   line ").Append(symbol.Line).Append(": ").AppendLine(symbol.Signature);
        }

        foreach (CodeSymbol symbol in symbols.Where(s => SymbolFileIndex.Terms(s.Name).Any(terms.Contains)).Take(4))
        {
            int start = Math.Max(0, symbol.Line - 2);
            int end = Math.Min(lines.Length, symbol.Line + 24);
            excerpt.AppendLine($"// … lines {start + 1}-{end}:");
            for (int i = start; i < end; i++)
            {
                excerpt.AppendLine(lines[i]);
            }

            if (excerpt.Length > ExcerptChars)
            {
                break;
            }
        }

        string result = excerpt.ToString();
        return result.Length <= ExcerptChars + 600 ? result : result[..(ExcerptChars + 600)] + "\n// …";
    }

    private static string Head(string text, int max) => text.Length <= max ? text : text[..max] + "\n…";
}
