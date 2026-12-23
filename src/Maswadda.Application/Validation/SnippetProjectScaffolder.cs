using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Validation;

/// <summary>A project generated around a Code card's snippet.</summary>
/// <param name="Files">Relative path → content to write into an empty workspace.</param>
/// <param name="Detection">What to run (as if the files had been detected in a folder).</param>
/// <param name="SnippetRelativePath">File that holds the snippet (errors in it map back to card lines).</param>
/// <param name="LineOffset">Lines added above the snippet (card line = file line - offset).</param>
public sealed record SnippetProject(
    IReadOnlyDictionary<string, string> Files,
    ProjectDetection Detection,
    string SnippetRelativePath,
    int LineOffset);

/// <summary>
/// Wraps a Code card's snippet in the smallest project its toolchain can build and test: a C# class library or
/// top-level program, a Python module (pytest when it has test functions), a Node script (node --test or --check),
/// a Cargo crate or a Go module. No packages are added, so nothing needs the network.
/// </summary>
public static partial class SnippetProjectScaffolder
{
    /// <summary>Normalised language key, or null when the language cannot be validated as a snippet.</summary>
    public static ValidationEcosystem EcosystemOf(string? language) => Normalize(language) switch
    {
        "csharp" => ValidationEcosystem.DotNet,
        "python" => ValidationEcosystem.Python,
        "javascript" => ValidationEcosystem.Node,
        "rust" => ValidationEcosystem.Rust,
        "go" => ValidationEcosystem.Go,
        _ => ValidationEcosystem.Unknown
    };

    /// <summary>Builds the project, or returns null with the reason in <paramref name="problem"/>.</summary>
    /// <param name="dotnetTargetFramework">e.g. "net10.0", from the installed SDK (C# only).</param>
    public static SnippetProject? Create(string? language, string? code, string? dotnetTargetFramework, out string? problem)
    {
        problem = null;
        string snippet = (code ?? string.Empty).Replace("\r\n", "\n");
        if (string.IsNullOrWhiteSpace(snippet))
        {
            problem = "The Code card is empty.";
            return null;
        }

        switch (Normalize(language))
        {
            case "csharp":
                return CSharp(snippet, dotnetTargetFramework ?? "net10.0");
            case "python":
                return Python(snippet);
            case "javascript":
                return JavaScript(snippet);
            case "rust":
                return Rust(snippet);
            case "go":
                return Go(snippet);
            case "typescript":
                problem = "TypeScript snippets need a project: connect the Code card to a FolderShortcut card with a package.json, then run tests again.";
                return null;
            default:
                problem = $"'{language ?? "plain text"}' snippets can't be built here. Supported: C#, Python, JavaScript, Rust, Go, or connect the card to a project folder (FolderShortcut).";
                return null;
        }
    }

    private static string? Normalize(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "c#" or "cs" or "csharp" or "csx" => "csharp",
        "python" or "py" or "python3" => "python",
        "javascript" or "js" or "node" or "mjs" or "cjs" or "jsx" => "javascript",
        "typescript" or "ts" or "tsx" => "typescript",
        "rust" or "rs" => "rust",
        "go" or "golang" => "go",
        null or "" => null,
        var other => other
    };

    private static SnippetProject CSharp(string snippet, string tfm)
    {
        string body = snippet;
        int offset = 0;
        bool hasTypes = CSharpTypeDeclaration().IsMatch(snippet);
        bool isMemberSnippet = !hasTypes && CSharpMemberStart().IsMatch(StripUsings(snippet, out _));
        string outputType = "Library";
        if (isMemberSnippet)
        {
            // "public int Add(int a, int b) { ... }": members without a class compile inside a wrapper class.
            string members = StripUsings(snippet, out string usings);
            // The using lines keep their place; the two wrapper lines push every member line down by 2.
            var sb = new StringBuilder();
            sb.Append(usings);
            sb.Append("public partial class Snippet\n{\n");
            sb.Append(members);
            sb.Append("\n}\n");
            body = sb.ToString();
            offset = 2;
        }
        else if (!hasTypes)
        {
            outputType = "Exe"; // top-level statements
        }

        string csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>{tfm}</TargetFramework>
                <OutputType>{outputType}</OutputType>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
                <GenerateDocumentationFile>false</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """;
        var files = new Dictionary<string, string>
        {
            ["Snippet.csproj"] = csproj,
            ["Snippet.cs"] = body,
            // Stop the scratch project from inheriting a Directory.Build.props / global.json from the temp folder's parents.
            ["Directory.Build.props"] = "<Project />",
            ["Directory.Build.targets"] = "<Project />"
        };
        return new SnippetProject(files,
            new ProjectDetection(ValidationEcosystem.DotNet, "Snippet.csproj", string.Empty, $"C# snippet ({(outputType == "Exe" ? "top-level program" : "class library")}, build check)", false),
            "Snippet.cs", offset);
    }

    private static SnippetProject Python(string snippet)
    {
        bool hasTests = PythonTest().IsMatch(snippet);
        string file = hasTests ? "test_snippet.py" : "snippet.py";
        return new SnippetProject(new Dictionary<string, string> { [file] = snippet },
            new ProjectDetection(ValidationEcosystem.Python, string.Empty, string.Empty, hasTests ? "Python snippet (pytest)" : "Python snippet (compile check)", hasTests)
            {
                TestRunnerHint = hasTests ? "pytest" : null
            },
            file, 0);
    }

    private static SnippetProject JavaScript(string snippet)
    {
        bool isModule = JsModule().IsMatch(snippet);
        bool hasTests = snippet.Contains("node:test", StringComparison.Ordinal);
        string file = (hasTests ? "snippet.test" : "snippet") + (isModule ? ".mjs" : ".js");
        var detection = new ProjectDetection(ValidationEcosystem.Node, file, string.Empty,
            hasTests ? "JavaScript snippet (node --test)" : "JavaScript snippet (syntax check)", hasTests)
        {
            TestRunnerHint = hasTests ? "node-test" : "node-check"
        };
        return new SnippetProject(new Dictionary<string, string> { [file] = snippet }, detection, file, 0);
    }

    private static SnippetProject Rust(string snippet)
    {
        bool isBinary = RustMain().IsMatch(snippet);
        string file = isBinary ? "src/main.rs" : "src/lib.rs";
        const string cargo = "[package]\nname = \"snippet\"\nversion = \"0.1.0\"\nedition = \"2021\"\n\n[dependencies]\n";
        return new SnippetProject(new Dictionary<string, string> { ["Cargo.toml"] = cargo, [file] = snippet },
            new ProjectDetection(ValidationEcosystem.Rust, string.Empty, string.Empty, "Rust snippet (cargo test)", true),
            file, 0);
    }

    private static SnippetProject Go(string snippet)
    {
        bool hasPackage = GoPackage().IsMatch(snippet);
        bool hasTests = GoTest().IsMatch(snippet);
        string body = hasPackage ? snippet : "package snippet\n\n" + snippet;
        string file = hasTests ? "snippet_test.go" : "snippet.go";
        return new SnippetProject(new Dictionary<string, string> { ["go.mod"] = "module snippet\n\ngo 1.21\n", [file] = body },
            new ProjectDetection(ValidationEcosystem.Go, string.Empty, string.Empty, hasTests ? "Go snippet (go test)" : "Go snippet (go vet)", hasTests),
            file, hasPackage ? 0 : 2);
    }

    private static string StripUsings(string snippet, out string usings)
    {
        var usingLines = new StringBuilder();
        var rest = new StringBuilder();
        bool inHeader = true;
        foreach (string line in snippet.Split('\n'))
        {
            string trimmed = line.Trim();
            if (inHeader && (trimmed.StartsWith("using ", StringComparison.Ordinal) && trimmed.EndsWith(';') || trimmed.Length == 0))
            {
                usingLines.Append(line).Append('\n');
                continue;
            }

            inHeader = false;
            rest.Append(line).Append('\n');
        }

        usings = usingLines.ToString();
        return rest.ToString();
    }

    private static int CountLines(string text) => text.Length == 0 ? 0 : text.Count(c => c == '\n');

    [GeneratedRegex(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|file|unsafe)\s+)*(?:class|record|struct|interface|enum|namespace)\s+\w", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CSharpTypeDeclaration();

    [GeneratedRegex(@"^\s*(?:\[[^\]]*\]\s*)*(?:public|private|protected|internal|static|async|override|virtual|sealed|readonly|const|unsafe)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpMemberStart();

    [GeneratedRegex(@"^\s*(?:async\s+)?def\s+test_\w*\s*\(|^\s*class\s+Test\w*", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PythonTest();

    [GeneratedRegex(@"^\s*(?:import\s|export\s)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex JsModule();

    [GeneratedRegex(@"^\s*(?:pub\s+)?fn\s+main\s*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RustMain();

    [GeneratedRegex(@"^\s*package\s+\w+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GoPackage();

    [GeneratedRegex(@"^\s*func\s+Test\w*\s*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GoTest();
}
