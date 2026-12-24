using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Validation;

/// <summary>
/// Finds the project in a folder (read-only scan): .NET (nearest .slnx/.sln/.csproj), Rust (Cargo.toml), Go
/// (go.mod), Node (package.json) or Python (pyproject/setup/pytest config or test files). The shallowest folder with
/// a marker wins, then the ecosystem order above. Build-output and dependency folders are never scanned.
/// </summary>
public sealed partial class ProjectDetector
{
    /// <summary>Folders skipped by detection, copies and workspace change tracking.</summary>
    public static readonly IReadOnlySet<string> IgnoredDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".vscode", "bin", "obj", "node_modules", "target", "dist", "out",
        "__pycache__", ".pytest_cache", ".mypy_cache", ".tox", ".venv", "venv", "env", "TestResults", ".next", ".turbo",
        ".gradle", "coverage", ".nuget"
    };

    private const int MaxDepth = 3;
    private const string DefaultNpmTestScript = "Error: no test specified";

    public ProjectDetection Detect(string folder, ValidationEcosystem? only = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return ProjectDetection.None($"Folder not found: {folder}");
        }

        string root = Path.GetFullPath(folder);
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        while (queue.Count > 0 && visited < 4000)
        {
            (string dir, int depth) = queue.Dequeue();
            visited++;
            ProjectDetection? found = DetectIn(root, dir, only);
            if (found is not null)
            {
                return found;
            }

            if (depth >= MaxDepth)
            {
                continue;
            }

            foreach (string child in SafeDirectories(dir))
            {
                if (!IgnoredDirectoryNames.Contains(Path.GetFileName(child)) && !Path.GetFileName(child).StartsWith('.'))
                {
                    queue.Enqueue((child, depth + 1));
                }
            }
        }

        string what = only is null ? ".NET, Python, Node, Rust or Go project" : $"{only} project";
        return ProjectDetection.None($"No {what} was found in {root} (searched {MaxDepth} levels deep).");
    }

    private ProjectDetection? DetectIn(string root, string dir, ValidationEcosystem? only)
    {
        string relative = Relative(root, dir);
        bool Wants(ValidationEcosystem e) => only is null || only == e;

        if (Wants(ValidationEcosystem.DotNet) && DetectDotNet(root, dir, relative) is { } dotnet)
        {
            return dotnet;
        }

        if (Wants(ValidationEcosystem.Rust) && File.Exists(Path.Combine(dir, "Cargo.toml")))
        {
            return new ProjectDetection(ValidationEcosystem.Rust, string.Empty, relative, $"{Display(relative, "Cargo.toml")} (Rust crate)", true);
        }

        if (Wants(ValidationEcosystem.Go) && File.Exists(Path.Combine(dir, "go.mod")))
        {
            return new ProjectDetection(ValidationEcosystem.Go, string.Empty, relative, $"{Display(relative, "go.mod")} (Go module)", true);
        }

        if (Wants(ValidationEcosystem.Node) && File.Exists(Path.Combine(dir, "package.json")) && DetectNode(dir, relative) is { } node)
        {
            return node;
        }

        if (Wants(ValidationEcosystem.Python) && DetectPython(dir, relative, isRoot: relative.Length == 0) is { } python)
        {
            return python;
        }

        return null;
    }

    // ---- .NET ----------------------------------------------------------------------------------------------

    private static ProjectDetection? DetectDotNet(string root, string dir, string relative)
    {
        string folderName = Path.GetFileName(dir.TrimEnd('\\', '/'));
        string? Pick(string pattern)
        {
            string[] files = SafeFiles(dir, pattern);
            if (files.Length == 0)
            {
                return null;
            }

            return files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(folderName, StringComparison.OrdinalIgnoreCase))
                   ?? files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).First();
        }

        string? solution = Pick("*.slnx") ?? Pick("*.sln");
        string? project = solution is null ? Pick("*.csproj") ?? Pick("*.fsproj") ?? Pick("*.vbproj") : null;
        string? chosen = solution ?? project;
        if (chosen is null)
        {
            return null;
        }

        IEnumerable<string> projectsToCheck = solution is not null
            ? EnumerateFilesLimited(dir, ["*.csproj", "*.fsproj", "*.vbproj"], depth: 4)
            : [chosen];
        bool hasTests = projectsToCheck.Any(IsTestProject);
        string kind = solution is not null ? ".NET solution" : ".NET project";
        return new ProjectDetection(ValidationEcosystem.DotNet, Path.GetFileName(chosen), relative,
            $"{Display(relative, Path.GetFileName(chosen))} ({kind}{(hasTests ? ", with tests" : ", no test projects")})", hasTests);
    }

    public static bool IsTestProject(string projectFile)
    {
        try
        {
            var info = new FileInfo(projectFile);
            if (!info.Exists || info.Length > 2_000_000)
            {
                return false;
            }

            string text = File.ReadAllText(projectFile);
            return TestProjectMarker().IsMatch(text);
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"Microsoft\.NET\.Test\.Sdk|<IsTestProject>\s*true|Include=""(xunit|xunit\.v3|NUnit|MSTest\.TestFramework|MSTest)""|Sdk=""MSTest\.Sdk", RegexOptions.IgnoreCase)]
    private static partial Regex TestProjectMarker();

    // ---- Node ----------------------------------------------------------------------------------------------

    private static ProjectDetection? DetectNode(string dir, string relative)
    {
        string? testScript = null;
        string? buildScript = null;
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "package.json")),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object)
            {
                testScript = scripts.TryGetProperty("test", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                buildScript = scripts.TryGetProperty("build", out JsonElement b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
            }

            foreach (string section in new[] { "dependencies", "devDependencies" })
            {
                if (doc.RootElement.TryGetProperty(section, out JsonElement deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty dep in deps.EnumerateObject())
                    {
                        dependencies.Add(dep.Name);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ProjectDetection(ValidationEcosystem.Node, "package.json", relative, $"{Display(relative, "package.json")} (unreadable: {ex.Message})", false);
        }

        string packageManager = File.Exists(Path.Combine(dir, "pnpm-lock.yaml")) ? "pnpm"
            : File.Exists(Path.Combine(dir, "yarn.lock")) ? "yarn"
            : "npm";
        bool realTestScript = !string.IsNullOrWhiteSpace(testScript) && !testScript.Contains(DefaultNpmTestScript, StringComparison.OrdinalIgnoreCase);
        string? hint = null;
        bool hasTests = realTestScript;
        if (realTestScript)
        {
            hint = testScript!.Trim() == "node --test" ? "node-test" // the same command, with a readable report
                : testScript.Contains("vitest", StringComparison.OrdinalIgnoreCase) ? "vitest"
                : testScript.Contains("jest", StringComparison.OrdinalIgnoreCase) && dependencies.Contains("jest-junit") ? "jest-junit"
                : testScript.Contains("jest", StringComparison.OrdinalIgnoreCase) ? "jest"
                : null;
        }
        else if (HasNodeTestFiles(dir))
        {
            hint = "node-test";
            hasTests = true;
        }
        else if (!string.IsNullOrWhiteSpace(buildScript))
        {
            hint = "build";
        }

        string[] seeds = Directory.Exists(Path.Combine(dir, "node_modules"))
            ? [relative.Length == 0 ? "node_modules" : Path.Combine(relative, "node_modules")]
            : [];
        string summary = hint switch
        {
            "node-test" => "node --test files",
            "build" => "build script only, no tests",
            null when !hasTests => "no test or build script",
            _ => $"{packageManager} test{(hint is null ? string.Empty : " · " + hint)}"
        };
        return new ProjectDetection(ValidationEcosystem.Node, "package.json", relative, $"{Display(relative, "package.json")} (Node: {summary})", hasTests)
        {
            PackageManager = packageManager,
            TestRunnerHint = hint,
            SeedFolders = seeds
        };
    }

    private static bool HasNodeTestFiles(string dir) =>
        SafeFiles(dir, "*.test.js").Length + SafeFiles(dir, "*.test.mjs").Length + SafeFiles(dir, "*.test.cjs").Length > 0 ||
        (Directory.Exists(Path.Combine(dir, "test")) && EnumerateFilesLimited(Path.Combine(dir, "test"), ["*.js", "*.mjs", "*.cjs"], depth: 2).Any());

    // ---- Python --------------------------------------------------------------------------------------------

    private static readonly string[] PythonMarkers = ["pyproject.toml", "setup.py", "setup.cfg", "pytest.ini", "tox.ini", "requirements.txt"];

    private static ProjectDetection? DetectPython(string dir, string relative, bool isRoot)
    {
        string? marker = PythonMarkers.FirstOrDefault(m => File.Exists(Path.Combine(dir, m)));
        bool hasTestFiles = EnumerateFilesLimited(dir, ["test_*.py", "*_test.py"], depth: 3).Any();
        if (marker is null && !(isRoot && (hasTestFiles || SafeFiles(dir, "*.py").Length > 0)))
        {
            return null;
        }

        string? venvPython = new[] { ".venv", "venv", "env" }
            .Select(v => Path.Combine(dir, v))
            .Where(v => File.Exists(Path.Combine(v, "pyvenv.cfg")))
            .Select(v => Path.Combine(v, "Scripts", "python.exe"))
            .FirstOrDefault(File.Exists);
        bool unittest = hasTestFiles && marker == "pyproject.toml" && PythonTestRunner.UsesUnittest(File.ReadAllText(Path.Combine(dir, marker)));
        string runner = unittest ? PythonTestRunner.UnittestHint : "pytest";
        string what = hasTestFiles ? runner : "compile check, no test files";
        return new ProjectDetection(ValidationEcosystem.Python, unittest && Directory.Exists(Path.Combine(dir, "tests")) ? "tests" : string.Empty, relative,
            $"{Display(relative, marker ?? "*.py")} (Python: {what}{(venvPython is null ? string.Empty : ", project venv")})", hasTestFiles)
        {
            TestRunnerHint = hasTestFiles ? runner : null,
            PythonExecutable = venvPython
        };
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private static string Relative(string root, string dir)
    {
        string rel = Path.GetRelativePath(root, dir);
        return rel == "." ? string.Empty : rel;
    }

    private static string Display(string relative, string file) => relative.Length == 0 ? file : Path.Combine(relative, file);

    private static string[] SafeFiles(string dir, string pattern)
    {
        try
        {
            return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try
        {
            return Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> EnumerateFilesLimited(string dir, string[] patterns, int depth)
    {
        foreach (string pattern in patterns)
        {
            foreach (string file in SafeFiles(dir, pattern))
            {
                yield return file;
            }
        }

        if (depth <= 0)
        {
            yield break;
        }

        foreach (string child in SafeDirectories(dir))
        {
            string name = Path.GetFileName(child);
            if (IgnoredDirectoryNames.Contains(name) || name.StartsWith('.'))
            {
                continue;
            }

            foreach (string file in EnumerateFilesLimited(child, patterns, depth - 1))
            {
                yield return file;
            }
        }
    }
}
