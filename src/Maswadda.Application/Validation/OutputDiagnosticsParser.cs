using System.Globalization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Validation;

/// <summary>
/// Reads build errors and test totals/failures from plain tool output, for steps without a machine-readable report:
/// MSBuild/tsc errors, rustc/cargo, go vet/test, Python tracebacks and the summary lines of pytest, jest, vitest and
/// mocha.
/// </summary>
public static partial class OutputDiagnosticsParser
{
    private const int MaxFailures = 200;

    /// <summary>Compile errors with their locations (duplicates removed).</summary>
    public static IReadOnlyList<TestFailure> ParseBuildErrors(string output)
    {
        var failures = new List<TestFailure>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string message, string? file, int? line)
        {
            string key = $"{file}|{line}|{message}";
            if (failures.Count < MaxFailures && seen.Add(key))
            {
                failures.Add(new TestFailure(name, message.Trim(), string.IsNullOrWhiteSpace(file) ? null : file.Trim(), line));
            }
        }

        string text = output.Replace("\r\n", "\n");
        foreach (Match m in MsBuildError().Matches(text))
        {
            Add(m.Groups["code"].Value, m.Groups["msg"].Value, m.Groups["file"].Value, ToInt(m.Groups["line"].Value));
        }

        foreach (Match m in RustError().Matches(text))
        {
            string code = m.Groups["code"].Success ? m.Groups["code"].Value : "error";
            Add(code, m.Groups["msg"].Value, m.Groups["file"].Value, ToInt(m.Groups["line"].Value));
        }

        foreach (Match m in GoError().Matches(text))
        {
            Add("go", m.Groups["msg"].Value, m.Groups["file"].Value, ToInt(m.Groups["line"].Value));
        }

        foreach (Match m in PythonCompileError().Matches(text))
        {
            Add(m.Groups["type"].Value, m.Groups["msg"].Value, m.Groups["file"].Value, ToInt(m.Groups["line"].Value));
        }

        foreach (Match m in NodeSyntaxError().Matches(text))
        {
            Add(m.Groups["type"].Value, m.Groups["msg"].Value, m.Groups["file"].Value, ToInt(m.Groups["line"].Value));
        }

        if (failures.Count == 0)
        {
            foreach (Match m in LocationlessError().Matches(text))
            {
                Add(m.Groups["code"].Value, m.Groups["msg"].Value, null, null);
            }
        }

        return failures;
    }

    /// <summary>Totals and failures from a test runner's console output (ecosystem-specific where possible).</summary>
    public static TestReport ParseTestOutput(ValidationEcosystem ecosystem, string output)
    {
        string text = output.Replace("\r\n", "\n");
        return ecosystem switch
        {
            ValidationEcosystem.Rust => ParseCargo(text),
            ValidationEcosystem.Go => ParseGo(text),
            ValidationEcosystem.Python when PythonTestRunner.IsUnittestOutput(text) => PythonTestRunner.ParseUnittest(text),
            _ => ParseSummaryLines(text)
        };
    }

    private static TestReport ParseCargo(string text)
    {
        int passed = 0, failed = 0, ignored = 0;
        foreach (Match m in CargoSummary().Matches(text))
        {
            passed += ToInt(m.Groups["p"].Value) ?? 0;
            failed += ToInt(m.Groups["f"].Value) ?? 0;
            ignored += ToInt(m.Groups["i"].Value) ?? 0;
        }

        var failures = new List<TestFailure>();
        foreach (Match section in CargoFailureSection().Matches(text))
        {
            string name = section.Groups["name"].Value;
            string body = section.Groups["body"].Value;
            Match panic = CargoPanic().Match(body);
            string message = panic.Success ? (panic.Groups["msg1"].Success ? panic.Groups["msg1"].Value : panic.Groups["msg2"].Value) : FirstNonEmpty(body) ?? "panicked";
            failures.Add(new TestFailure(name, message.Trim(), panic.Success ? panic.Groups["file"].Value : null,
                panic.Success ? ToInt(panic.Groups["line"].Value) : null, body.Trim()));
        }

        return new TestReport(new TestTotals(passed + failed + ignored, passed, failed, ignored), failures);
    }

    private static TestReport ParseGo(string text)
    {
        int passed = GoPass().Matches(text).Count;
        int skipped = GoSkip().Matches(text).Count;
        var failures = new List<TestFailure>();
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            Match fail = GoFail().Match(lines[i]);
            if (!fail.Success)
            {
                continue;
            }

            string? file = null;
            int? line = null;
            string message = "failed";
            // go test -v prints the t.Error/t.Fatal lines BEFORE the "--- FAIL" line, indented, ending at "=== RUN".
            for (int j = i - 1; j >= 0 && j >= i - 40; j--)
            {
                if (lines[j].StartsWith("=== RUN", StringComparison.Ordinal) || lines[j].StartsWith("--- ", StringComparison.Ordinal))
                {
                    break;
                }

                Match loc = GoTestLocation().Match(lines[j]);
                if (loc.Success)
                {
                    file = loc.Groups["file"].Value;
                    line = ToInt(loc.Groups["line"].Value);
                    message = loc.Groups["msg"].Value;
                }
            }

            failures.Add(new TestFailure(fail.Groups["name"].Value, message.Trim(), file, line));
        }

        return new TestReport(new TestTotals(passed + failures.Count + skipped, passed, failures.Count, skipped), failures);
    }

    private static TestReport ParseSummaryLines(string text)
    {
        // jest: "Tests:       1 failed, 1 skipped, 2 passed, 4 total"
        Match jest = JestSummary().Matches(text).LastOrDefault() ?? Match.Empty;
        if (jest.Success)
        {
            return Totals(ToInt(jest.Groups["p"].Value), ToInt(jest.Groups["f"].Value), ToInt(jest.Groups["s"].Value), ToInt(jest.Groups["t"].Value));
        }

        // vitest: "Tests  1 failed | 2 passed (3)"
        Match vitest = VitestSummary().Matches(text).LastOrDefault() ?? Match.Empty;
        if (vitest.Success)
        {
            string body = vitest.Groups["body"].Value;
            return Totals(Count(body, "passed"), Count(body, "failed"), Count(body, "skipped"), ToInt(vitest.Groups["t"].Value));
        }

        // pytest: "==== 1 failed, 2 passed, 1 skipped in 0.12s ===="
        Match pytest = PytestSummary().Matches(text).LastOrDefault() ?? Match.Empty;
        if (pytest.Success)
        {
            string body = pytest.Groups["body"].Value;
            return Totals(Count(body, "passed"), Count(body, "failed") + Count(body, "error"), Count(body, "skipped"), null);
        }

        // mocha: "  2 passing (10ms)" / "  1 failing"
        Match passing = MochaPassing().Match(text);
        Match failing = MochaFailing().Match(text);
        if (passing.Success || failing.Success)
        {
            return Totals(ToInt(passing.Groups["n"].Value), ToInt(failing.Groups["n"].Value), null, null);
        }

        return TestReport.Empty;
    }

    private static TestReport Totals(int? passed, int? failed, int? skipped, int? total)
    {
        int p = passed ?? 0, f = failed ?? 0, s = skipped ?? 0;
        return new TestReport(new TestTotals(total ?? p + f + s, p, f, s), []);
    }

    private static int Count(string body, string word)
    {
        Match m = Regex.Match(body, @"(\d+)\s+" + word, RegexOptions.CultureInvariant);
        return m.Success ? ToInt(m.Groups[1].Value) ?? 0 : 0;
    }

    private static string? FirstNonEmpty(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    private static int? ToInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;

    // C:\x\File.cs(12,5): error CS1002: ; expected [C:\x\App.csproj]   ·   src/a.ts(3,1): error TS2322: ...
    [GeneratedRegex(@"^\s*(?<file>[^\s(][^(\n]*?)\((?<line>\d+)(?:,(?<col>\d+))?(?:,\d+,\d+)?\)\s*:\s*(?:fatal\s+)?error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<msg>[^\n]*?)(?:\s+\[[^\]\n]*\])?\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MsBuildError();

    // MSBUILD : error MSB1009: Project file does not exist.
    [GeneratedRegex(@"^(?<msg>.*?\berror\s+(?<code>[A-Za-z]+\d+)\s*:.*?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LocationlessError();

    // error[E0308]: mismatched types\n  --> src/lib.rs:3:5
    [GeneratedRegex(@"^error(?:\[(?<code>E\d+)\])?:\s*(?<msg>[^\n]+)\n\s*-->\s*(?<file>[^:\n]+(?::[\\/][^:\n]+)?):(?<line>\d+):\d+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RustError();

    // ./calc.go:3:5: undefined: foo   ·   vet: ./x.go:3:5: ...
    [GeneratedRegex(@"^(?:vet:\s*)?(?<file>\.{0,2}[\\/]?[^\s:\n][^:\n]*\.go):(?<line>\d+):(?:\d+:)?\s*(?<msg>[^\n]+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GoError();

    //   File "./x.py", line 2\n    def f(:\n          ^\nSyntaxError: invalid syntax
    [GeneratedRegex(@"File ""(?<file>[^""]+)"", line (?<line>\d+)(?:[^\n]*\n){1,4}?(?<type>\w*Error):\s*(?<msg>[^\n]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PythonCompileError();

    // C:\x\snippet.js:3\n  foo(\n     ^\n\nSyntaxError: missing ) after argument list
    [GeneratedRegex(@"^(?<file>[^\n]+?\.(?:js|mjs|cjs)):(?<line>\d+)\n(?:[^\n]*\n){0,5}?(?<type>SyntaxError):\s*(?<msg>[^\n]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NodeSyntaxError();

    [GeneratedRegex(@"test result: (?:ok|FAILED)\. (?<p>\d+) passed; (?<f>\d+) failed; (?<i>\d+) ignored", RegexOptions.CultureInvariant)]
    private static partial Regex CargoSummary();

    [GeneratedRegex(@"^---- (?<name>\S+) stdout ----\n(?<body>.*?)(?=^---- |^failures:|^test result:|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CargoFailureSection();

    // Rust 1.73+: "panicked at src/lib.rs:10:9:\nassertion failed"  ·  older: "panicked at 'msg', src/lib.rs:10:9"
    [GeneratedRegex(@"panicked at (?:(?<file>[^:\n']+(?::[\\/][^:\n]+)?):(?<line>\d+):\d+:\n(?<msg1>[^\n]+)|'(?<msg2>[^\n]*)',\s*(?<file>[^:\n]+):(?<line>\d+):\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CargoPanic();

    [GeneratedRegex(@"^\s*--- PASS: ", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GoPass();

    [GeneratedRegex(@"^\s*--- SKIP: ", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GoSkip();

    [GeneratedRegex(@"^\s*--- FAIL: (?<name>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex GoFail();

    [GeneratedRegex(@"^\s+(?<file>[^\s:]+\.go):(?<line>\d+):\s*(?<msg>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex GoTestLocation();

    [GeneratedRegex(@"^Tests:\s+(?:(?<f>\d+) failed,\s*)?(?:(?<s>\d+) skipped,\s*)?(?:\d+ todo,\s*)?(?:(?<p>\d+) passed,\s*)?(?<t>\d+) total", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex JestSummary();

    [GeneratedRegex(@"^\s*Tests\s+(?<body>[^\n(]*?)\s*\((?<t>\d+)\)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VitestSummary();

    [GeneratedRegex(@"^=*\s*(?<body>(?:\d+ (?:failed|passed|skipped|errors?|deselected|xfailed|xpassed|warnings?)(?:,\s*)?)+) in [\d.]+s", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PytestSummary();

    [GeneratedRegex(@"^\s*(?<n>\d+) passing", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MochaPassing();

    [GeneratedRegex(@"^\s*(?<n>\d+) failing", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MochaFailing();
}
