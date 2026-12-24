using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Validation;

namespace Maswadda.Application.TestWriting;

/// <summary>A test framework the test writer knows how to write for.</summary>
public enum TestFrameworkKind
{
    Unknown = 0,
    XUnit = 1,
    NUnit = 2,
    MSTest = 3,
    Pytest = 4,
    Unittest = 5,
    Jest = 6,
    Vitest = 7,
    Mocha = 8,
    NodeTest = 9,
    CargoTest = 10,
    GoTest = 11
}

/// <summary>
/// What the test writer learned about a repository's tests (read-only scan): ecosystem, framework, where new tests go
/// and how they are named, an existing test file to copy the style from, and the evidence for each conclusion.
/// </summary>
public sealed record TestFrameworkInfo
{
    public ValidationEcosystem Ecosystem { get; init; }

    public TestFrameworkKind Framework { get; init; }

    /// <summary>"xUnit", "pytest", "Vitest" …</summary>
    public string DisplayName { get; init; } = "unknown";

    /// <summary>Language used in fences and prompts: csharp, python, typescript, javascript, rust, go.</summary>
    public string Language { get; init; } = "text";

    /// <summary>'/'-separated folder (relative to the repo) where new test files go, e.g. "tests/Calc.Tests".</summary>
    public string TestDirectory { get; init; } = "tests";

    /// <summary>Folders that hold tests (test projects, tests/, __tests__): files under them count as test files.</summary>
    public IReadOnlyList<string> TestRoots { get; init; } = [];

    /// <summary>How a new test file is named, e.g. "{Name}Tests.cs" or "test_{name}.py".</summary>
    public string FileNamePattern { get; init; } = "{Name}Tests";

    /// <summary>An existing test file to copy conventions from ('/'-separated, relative), when there is one.</summary>
    public string? ExampleTestFile { get; init; }

    /// <summary>Conventions for the prompt and the UI, e.g. "[Fact] methods in public classes".</summary>
    public IReadOnlyList<string> Conventions { get; init; } = [];

    /// <summary>Why the detector concluded this (shown in the panel).</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];

    /// <summary>
    /// For .NET without a test project: the project file a new test project must be created at (and run with), e.g.
    /// "tests/Calc.Tests/Calc.Tests.csproj". Null when the repo already has a test project.
    /// </summary>
    public string? NewTestProjectPath { get; init; }

    /// <summary>For .NET: the product project the tests reference ('/'-separated, relative), when one was found.</summary>
    public string? ProductProjectPath { get; init; }

    /// <summary>Package / module / crate name used in imports, when known.</summary>
    public string? PackageName { get; init; }

    public bool IsKnown => Framework != TestFrameworkKind.Unknown;

    /// <summary>"xUnit (.NET), tests in tests/Calc.Tests".</summary>
    public string Headline => IsKnown
        ? $"{DisplayName} ({Ecosystem}), new tests in {TestDirectory}/"
        : "No test framework detected";

    /// <summary>A new test file's path for a subject named <paramref name="subject"/> (e.g. a class or module).</summary>
    public string SuggestFilePath(string subject)
    {
        string clean = Regex.Replace(subject ?? string.Empty, "[^A-Za-z0-9_]", string.Empty);
        if (clean.Length == 0)
        {
            clean = "Task";
        }

        string snake = Regex.Replace(clean, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();
        string name = FileNamePattern
            .Replace("{Name}", char.ToUpperInvariant(clean[0]) + clean[1..], StringComparison.Ordinal)
            .Replace("{name}", snake, StringComparison.Ordinal);
        return (TestDirectory.Length == 0 ? name : TestDirectory.TrimEnd('/') + "/" + name).Replace('\\', '/');
    }
}

/// <summary>
/// Detects the test framework and conventions of a repository by reading project files and existing tests (never
/// writing anything): xUnit / NUnit / MSTest for .NET, pytest / unittest for Python, Jest / Vitest / Mocha / node:test
/// for JavaScript and TypeScript, cargo test for Rust and go test for Go.
/// </summary>
public static partial class TestFrameworkDetector
{
    private const int MaxDepth = 5;
    private const int MaxFiles = 6000;

    public static TestFrameworkInfo Detect(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return new TestFrameworkInfo { Evidence = [$"Folder not found: {root}"] };
        }

        IReadOnlyList<string> files = ListFiles(root);
        return DetectDotNet(root, files)
            ?? DetectNode(root, files)
            ?? DetectPython(root, files)
            ?? DetectRust(root, files)
            ?? DetectGo(root, files)
            ?? new TestFrameworkInfo { Evidence = ["No .NET, Node, Python, Rust or Go project files were found."] };
    }

    // ------------------------------------------------------------------ .NET

    private static TestFrameworkInfo? DetectDotNet(string root, IReadOnlyList<string> files)
    {
        List<string> projects = files.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToList();
        if (projects.Count == 0)
        {
            return null;
        }

        var evidence = new List<string>();
        List<string> testProjects = projects.Where(p => ProjectDetector.IsTestProject(Path.Combine(root, p))).ToList();
        if (testProjects.Count > 0)
        {
            string chosen = testProjects.OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).First();
            string text = SafeRead(Path.Combine(root, chosen));
            TestFrameworkKind kind = DotNetKind(text);
            string dir = DirectoryOf(chosen);
            evidence.Add($"Test project {chosen} references {Display(kind)}.");
            string? example = files
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && IsUnder(f, dir) && Path.GetFileName(f).EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Length)
                .FirstOrDefault();
            if (example is not null)
            {
                evidence.Add($"Existing tests such as {example} show the style to follow.");
            }

            string? product = ReferencedProject(root, chosen, text) ?? projects.FirstOrDefault(p => !testProjects.Contains(p));
            return new TestFrameworkInfo
            {
                Ecosystem = ValidationEcosystem.DotNet,
                Framework = kind,
                DisplayName = Display(kind),
                Language = "csharp",
                TestDirectory = dir,
                TestRoots = testProjects.Select(DirectoryOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                FileNamePattern = "{Name}Tests.cs",
                ExampleTestFile = example,
                Conventions = DotNetConventions(kind),
                Evidence = evidence,
                ProductProjectPath = product,
                PackageName = product is null ? null : Path.GetFileNameWithoutExtension(product)
            };
        }

        string productProject = projects.OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).First();
        string productName = Path.GetFileNameWithoutExtension(productProject);
        string newDir = $"tests/{productName}.Tests";
        evidence.Add($"No test project found; a new xUnit project would go in {newDir}/ and reference {productProject}.");
        IReadOnlyList<string> conventions = DotNetConventions(TestFrameworkKind.XUnit);
        bool hasNamespace = files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Take(200)
            .Any(f => Regex.IsMatch(SafeRead(Path.Combine(root, f)), @"^\s*namespace\s+\w", RegexOptions.Multiline));
        if (!hasNamespace)
        {
            conventions = [.. conventions, "The code under test has no namespace: do not add a using line for it"];
        }

        return new TestFrameworkInfo
        {
            Ecosystem = ValidationEcosystem.DotNet,
            Framework = TestFrameworkKind.XUnit,
            DisplayName = "xUnit (new test project)",
            Language = "csharp",
            TestDirectory = newDir,
            TestRoots = [newDir],
            FileNamePattern = "{Name}Tests.cs",
            Conventions = conventions,
            Evidence = evidence,
            NewTestProjectPath = $"{newDir}/{productName}.Tests.csproj",
            ProductProjectPath = productProject,
            PackageName = hasNamespace ? productName : null
        };
    }

    private static TestFrameworkKind DotNetKind(string csproj) =>
        csproj.Contains("NUnit", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.NUnit
        : csproj.Contains("MSTest", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.MSTest
        : TestFrameworkKind.XUnit;

    private static IReadOnlyList<string> DotNetConventions(TestFrameworkKind kind) => kind switch
    {
        TestFrameworkKind.NUnit => ["[TestFixture] public classes with [Test] / [TestCase] methods", "Assert.That(actual, Is.EqualTo(expected))", "File name {Class}Tests.cs, one test class per class under test"],
        TestFrameworkKind.MSTest => ["[TestClass] public classes with [TestMethod] / [DataRow] methods", "Assert.AreEqual(expected, actual)", "File name {Class}Tests.cs, one test class per class under test"],
        _ => ["public classes with [Fact] / [Theory] + [InlineData] methods", "Assert.Equal(expected, actual); Assert.Throws<T>(...)", "File name {Class}Tests.cs, one test class per class under test", "Method names Subject_Condition_Expectation"]
    };

    /// <summary>The first &lt;ProjectReference&gt; of a test project, as a repo-relative path.</summary>
    private static string? ReferencedProject(string root, string testProject, string text)
    {
        Match match = ProjectReference().Match(text);
        if (!match.Success)
        {
            return null;
        }

        try
        {
            string full = Path.GetFullPath(Path.Combine(root, DirectoryOf(testProject), match.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar)));
            return File.Exists(full) ? Path.GetRelativePath(root, full).Replace('\\', '/') : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ Node

    private static TestFrameworkInfo? DetectNode(string root, IReadOnlyList<string> files)
    {
        string? packageJson = files.Where(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Count(c => c == '/')).FirstOrDefault();
        if (packageJson is null)
        {
            return null;
        }

        var evidence = new List<string>();
        string text = SafeRead(Path.Combine(root, packageJson));
        (HashSet<string> deps, string testScript, string? name) = ReadPackage(text);
        TestFrameworkKind kind =
            deps.Contains("vitest") || testScript.Contains("vitest", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.Vitest
            : deps.Contains("jest") || deps.Contains("ts-jest") || testScript.Contains("jest", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.Jest
            : deps.Contains("mocha") || testScript.Contains("mocha", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.Mocha
            : testScript.Contains("node --test", StringComparison.OrdinalIgnoreCase) || testScript.Contains("node:test", StringComparison.OrdinalIgnoreCase) ? TestFrameworkKind.NodeTest
            : TestFrameworkKind.Unknown;
        evidence.Add(kind == TestFrameworkKind.Unknown
            ? $"{packageJson} names no test runner (vitest, jest, mocha or node --test)."
            : $"{packageJson} uses {Display(kind)} (dependency or test script).");

        bool typescript = files.Any(f => Path.GetFileName(f).Equals("tsconfig.json", StringComparison.OrdinalIgnoreCase));
        List<string> existing = files.Where(IsJsTestFileName).ToList();
        string extension = existing.Select(Path.GetExtension).GroupBy(e => e, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
            ?? (typescript ? ".ts" : ".js");
        string suffix = existing.Any(f => f.Contains(".spec.", StringComparison.OrdinalIgnoreCase)) && !existing.Any(f => f.Contains(".test.", StringComparison.OrdinalIgnoreCase)) ? ".spec" : ".test";
        string? example = existing.OrderBy(f => f.Length).FirstOrDefault();
        string dir = example is not null ? DirectoryOf(example)
            : files.Any(f => f.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)) ? "tests"
            : files.Any(f => f.StartsWith("__tests__/", StringComparison.OrdinalIgnoreCase)) ? "__tests__"
            : "tests";
        if (example is not null)
        {
            evidence.Add($"Existing tests such as {example}.");
        }

        var roots = new List<string> { dir };
        roots.AddRange(files.Where(f => f.Contains("/__tests__/", StringComparison.OrdinalIgnoreCase) || f.StartsWith("__tests__/", StringComparison.OrdinalIgnoreCase))
            .Select(f => f[..(f.IndexOf("__tests__", StringComparison.OrdinalIgnoreCase) + "__tests__".Length)]));
        return new TestFrameworkInfo
        {
            Ecosystem = ValidationEcosystem.Node,
            Framework = kind,
            DisplayName = Display(kind),
            Language = typescript || extension is ".ts" or ".tsx" ? "typescript" : "javascript",
            TestDirectory = dir,
            TestRoots = roots.Where(r => r is "tests" or "test" or "__tests__" || r.EndsWith("__tests__", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            FileNamePattern = "{name}" + suffix + extension,
            ExampleTestFile = example,
            Conventions = kind switch
            {
                TestFrameworkKind.Vitest => ["import { describe, it, expect } from 'vitest'", "describe('<subject>', () => { it('<behaviour>', () => { expect(x).toBe(y) }) })"],
                TestFrameworkKind.Jest => ["describe / it / expect globals (no import needed)", "expect(x).toBe(y); expect(() => f()).toThrow()"],
                TestFrameworkKind.Mocha => ["describe / it with node:assert (assert.strictEqual)"],
                TestFrameworkKind.NodeTest => ["import test from 'node:test' and assert from 'node:assert/strict'", "import the code under test by its relative path with the extension, e.g. import { add } from '../calc.js'"],
                _ => ["describe / it / expect"]
            },
            Evidence = evidence,
            PackageName = name
        };
    }

    private static (HashSet<string> Deps, string TestScript, string? Name) ReadPackage(string json)
    {
        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string script = string.Empty;
        string? name = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (string section in new[] { "dependencies", "devDependencies", "peerDependencies" })
            {
                if (doc.RootElement.TryGetProperty(section, out JsonElement obj) && obj.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty dep in obj.EnumerateObject())
                    {
                        deps.Add(dep.Name);
                    }
                }
            }

            if (doc.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.TryGetProperty("test", out JsonElement test) && test.ValueKind == JsonValueKind.String)
            {
                script = test.GetString() ?? string.Empty;
            }

            if (doc.RootElement.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String)
            {
                name = n.GetString();
            }
        }
        catch (JsonException)
        {
            // Not valid JSON: no dependencies known.
        }

        return (deps, script, name);
    }

    private static bool IsJsTestFileName(string path)
    {
        string file = Path.GetFileName(path);
        return JsTestName().IsMatch(file) || path.Contains("__tests__/", StringComparison.OrdinalIgnoreCase) && JsSource().IsMatch(file);
    }

    // ------------------------------------------------------------------ Python

    private static TestFrameworkInfo? DetectPython(string root, IReadOnlyList<string> files)
    {
        List<string> python = files.Where(f => f.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).ToList();
        bool hasProject = files.Any(f => Path.GetFileName(f) is "pyproject.toml" or "setup.py" or "setup.cfg" or "requirements.txt" or "pytest.ini" or "tox.ini");
        if (python.Count == 0 && !hasProject)
        {
            return null;
        }

        var evidence = new List<string>();
        List<string> tests = python.Where(f => IsPythonTestFileName(Path.GetFileName(f))).ToList();
        bool pytestConfig = files.Any(f => Path.GetFileName(f) is "pytest.ini" or "conftest.py")
            || ContainsAny(root, files, ["pyproject.toml", "setup.cfg", "tox.ini"], ["[tool.pytest", "[tool:pytest", "[pytest]"])
            || ContainsAny(root, files, ["requirements.txt", "requirements-dev.txt", "dev-requirements.txt", "pyproject.toml"], ["pytest"]);
        bool unittestChosen = files.Contains("pyproject.toml", StringComparer.OrdinalIgnoreCase) && PythonTestRunner.UsesUnittest(SafeRead(Path.Combine(root, "pyproject.toml")));
        bool unittestOnly = unittestChosen || !pytestConfig && tests.Count > 0 && tests.Take(5).All(t => SafeRead(Path.Combine(root, t)).Contains("import unittest", StringComparison.Ordinal));
        TestFrameworkKind kind = unittestOnly ? TestFrameworkKind.Unittest : TestFrameworkKind.Pytest;
        evidence.Add(unittestChosen ? "The project uses unittest, which comes with Python." : pytestConfig ? "pytest is configured (pytest.ini, conftest.py, pyproject or requirements)."
            : unittestOnly ? "Existing tests import unittest and pytest is not configured."
            : "No pytest configuration found; pytest is assumed (it also runs unittest tests).");
        string? example = tests.OrderBy(f => f.Length).FirstOrDefault();
        string dir = example is not null ? DirectoryOf(example) : "tests";
        if (example is not null)
        {
            evidence.Add($"Existing tests such as {example}.");
        }

        string? package = files.Where(f => Path.GetFileName(f) == "__init__.py" && !IsUnder(f, "tests") && !IsUnder(f, "test"))
            .Select(DirectoryOf).OrderBy(d => d.Count(c => c == '/')).FirstOrDefault();
        return new TestFrameworkInfo
        {
            Ecosystem = ValidationEcosystem.Python,
            Framework = kind,
            DisplayName = Display(kind),
            Language = "python",
            TestDirectory = dir,
            TestRoots = new[] { dir, "tests", "test" }.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            FileNamePattern = "test_{name}.py",
            ExampleTestFile = example,
            Conventions = kind == TestFrameworkKind.Unittest
                ? ["class TestX(unittest.TestCase) with test_* methods", "self.assertEqual(actual, expected)", "import the module under test by its file name, e.g. from snippet import add"]
                : ["plain test_* functions with assert", "pytest.raises(ErrorType) for errors", "pytest.mark.parametrize for cases"],
            Evidence = evidence,
            PackageName = package?.Replace('/', '.')
        };
    }

    private static bool IsPythonTestFileName(string file) =>
        (file.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || file.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase)) && file.EndsWith(".py", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ Rust and Go

    private static TestFrameworkInfo? DetectRust(string root, IReadOnlyList<string> files)
    {
        string? cargo = files.Where(f => Path.GetFileName(f).Equals("Cargo.toml", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Length).FirstOrDefault();
        if (cargo is null)
        {
            return null;
        }

        string dir = DirectoryOf(cargo);
        string tests = dir.Length == 0 ? "tests" : dir + "/tests";
        Match name = CargoName().Match(SafeRead(Path.Combine(root, cargo)));
        string? crate = name.Success ? name.Groups["name"].Value.Replace('-', '_') : null;
        string? example = files.FirstOrDefault(f => IsUnder(f, tests) && f.EndsWith(".rs", StringComparison.OrdinalIgnoreCase));
        return new TestFrameworkInfo
        {
            Ecosystem = ValidationEcosystem.Rust,
            Framework = TestFrameworkKind.CargoTest,
            DisplayName = "cargo test",
            Language = "rust",
            TestDirectory = tests,
            TestRoots = [tests],
            FileNamePattern = "{name}_test.rs",
            ExampleTestFile = example,
            Conventions = ["integration tests in tests/*.rs using the crate's public API" + (crate is null ? string.Empty : $" (use {crate}::…)"), "#[test] fn name() with assert_eq!(actual, expected)", "Unit tests inside src/ files are product code and are never edited"],
            Evidence = [$"{cargo} found; integration tests go in {tests}/ (src/ files are never changed)."],
            PackageName = crate
        };
    }

    private static TestFrameworkInfo? DetectGo(string root, IReadOnlyList<string> files)
    {
        string? mod = files.Where(f => Path.GetFileName(f).Equals("go.mod", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Length).FirstOrDefault();
        if (mod is null)
        {
            return null;
        }

        Match module = GoModule().Match(SafeRead(Path.Combine(root, mod)));
        string? example = files.FirstOrDefault(f => f.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase));
        string? firstPackageDir = files.Where(f => f.EndsWith(".go", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase))
            .Select(DirectoryOf).OrderBy(d => d.Count(c => c == '/')).FirstOrDefault();
        return new TestFrameworkInfo
        {
            Ecosystem = ValidationEcosystem.Go,
            Framework = TestFrameworkKind.GoTest,
            DisplayName = "go test",
            Language = "go",
            TestDirectory = firstPackageDir ?? DirectoryOf(mod),
            TestRoots = [],
            FileNamePattern = "{name}_test.go",
            ExampleTestFile = example,
            Conventions = ["*_test.go next to the code, same package", "func TestXxx(t *testing.T) with t.Errorf / table-driven cases"],
            Evidence = [$"{mod} found" + (module.Success ? $" (module {module.Groups["module"].Value})" : string.Empty) + "; tests go next to the code as *_test.go."],
            PackageName = module.Success ? module.Groups["module"].Value : null
        };
    }

    // ------------------------------------------------------------------ helpers

    public static string Display(TestFrameworkKind kind) => kind switch
    {
        TestFrameworkKind.XUnit => "xUnit",
        TestFrameworkKind.NUnit => "NUnit",
        TestFrameworkKind.MSTest => "MSTest",
        TestFrameworkKind.Pytest => "pytest",
        TestFrameworkKind.Unittest => "unittest",
        TestFrameworkKind.Jest => "Jest",
        TestFrameworkKind.Vitest => "Vitest",
        TestFrameworkKind.Mocha => "Mocha",
        TestFrameworkKind.NodeTest => "node:test",
        TestFrameworkKind.CargoTest => "cargo test",
        TestFrameworkKind.GoTest => "go test",
        _ => "unknown"
    };

    /// <summary>Repo files ('/'-separated, relative), skipping build output and tool folders.</summary>
    public static IReadOnlyList<string> ListFiles(string root)
    {
        var results = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0 && results.Count < MaxFiles)
        {
            (string dir, int depth) = queue.Dequeue();
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    results.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
                    if (results.Count >= MaxFiles)
                    {
                        break;
                    }
                }

                if (depth >= MaxDepth)
                {
                    continue;
                }

                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (!ProjectDetector.IgnoredDirectoryNames.Contains(name) && !name.StartsWith('.'))
                    {
                        queue.Enqueue((sub, depth + 1));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable folders.
            }
        }

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    internal static string DirectoryOf(string relativePath)
    {
        int slash = relativePath.LastIndexOf('/');
        return slash < 0 ? string.Empty : relativePath[..slash];
    }

    internal static bool IsUnder(string relativePath, string directory) =>
        directory.Length == 0 || relativePath.StartsWith(directory.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsAny(string root, IReadOnlyList<string> files, string[] names, string[] needles) =>
        files.Where(f => names.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            .Any(f => needles.Any(n => SafeRead(Path.Combine(root, f)).Contains(n, StringComparison.OrdinalIgnoreCase)));

    internal static string SafeRead(string path, int maxBytes = 512 * 1024)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= maxBytes ? File.ReadAllText(path) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    [GeneratedRegex(@"<ProjectReference\s+Include=""(?<path>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"\.(test|spec)\.(c|m)?(j|t)sx?$", RegexOptions.IgnoreCase)]
    private static partial Regex JsTestName();

    [GeneratedRegex(@"\.(c|m)?(j|t)sx?$", RegexOptions.IgnoreCase)]
    private static partial Regex JsSource();

    [GeneratedRegex(@"^\s*name\s*=\s*""(?<name>[^""]+)""", RegexOptions.Multiline)]
    private static partial Regex CargoName();

    [GeneratedRegex(@"^\s*module\s+(?<module>\S+)", RegexOptions.Multiline)]
    private static partial Regex GoModule();
}
