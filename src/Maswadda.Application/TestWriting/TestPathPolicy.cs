using System.Text.RegularExpressions;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.TestWriting;

/// <summary>
/// Product-code protection for the test writer: the one rule that says whether a repo path is a test file it may write.
/// Everything else (product code, project and build files, configuration) is refused, at planning, at every write, when
/// Claude Code's review changes are collected and again at Apply.
/// </summary>
public sealed partial class TestPathPolicy
{
    private static readonly string[] TestFolderNames = ["tests", "test", "__tests__", "spec", "specs", "testing"];

    private readonly TestFrameworkInfo _framework;

    public TestPathPolicy(TestFrameworkInfo framework)
    {
        _framework = framework ?? throw new ArgumentNullException(nameof(framework));
    }

    /// <summary>True when <paramref name="relativePath"/> is a test file (or test data) the test writer may create or change.</summary>
    public bool IsTestPath(string? relativePath) => Explain(relativePath) is null;

    /// <summary>Null when the path is allowed; otherwise why it is refused (one sentence for the user).</summary>
    public string? Explain(string? relativePath)
    {
        string? path = StagedPlanParser.NormalizePath(relativePath);
        if (path is null)
        {
            return $"\"{relativePath}\" is not a safe path inside the repository.";
        }

        if (StagedWritingSession.IsInternalPath(path))
        {
            return $"{path} is an internal file.";
        }

        string file = Path.GetFileName(path);
        string extension = Path.GetExtension(file).ToLowerInvariant();
        bool underTestRoot = _framework.TestRoots.Any(root => TestFrameworkDetector.IsUnder(path, root))
            || (_framework.NewTestProjectPath is { } project && TestFrameworkDetector.IsUnder(path, TestFrameworkDetector.DirectoryOf(project)));
        bool underTestFolder = path.Split('/')[..^1].Any(IsTestFolderName);

        switch (extension)
        {
            case ".cs":
                return underTestRoot || (underTestFolder && file.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase)) || IsInDotNetTestProjectFolder(path)
                    ? null
                    : Refuse(path, "C# files are written only inside a test project");
            case ".csproj":
                return path.Equals(_framework.NewTestProjectPath, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Refuse(path, "project files are never changed (only a NEW test project the plan creates is allowed)");
            case ".py":
                return PythonTestName().IsMatch(file) || file == "conftest.py" || underTestFolder
                    ? null
                    : Refuse(path, "Python files are written only as test_*.py / *_test.py / conftest.py or under a tests folder");
            case ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs" or ".cjs" or ".mts" or ".cts":
                return JsTestName().IsMatch(file) || path.Split('/').Contains("__tests__", StringComparer.OrdinalIgnoreCase)
                    ? null
                    : Refuse(path, "JavaScript/TypeScript files are written only as *.test.* / *.spec.* or under __tests__");
            case ".rs":
                return underTestRoot || path.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) || path.Contains("/tests/", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Refuse(path, "Rust tests are written only as integration tests under tests/ (src/ is product code)");
            case ".go":
                return file.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Refuse(path, "Go files are written only as *_test.go");
            case ".json" or ".yaml" or ".yml" or ".txt" or ".csv" or ".xml" or ".md" or ".snap":
                return underTestRoot || underTestFolder
                    ? null
                    : Refuse(path, "data files are written only inside a test folder (fixtures)");
            default:
                return Refuse(path, "only test files may be written");
        }
    }

    /// <summary>Splits <paramref name="paths"/> into allowed test paths and refusal messages.</summary>
    public (IReadOnlyList<string> Allowed, IReadOnlyList<string> Refused) Partition(IEnumerable<string> paths)
    {
        var allowed = new List<string>();
        var refused = new List<string>();
        foreach (string path in paths)
        {
            if (Explain(path) is { } reason)
            {
                refused.Add(reason);
            }
            else
            {
                allowed.Add(path.Replace('\\', '/'));
            }
        }

        return (allowed, refused);
    }

    private bool IsInDotNetTestProjectFolder(string path)
    {
        // "tests/Calc.Tests/…" or "Calc.UnitTests/…": a folder named like a test project.
        string[] parts = path.Split('/');
        return parts[..^1].Any(p => p.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".UnitTests", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".Test", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".IntegrationTests", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTestFolderName(string folder) =>
        TestFolderNames.Contains(folder, StringComparer.OrdinalIgnoreCase)
        || folder.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
        || folder.EndsWith(".UnitTests", StringComparison.OrdinalIgnoreCase);

    private static string Refuse(string path, string why) => $"{path} is not a test file: {why}. Product code is never modified.";

    [GeneratedRegex(@"^(test_.+|.+_test)\.py$", RegexOptions.IgnoreCase)]
    private static partial Regex PythonTestName();

    [GeneratedRegex(@"\.(test|spec)\.(c|m)?(j|t)sx?$", RegexOptions.IgnoreCase)]
    private static partial Regex JsTestName();
}
