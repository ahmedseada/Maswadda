using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Validation;

namespace Maswadda.Application.TestWriting;

/// <summary>How one test ended.</summary>
public enum TestOutcomeKind
{
    Passed = 0,
    Failed = 1,
    Skipped = 2
}

/// <summary>One test's result (passing ones included, unlike <see cref="ValidationResult.Failures"/>).</summary>
public sealed record TestOutcome(string Name, TestOutcomeKind Kind, string? Message = null, string? Details = null, string? FilePath = null, int? Line = null);

/// <summary>
/// Reads every test's outcome of a run: TRX (dotnet) and JUnit XML (pytest, vitest, jest-junit, node --test) from the
/// run's report folder, else cargo/go output lines. Read-only.
/// </summary>
public static partial class TestOutcomeReader
{
    public static IReadOnlyList<TestOutcome> Read(string? reportsDirectory, ValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var outcomes = new List<TestOutcome>();
        if (reportsDirectory is not null && Directory.Exists(reportsDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(reportsDirectory, "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".trx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    string xml = File.ReadAllText(file);
                    outcomes.AddRange(file.EndsWith(".trx", StringComparison.OrdinalIgnoreCase) ? ParseTrx(xml) : ParseJUnit(xml));
                }
                catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
                {
                    // A half-written report: use what the result itself says below.
                }
            }
        }

        if (outcomes.Count == 0)
        {
            outcomes.AddRange(FromOutput(result.Ecosystem, result.OutputTail));
        }

        // Failures the runner parsed but the reports missed (or output-only runners).
        foreach (TestFailure failure in result.BuildFailed ? [] : result.Failures)
        {
            if (!outcomes.Any(o => o.Kind == TestOutcomeKind.Failed && SameTest(o.Name, failure.Name)))
            {
                outcomes.RemoveAll(o => SameTest(o.Name, failure.Name));
                outcomes.Add(new TestOutcome(failure.Name, TestOutcomeKind.Failed, failure.Message, failure.Details, failure.FilePath, failure.Line));
            }
        }

        return outcomes;
    }

    public static IReadOnlyList<TestOutcome> ParseTrx(string xml)
    {
        XDocument doc = XDocument.Parse(xml);
        var outcomes = new List<TestOutcome>();
        foreach (XElement result in doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
        {
            string name = (string?)result.Attribute("testName") ?? "(unnamed test)";
            string outcome = (string?)result.Attribute("outcome") ?? string.Empty;
            TestOutcomeKind kind = outcome.ToLowerInvariant() switch
            {
                "passed" => TestOutcomeKind.Passed,
                "failed" or "error" or "timeout" or "aborted" => TestOutcomeKind.Failed,
                _ => TestOutcomeKind.Skipped
            };
            XElement? error = result.Descendants().FirstOrDefault(e => e.Name.LocalName == "ErrorInfo");
            string? message = error?.Elements().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value.Trim();
            string? stack = error?.Elements().FirstOrDefault(e => e.Name.LocalName == "StackTrace")?.Value.Trim();
            (string? file, int? line) = TrxResultParser.FirstStackLocation(stack);
            outcomes.Add(new TestOutcome(name, kind, message, stack, file, line));
        }

        return outcomes;
    }

    public static IReadOnlyList<TestOutcome> ParseJUnit(string xml)
    {
        XDocument doc = XDocument.Parse(xml);
        var outcomes = new List<TestOutcome>();
        foreach (XElement testCase in doc.Descendants().Where(e => e.Name.LocalName == "testcase"))
        {
            string name = (string?)testCase.Attribute("name") ?? "(unnamed test)";
            string? className = (string?)testCase.Attribute("classname");
            string full = string.IsNullOrWhiteSpace(className) || name.StartsWith(className, StringComparison.Ordinal) ? name : className + "." + name;
            XElement? problem = testCase.Elements().FirstOrDefault(e => e.Name.LocalName is "failure" or "error");
            if (problem is not null)
            {
                string details = problem.Value.Trim();
                string message = (string?)problem.Attribute("message") is { Length: > 0 } m ? m : details.Split('\n').FirstOrDefault()?.Trim() ?? problem.Name.LocalName;
                (string? file, int? line) = JUnitResultParser.FindLocation(details, (string?)testCase.Attribute("file"));
                outcomes.Add(new TestOutcome(full, TestOutcomeKind.Failed, message, details, file ?? (string?)testCase.Attribute("file"), line));
            }
            else
            {
                outcomes.Add(new TestOutcome(full, testCase.Elements().Any(e => e.Name.LocalName == "skipped") ? TestOutcomeKind.Skipped : TestOutcomeKind.Passed));
            }
        }

        return outcomes;
    }

    /// <summary>Per-test lines of runners without machine-readable reports: cargo ("test a::b ... ok") and go ("--- PASS: TestX").</summary>
    public static IReadOnlyList<TestOutcome> FromOutput(ValidationEcosystem ecosystem, string? output)
    {
        var outcomes = new List<TestOutcome>();
        if (string.IsNullOrEmpty(output))
        {
            return outcomes;
        }

        if (ecosystem == ValidationEcosystem.Python)
        {
            outcomes.AddRange(PythonTestRunner.PassedOrSkipped(output).Select(t => new TestOutcome(t.Name, t.Skipped ? TestOutcomeKind.Skipped : TestOutcomeKind.Passed)));
            return outcomes;
        }

        foreach (string line in output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            Match cargo = CargoLine().Match(line);
            if (cargo.Success)
            {
                outcomes.Add(new TestOutcome(cargo.Groups["name"].Value, cargo.Groups["result"].Value switch
                {
                    "ok" => TestOutcomeKind.Passed,
                    "ignored" => TestOutcomeKind.Skipped,
                    _ => TestOutcomeKind.Failed
                }));
                continue;
            }

            Match go = GoLine().Match(line);
            if (go.Success)
            {
                outcomes.Add(new TestOutcome(go.Groups["name"].Value, go.Groups["result"].Value switch
                {
                    "PASS" => TestOutcomeKind.Passed,
                    "SKIP" => TestOutcomeKind.Skipped,
                    _ => TestOutcomeKind.Failed
                }));
            }
        }

        return outcomes;
    }

    /// <summary>
    /// Whether a reported test name is the planned test <paramref name="planned"/>: equal after removing namespaces,
    /// classes, parameters and punctuation, or the reported name ends with the planned one at a word boundary
    /// ("Ns.CalcTests.Add_Works(x: 1)", "tests/test_calc.py::test_add", "Calculator > adds two numbers").
    /// </summary>
    public static bool SameTest(string reported, string planned)
    {
        string strippedReported = StripParameters(reported).Trim();
        string strippedPlanned = StripParameters(planned).Trim();
        string r = Normalize(strippedReported);
        string p = Normalize(strippedPlanned);
        if (p.Length == 0 || r.Length == 0)
        {
            return false;
        }

        if (r == p || Normalize(LastSegment(strippedReported)) == p)
        {
            return true;
        }

        // "Suite > adds two numbers" ends with the planned title at a word boundary (never "BadAdd" for "Add").
        if (strippedReported.Length > strippedPlanned.Length && strippedReported.EndsWith(strippedPlanned, StringComparison.OrdinalIgnoreCase))
        {
            char before = strippedReported[strippedReported.Length - strippedPlanned.Length - 1];
            return !char.IsLetterOrDigit(before) && before != '_';
        }

        return false;
    }

    private static string StripParameters(string name)
    {
        int paren = name.IndexOf('(');
        int bracket = name.IndexOf('[');
        int cut = new[] { paren, bracket }.Where(i => i > 0).DefaultIfEmpty(-1).Min();
        return cut > 0 ? name[..cut] : name;
    }

    private static string LastSegment(string name)
    {
        string[] parts = name.Split(['.', ':', '>', '/', '\\', '#'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? name : parts[^1];
    }

    private static string Normalize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"^\s*test\s+(?<name>\S+)\s+\.\.\.\s+(?<result>ok|FAILED|ignored)\s*$")]
    private static partial Regex CargoLine();

    [GeneratedRegex(@"^\s*---\s+(?<result>PASS|FAIL|SKIP):\s+(?<name>\S+)")]
    private static partial Regex GoLine();
}

/// <summary>One failed test or build error, as the runner reported it. Why it failed is for the user or a model to say.</summary>
public sealed record TestRunFailure(string TestName, string? FilePath, string Message);

/// <summary>Collects a run's failures with their repo-relative files. It reads reports and judges nothing.</summary>
public static class TestRunFailures
{
    public static IReadOnlyList<TestRunFailure> Read(ValidationResult result, IReadOnlyList<TestOutcome> outcomes, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(outcomes);
        if (!result.BuildFailed)
        {
            return outcomes.Where(o => o.Kind == TestOutcomeKind.Failed)
                .Select(o => new TestRunFailure(o.Name, Relative(o.FilePath, workspaceRoot) ?? FirstFrameFile(o.Details, workspaceRoot), o.Message ?? string.Empty))
                .ToList();
        }

        return result.Failures.Count == 0
            ? [new TestRunFailure("build", null, result.Reason ?? "The build failed without a parsed error: see the output.")]
            : result.Failures.Select(e => new TestRunFailure(e.Name, Relative(e.FilePath, workspaceRoot), e.Message)).ToList();
    }

    /// <summary>A repo-relative '/'-path for a path the runner reported (absolute in the workspace, or already relative).</summary>
    public static string? Relative(string? path, string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string trimmed = path.Trim();
        try
        {
            if (workspaceRoot is not null && Path.IsPathRooted(trimmed))
            {
                string relative = Path.GetRelativePath(workspaceRoot, trimmed);
                return relative.StartsWith("..", StringComparison.Ordinal) ? null : relative.Replace('\\', '/');
            }
        }
        catch (ArgumentException)
        {
            return null;
        }

        return Path.IsPathRooted(trimmed) ? null : trimmed.Replace('\\', '/');
    }

    private static string? FirstFrameFile(string? details, string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }

        (string? file, _) = TrxResultParser.FirstStackLocation(details);
        if (file is null)
        {
            (file, _) = JUnitResultParser.FindLocation(details);
        }

        return Relative(file, workspaceRoot);
    }
}

/// <summary>The verdict for one criterion.</summary>
public enum CriterionVerdictKind
{
    /// <summary>✔ Covered by tests that ran and passed.</summary>
    CoveredPassing = 0,

    /// <summary>✖ A test for it failed.</summary>
    Failing = 1,

    /// <summary>⚠ It cannot be checked by an automated test (or has no test).</summary>
    NotTestable = 2,

    /// <summary>⚠ Its tests did not give an answer (they did not run, or the build failed).</summary>
    NotVerified = 3
}

/// <summary>One criterion's verdict with its evidence (test names, messages).</summary>
public sealed record TestCriterionVerdict(TestPlanCriterion Criterion, CriterionVerdictKind Kind, string Explanation, IReadOnlyList<string> Evidence)
{
    public string Glyph => Kind switch
    {
        CriterionVerdictKind.CoveredPassing => "✔",
        CriterionVerdictKind.Failing => "✖",
        _ => "⚠"
    };

    public string KindLabel => Kind switch
    {
        CriterionVerdictKind.CoveredPassing => "covered and passing",
        CriterionVerdictKind.Failing => "a test failed",
        CriterionVerdictKind.NotTestable => "not testable",
        _ => "not verified"
    };
}

/// <summary>The whole verdict of one run.</summary>
public sealed record TestVerdict(
    IReadOnlyList<TestCriterionVerdict> Criteria,
    IReadOnlyList<TestRunFailure> Failures,
    IReadOnlyList<TestOutcome> Outcomes,
    string Headline)
{
    public int Passing => Criteria.Count(c => c.Kind == CriterionVerdictKind.CoveredPassing);

    public int Failing => Criteria.Count(c => c.Kind == CriterionVerdictKind.Failing);

    public int NotTestable => Criteria.Count(c => c.Kind == CriterionVerdictKind.NotTestable);

    public int NotVerified => Criteria.Count(c => c.Kind == CriterionVerdictKind.NotVerified);

    public string ToMarkdown()
    {
        var md = new StringBuilder();
        md.AppendLine("## Verdict per acceptance criterion");
        md.AppendLine(Headline);
        md.AppendLine();
        foreach (TestCriterionVerdict verdict in Criteria)
        {
            md.Append("- ").Append(verdict.Glyph).Append(' ').Append(verdict.Criterion.Label).Append(' ').Append(verdict.Criterion.Text.Trim())
                .Append(" — **").Append(verdict.KindLabel).Append("**: ").AppendLine(verdict.Explanation);
            foreach (string evidence in verdict.Evidence.Take(6))
            {
                md.Append("  - ").AppendLine(evidence);
            }
        }

        if (Failures.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Failures");
            foreach (TestRunFailure failure in Failures)
            {
                md.Append("- `").Append(failure.TestName).Append('`').Append(failure.FilePath is null ? string.Empty : $" ({failure.FilePath})").Append(": ").AppendLine(failure.Message.ReplaceLineEndings(" ").Trim());
            }
        }

        return md.ToString();
    }
}

/// <summary>Computes the per-criterion verdict of a run from the plan and the parsed results.</summary>
public static class TestVerdictCalculator
{
    public static TestVerdict Compute(TestPlan plan, ValidationResult result, IReadOnlyList<TestOutcome> outcomes, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(outcomes);

        IReadOnlyList<TestRunFailure> failures = TestRunFailures.Read(result, outcomes, workspaceRoot);

        var verdicts = new List<TestCriterionVerdict>();
        foreach (TestPlanCriterion criterion in plan.Criteria)
        {
            verdicts.Add(Judge(criterion, plan.CasesFor(criterion.Number), result, outcomes, failures));
        }

        string headline = Headline(verdicts, result, outcomes);
        return new TestVerdict(verdicts, failures, outcomes, headline);
    }

    private static TestCriterionVerdict Judge(
        TestPlanCriterion criterion,
        IReadOnlyList<TestPlanCase> cases,
        ValidationResult result,
        IReadOnlyList<TestOutcome> outcomes,
        IReadOnlyList<TestRunFailure> failures)
    {
        if (!criterion.IsTestable)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotTestable, criterion.NotTestableReason ?? "Marked not testable in the plan.", []);
        }

        if (cases.Count == 0)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotTestable, "No test was planned for it.", []);
        }

        if (result.Status is ValidationStatus.CouldNotRun or ValidationStatus.Cancelled or ValidationStatus.TimedOut or ValidationStatus.NotRun)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotVerified,
                "The tests did not run: " + (result.Reason ?? result.Status.ToString()) + ".", []);
        }

        if (result.BuildFailed)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotVerified, "The build failed, so its tests did not run.",
                failures.Take(3).Select(f => $"{f.FilePath ?? f.TestName}: {Short(f.Message)}").ToList());
        }

        var evidence = new List<string>();
        var failing = new List<TestOutcome>();
        var missing = new List<TestPlanCase>();
        var skipped = new List<TestPlanCase>();
        foreach (TestPlanCase testCase in cases)
        {
            List<TestOutcome> matches = outcomes.Where(o => TestOutcomeReader.SameTest(o.Name, testCase.Name)).ToList();
            if (matches.Count == 0)
            {
                missing.Add(testCase);
                continue;
            }

            TestOutcome? failed = matches.FirstOrDefault(m => m.Kind == TestOutcomeKind.Failed);
            if (failed is not null)
            {
                failing.Add(failed);
            }
            else if (matches.All(m => m.Kind == TestOutcomeKind.Skipped))
            {
                skipped.Add(testCase);
            }
            else
            {
                evidence.Add($"✔ {matches[0].Name} passed");
            }
        }

        if (failing.Count > 0)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.Failing,
                cases.Count == 1 ? "Its test failed." : $"{failing.Count} of its {cases.Count} tests failed.",
                [.. failing.Select(f => $"✖ {f.Name}: {Short(f.Message)}"), .. evidence]);
        }

        if (missing.Count > 0 || skipped.Count > 0)
        {
            string why = missing.Count > 0
                ? $"{string.Join(", ", missing.Select(m => m.Name))} did not run (not found in the results)"
                : $"{string.Join(", ", skipped.Select(m => m.Name))} was skipped";
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotVerified, why + ".", evidence);
        }

        return new TestCriterionVerdict(criterion, CriterionVerdictKind.CoveredPassing,
            cases.Count == 1 ? "Its test passed." : $"All {cases.Count} of its tests passed.", evidence);
    }

    private static string Headline(IReadOnlyList<TestCriterionVerdict> verdicts, ValidationResult result, IReadOnlyList<TestOutcome> outcomes)
    {
        int passed = outcomes.Count(o => o.Kind == TestOutcomeKind.Passed);
        int failed = outcomes.Count(o => o.Kind == TestOutcomeKind.Failed);
        string tests = result.BuildFailed ? "build failed" : $"{passed} passed, {failed} failed";
        return string.Create(CultureInfo.InvariantCulture,
            $"✔ {verdicts.Count(v => v.Kind == CriterionVerdictKind.CoveredPassing)} covered and passing · ✖ {verdicts.Count(v => v.Kind == CriterionVerdictKind.Failing)} failing · ⚠ {verdicts.Count(v => v.Kind is CriterionVerdictKind.NotTestable or CriterionVerdictKind.NotVerified)} not testable or not verified ({tests})");
    }

    private static string Short(string? message)
    {
        string text = (message ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        return text.Length <= 160 ? text : text[..160] + "…";
    }
}
