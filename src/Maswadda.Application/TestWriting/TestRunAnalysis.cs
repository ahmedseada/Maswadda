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

/// <summary>Why a test failed, as far as the evidence shows.</summary>
public enum FailureCause
{
    /// <summary>The test itself is wrong: it does not compile, cannot import or set up, or crashes in its own code.</summary>
    TestBug = 0,

    /// <summary>The code under test does not do what the criterion asks (an assertion failed, or the code threw).</summary>
    CodeDefect = 1,

    /// <summary>The product code does not build, so nothing could be checked.</summary>
    ProductBuild = 2,

    /// <summary>The evidence does not say.</summary>
    Unclear = 3
}

/// <summary>One failure and what the evidence says about it.</summary>
public sealed record FailureDiagnosis(string TestName, FailureCause Cause, string Explanation, string? FilePath, string Message);

/// <summary>
/// Tells test bugs from code that does not meet the task, using where the failure happened (test file or product file,
/// via the product-code guard) and what kind of failure it is. Heuristic and explained: every diagnosis says why.
/// </summary>
public static partial class FailureClassifier
{
    public static FailureDiagnosis Classify(TestOutcome failure, TestPathPolicy policy, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(policy);
        string message = failure.Message ?? string.Empty;
        string text = message + "\n" + (failure.Details ?? string.Empty);
        string? file = Relative(failure.FilePath, workspaceRoot) ?? FirstFrameFile(failure.Details, workspaceRoot);
        bool inTest = file is not null && policy.IsTestPath(file);
        bool inProduct = file is not null && !inTest;

        if (SetupError().IsMatch(text))
        {
            return new FailureDiagnosis(failure.Name, FailureCause.TestBug,
                "The test could not load or set up (missing import, module, fixture or symbol): the test needs fixing.", file, message);
        }

        if (AssertionFailure().IsMatch(text))
        {
            return new FailureDiagnosis(failure.Name, FailureCause.CodeDefect,
                "An assertion failed: the code returned something other than the test expects. Unless the expected value is wrong, the code does not meet this criterion.", file, message);
        }

        if (inProduct)
        {
            return new FailureDiagnosis(failure.Name, FailureCause.CodeDefect,
                $"The code under test threw an error in {file}: it does not handle this case.", file, message);
        }

        if (inTest && CrashInTest().IsMatch(text))
        {
            return new FailureDiagnosis(failure.Name, FailureCause.TestBug,
                $"The test crashed in its own code ({file}) before checking anything: the test needs fixing.", file, message);
        }

        if (Timeout().IsMatch(text))
        {
            return new FailureDiagnosis(failure.Name, FailureCause.Unclear, "The test timed out: the code may hang, or the test waits for something that never happens.", file, message);
        }

        return new FailureDiagnosis(failure.Name, FailureCause.Unclear,
            "The failure does not say clearly whether the test or the code is wrong: read the message.", file, message);
    }

    /// <summary>Build errors: in test files they are test bugs, in product files the product does not build.</summary>
    public static IReadOnlyList<FailureDiagnosis> ClassifyBuild(ValidationResult result, TestPathPolicy policy, string? workspaceRoot)
    {
        var diagnoses = new List<FailureDiagnosis>();
        foreach (TestFailure error in result.Failures)
        {
            string? file = Relative(error.FilePath, workspaceRoot);
            FailureCause cause = file is null ? FailureCause.Unclear : policy.IsTestPath(file) ? FailureCause.TestBug : FailureCause.ProductBuild;
            string why = cause switch
            {
                FailureCause.TestBug => $"The tests do not compile ({file}): the test needs fixing.",
                FailureCause.ProductBuild => $"The product code does not build ({file}): nothing can be verified until it does.",
                _ => "The build failed; the error names no file."
            };
            diagnoses.Add(new FailureDiagnosis(error.Name, cause, why, file, error.Message));
        }

        if (diagnoses.Count == 0)
        {
            diagnoses.Add(new FailureDiagnosis("build", FailureCause.Unclear, "The build failed without a parsed error: see the output.", null, result.Reason ?? string.Empty));
        }

        return diagnoses;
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

    [GeneratedRegex(@"ModuleNotFoundError|ImportError|Cannot find module|is not defined|NameError|fixture '[^']+' not found|SyntaxError|error CS\d+|unresolved import|cannot find (?:function|type|value)|undefined: |No test (?:is )?(?:found|available)|could not load file or assembly", RegexOptions.IgnoreCase)]
    private static partial Regex SetupError();

    [GeneratedRegex(@"Assert\.\w+\(\) Failure|Assert\.\w+ failed|AssertionError|AssertionFailedError|assert .+==|Expected[:\s].+(?:\r?\n|\s)(?:\s*)(?:Actual|But was|Received|got)[:\s]|expect\(.+\)\.(?:to|not)|toBe|toEqual|assertion `left == right` failed|assertion failed|Expected:|but was:|Received:", RegexOptions.IgnoreCase)]
    private static partial Regex AssertionFailure();

    [GeneratedRegex(@"NullReferenceException|TypeError|AttributeError|KeyError|IndexError|ArgumentNullException|InvalidCastException|undefined is not|Cannot read propert|panicked at", RegexOptions.IgnoreCase)]
    private static partial Regex CrashInTest();

    [GeneratedRegex(@"timed? ?out|Timeout", RegexOptions.IgnoreCase)]
    private static partial Regex Timeout();
}

/// <summary>The verdict for one criterion.</summary>
public enum CriterionVerdictKind
{
    /// <summary>✔ Covered by tests that ran and passed.</summary>
    CoveredPassing = 0,

    /// <summary>✖ A test for it failed because the code does not meet it.</summary>
    Failing = 1,

    /// <summary>⚠ It cannot be checked by an automated test (or has no test).</summary>
    NotTestable = 2,

    /// <summary>⚠ Its tests did not give an answer (test bug, did not run, the product does not build).</summary>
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
        CriterionVerdictKind.Failing => "failing: the code doesn't meet it",
        CriterionVerdictKind.NotTestable => "not testable",
        _ => "not verified"
    };
}

/// <summary>The whole verdict of one run.</summary>
public sealed record TestVerdict(
    IReadOnlyList<TestCriterionVerdict> Criteria,
    IReadOnlyList<FailureDiagnosis> Diagnoses,
    IReadOnlyList<TestOutcome> Outcomes,
    string Headline)
{
    public int Passing => Criteria.Count(c => c.Kind == CriterionVerdictKind.CoveredPassing);

    public int Failing => Criteria.Count(c => c.Kind == CriterionVerdictKind.Failing);

    public int NotTestable => Criteria.Count(c => c.Kind == CriterionVerdictKind.NotTestable);

    public int NotVerified => Criteria.Count(c => c.Kind == CriterionVerdictKind.NotVerified);

    /// <summary>Failures the user can ask the test writer to fix (test bugs and unclear ones).</summary>
    public IReadOnlyList<FailureDiagnosis> FixableByTests => Diagnoses.Where(d => d.Cause is FailureCause.TestBug or FailureCause.Unclear).ToList();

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

        if (Diagnoses.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Failures: test bug or code problem");
            foreach (FailureDiagnosis diagnosis in Diagnoses)
            {
                md.Append("- `").Append(diagnosis.TestName).Append("`: ").Append(CauseLabel(diagnosis.Cause)).Append(". ").AppendLine(diagnosis.Explanation);
            }
        }

        return md.ToString();
    }

    public static string CauseLabel(FailureCause cause) => cause switch
    {
        FailureCause.TestBug => "test bug",
        FailureCause.CodeDefect => "the code doesn't meet the task",
        FailureCause.ProductBuild => "the product doesn't build",
        _ => "unclear"
    };
}

/// <summary>Computes the per-criterion verdict of a run from the plan and the parsed results.</summary>
public static class TestVerdictCalculator
{
    public static TestVerdict Compute(TestPlan plan, ValidationResult result, IReadOnlyList<TestOutcome> outcomes, TestPathPolicy policy, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(policy);

        IReadOnlyList<FailureDiagnosis> diagnoses = result.BuildFailed
            ? FailureClassifier.ClassifyBuild(result, policy, workspaceRoot)
            : outcomes.Where(o => o.Kind == TestOutcomeKind.Failed).Select(o => FailureClassifier.Classify(o, policy, workspaceRoot)).ToList();

        var verdicts = new List<TestCriterionVerdict>();
        foreach (TestPlanCriterion criterion in plan.Criteria)
        {
            verdicts.Add(Judge(criterion, plan.CasesFor(criterion.Number), result, outcomes, diagnoses));
        }

        string headline = Headline(verdicts, result, outcomes);
        return new TestVerdict(verdicts, diagnoses, outcomes, headline);
    }

    private static TestCriterionVerdict Judge(
        TestPlanCriterion criterion,
        IReadOnlyList<TestPlanCase> cases,
        ValidationResult result,
        IReadOnlyList<TestOutcome> outcomes,
        IReadOnlyList<FailureDiagnosis> diagnoses)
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
            FailureDiagnosis? product = diagnoses.FirstOrDefault(d => d.Cause == FailureCause.ProductBuild);
            HashSet<string> ownFiles = cases.Select(c => c.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<FailureDiagnosis> own = diagnoses.Where(d => d.FilePath is not null && ownFiles.Contains(d.FilePath)).ToList();
            IEnumerable<FailureDiagnosis> shown = product is not null
                ? diagnoses.Where(d => d.Cause == FailureCause.ProductBuild)
                : own.Count > 0 ? own : diagnoses;
            string why = product is not null
                ? "The product code does not build, so it could not be tested."
                : own.Count > 0
                    ? "Its tests do not compile yet (test bug): fix the tests and run again."
                    : "The tests do not compile yet (a test bug in another test file stops the build): fix the tests and run again.";
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotVerified, why,
                shown.Take(3).Select(d => $"{d.FilePath ?? d.TestName}: {Short(d.Message)}").ToList());
        }

        var evidence = new List<string>();
        var failing = new List<(TestPlanCase Case, TestOutcome Outcome, FailureDiagnosis? Diagnosis)>();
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
                failing.Add((testCase, failed, diagnoses.FirstOrDefault(d => d.TestName == failed.Name)));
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

        if (failing.Any(f => f.Diagnosis?.Cause == FailureCause.CodeDefect))
        {
            var defects = failing.Where(f => f.Diagnosis?.Cause == FailureCause.CodeDefect).ToList();
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.Failing,
                defects[0].Diagnosis!.Explanation,
                [.. defects.Select(f => $"✖ {f.Outcome.Name}: {Short(f.Outcome.Message)}"), .. evidence]);
        }

        if (failing.Count > 0)
        {
            return new TestCriterionVerdict(criterion, CriterionVerdictKind.NotVerified,
                "Its test failed for a test reason (" + string.Join("; ", failing.Select(f => FailureCauseText(f.Diagnosis))) + "): fix the tests and run again.",
                [.. failing.Select(f => $"⚠ {f.Outcome.Name}: {Short(f.Outcome.Message)}"), .. evidence]);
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

    private static string FailureCauseText(FailureDiagnosis? diagnosis) => diagnosis is null ? "unclear" : TestVerdict.CauseLabel(diagnosis.Cause);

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
