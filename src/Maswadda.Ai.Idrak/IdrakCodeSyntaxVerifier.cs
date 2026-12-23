using Maswadda.Application.Ports;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Inline C# Code card syntax verifier using Roslyn (<c>Microsoft.CodeAnalysis.CSharp</c> brought in by
/// <c>Idrak.Text.Plugins.CSharp</c>) plus missing <c>using</c> directive hints (L1.12).
/// </summary>
public sealed class IdrakCodeSyntaxVerifier : ICodeSyntaxVerifierPort
{
    private static readonly CSharpParseOptions ScriptParseOptions =
        new(LanguageVersion.Preview, DocumentationMode.None, SourceCodeKind.Script);

    private static readonly CSharpParseOptions RegularParseOptions =
        new(LanguageVersion.Preview, DocumentationMode.None, SourceCodeKind.Regular);

    private static readonly (string Symbol, string UsingDirective)[] CommonUsingHints =
    [
        ("List<", "using System.Collections.Generic;"),
        ("Dictionary<", "using System.Collections.Generic;"),
        ("HashSet<", "using System.Collections.Generic;"),
        ("Task", "using System.Threading.Tasks;"),
        ("CancellationToken", "using System.Threading;"),
        ("StringBuilder", "using System.Text;"),
        ("Regex", "using System.Text.RegularExpressions;"),
        ("JsonSerializer", "using System.Text.Json;"),
        ("File.", "using System.IO;"),
        ("Path.", "using System.IO;"),
        ("Directory.", "using System.IO;")
    ];

    /// <inheritdoc />
    public CodeSyntaxCheckResult VerifyCSharpSyntax(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return new CodeSyntaxCheckResult(true, 0, 0, "Empty C# card", [], []);
        }

        // Code cards often contain top-level methods or snippets without a class wrapper; parse with Regular if
        // namespace/type/top-level structure exists, else compare against Script mode so valid snippets aren't falsely flagged.
        SyntaxTree regularTree = CSharpSyntaxTree.ParseText(code, RegularParseOptions);
        List<Diagnostic> regularDiags = regularTree.GetDiagnostics()
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToList();

        SyntaxTree chosenTree = regularTree;
        List<Diagnostic> chosenDiags = regularDiags;

        if (regularDiags.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            SyntaxTree scriptTree = CSharpSyntaxTree.ParseText(code, ScriptParseOptions);
            List<Diagnostic> scriptDiags = scriptTree.GetDiagnostics()
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                .ToList();

            if (scriptDiags.Count(d => d.Severity == DiagnosticSeverity.Error)
                < regularDiags.Count(d => d.Severity == DiagnosticSeverity.Error))
            {
                chosenTree = scriptTree;
                chosenDiags = scriptDiags;
            }
        }

        var mapped = new List<CodeDiagnostic>(chosenDiags.Count);
        int errors = 0;
        int warnings = 0;

        foreach (Diagnostic d in chosenDiags.Take(20))
        {
            FileLinePositionSpan span = d.Location.GetMappedLineSpan();
            int line = span.StartLinePosition.Line + 1;
            int col = span.StartLinePosition.Character + 1;
            string sev = d.Severity == DiagnosticSeverity.Error ? "Error" : "Warning";
            if (d.Severity == DiagnosticSeverity.Error)
            {
                errors++;
            }
            else
            {
                warnings++;
            }

            mapped.Add(new CodeDiagnostic(line, col, sev, d.Id, d.GetMessage()));
        }

        IReadOnlyList<string> suggestedUsings = DetectMissingUsings(chosenTree, code);

        string summary = errors == 0
            ? suggestedUsings.Count > 0
                ? $"✓ C# Syntax OK ({suggestedUsings.Count} suggested using)"
                : "✓ C# Syntax OK"
            : $"⚠ {errors} syntax error(s) — L{mapped[0].Line}: {mapped[0].Message}";

        return new CodeSyntaxCheckResult(
            IsValid: errors == 0,
            ErrorCount: errors,
            WarningCount: warnings,
            Summary: summary,
            Diagnostics: mapped,
            SuggestedUsings: suggestedUsings);
    }

    private static IReadOnlyList<string> DetectMissingUsings(SyntaxTree tree, string code)
    {
        SyntaxNode root = tree.GetRoot();
        var existing = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Select(u => u.ToString().Trim())
            .ToHashSet(StringComparer.Ordinal);

        var suggestions = new List<string>();
        foreach ((string symbol, string directive) in CommonUsingHints)
        {
            if (code.Contains(symbol, StringComparison.Ordinal)
                && !existing.Contains(directive)
                && !suggestions.Contains(directive, StringComparer.Ordinal))
            {
                suggestions.Add(directive);
            }
        }

        return suggestions;
    }
}
