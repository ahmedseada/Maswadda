using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Validation;
using Xunit;

namespace Maswadda.Tests.TestWriting;

public sealed class TestVerdictTests
{
    private const string Root = @"C:\work\repo";

    private static readonly TestFrameworkInfo Framework = new()
    {
        Ecosystem = ValidationEcosystem.DotNet,
        Framework = TestFrameworkKind.XUnit,
        Language = "csharp",
        TestDirectory = "tests/Calc.Tests",
        TestRoots = ["tests/Calc.Tests"]
    };

    private static readonly TestPathPolicy Policy = new(Framework);

    private static TestPlan Plan() => TestPlanText.Parse("""
        C1: Add returns the sum
          - Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs
        C2: Divide by zero throws
          - Divide_ByZero_Throws @ tests/Calc.Tests/CalculatorTests.cs
        C3: Negative numbers work
          - Add_Negatives @ tests/Calc.Tests/CalculatorTests.cs
        C4: The UI is pleasant
          ! not testable: needs a person
        C5: Rounds halves up
        """, ["Add returns the sum", "Divide by zero throws", "Negative numbers work", "The UI is pleasant", "Rounds halves up"]);

    private static ValidationResult Ran(ValidationStatus status = ValidationStatus.Failed) => new() { Status = status, Ecosystem = ValidationEcosystem.DotNet };

    [Fact]
    public void Verdict_PerCriterion_WithEvidence()
    {
        TestOutcome[] outcomes =
        [
            new("Calc.Tests.CalculatorTests.Add_ReturnsSum", TestOutcomeKind.Passed),
            new("Calc.Tests.CalculatorTests.Divide_ByZero_Throws", TestOutcomeKind.Failed,
                "Assert.Throws() Failure: No exception was thrown", "   at Calc.Tests.CalculatorTests.Divide_ByZero_Throws() in C:\\work\\repo\\tests\\Calc.Tests\\CalculatorTests.cs:line 20"),
            new("Calc.Tests.CalculatorTests.Add_Negatives(a: -1)", TestOutcomeKind.Failed,
                "System.NullReferenceException : Object reference not set to an instance of an object.",
                "   at Calc.Tests.CalculatorTests.Add_Negatives(Int32 a) in C:\\work\\repo\\tests\\Calc.Tests\\CalculatorTests.cs:line 31",
                @"C:\work\repo\tests\Calc.Tests\CalculatorTests.cs", 31)
        ];

        TestVerdict verdict = TestVerdictCalculator.Compute(Plan(), Ran(), outcomes, Root);

        Assert.Equal(CriterionVerdictKind.CoveredPassing, verdict.Criteria[0].Kind);
        Assert.Equal("✔", verdict.Criteria[0].Glyph);
        Assert.Contains("Add_ReturnsSum passed", Assert.Single(verdict.Criteria[0].Evidence), StringComparison.Ordinal);
        Assert.Equal(CriterionVerdictKind.Failing, verdict.Criteria[1].Kind);
        Assert.Equal("✖", verdict.Criteria[1].Glyph);
        Assert.Contains("No exception was thrown", verdict.Criteria[1].Evidence[0], StringComparison.Ordinal);
        Assert.Equal(CriterionVerdictKind.Failing, verdict.Criteria[2].Kind);
        Assert.Equal(CriterionVerdictKind.NotTestable, verdict.Criteria[3].Kind);
        Assert.Equal(CriterionVerdictKind.NotTestable, verdict.Criteria[4].Kind);   // no test planned
        Assert.Equal(1, verdict.Passing);
        Assert.Equal(2, verdict.Failing);
        Assert.Equal(2, verdict.Failures.Count);
        Assert.All(verdict.Failures, f => Assert.Equal("tests/Calc.Tests/CalculatorTests.cs", f.FilePath));
        Assert.Contains("✔ 1 covered and passing · ✖ 2 failing", verdict.Headline, StringComparison.Ordinal);
        Assert.Contains("## Verdict per acceptance criterion", verdict.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingAndSkippedTests_AreNotVerified()
    {
        TestOutcome[] outcomes = [new("Add_ReturnsSum", TestOutcomeKind.Skipped)];

        TestVerdict verdict = TestVerdictCalculator.Compute(Plan(), Ran(ValidationStatus.Passed), outcomes, Root);

        Assert.Equal(CriterionVerdictKind.NotVerified, verdict.Criteria[0].Kind);
        Assert.Contains("skipped", verdict.Criteria[0].Explanation, StringComparison.Ordinal);
        Assert.Contains("did not run", verdict.Criteria[1].Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildErrors_LeaveCriteriaNotVerified_AndNameTheFile()
    {
        ValidationResult testBuild = Ran() with { BuildFailed = true, Failures = [new TestFailure("CS0103", "The name 'Calculatr' does not exist", @"C:\work\repo\tests\Calc.Tests\CalculatorTests.cs", 5)] };
        ValidationResult productBuild = Ran() with { BuildFailed = true, Failures = [new TestFailure("CS1002", "; expected", @"C:\work\repo\src\Calc\Calculator.cs", 9)] };

        TestVerdict first = TestVerdictCalculator.Compute(Plan(), testBuild, [], Root);
        TestVerdict second = TestVerdictCalculator.Compute(Plan(), productBuild, [], Root);

        Assert.Equal("tests/Calc.Tests/CalculatorTests.cs", Assert.Single(first.Failures).FilePath);
        Assert.Equal(CriterionVerdictKind.NotVerified, first.Criteria[0].Kind);
        Assert.Contains("build failed", first.Criteria[0].Explanation, StringComparison.Ordinal);
        Assert.Equal("src/Calc/Calculator.cs", Assert.Single(second.Failures).FilePath);
        Assert.Contains("; expected", Assert.Single(second.Criteria[0].Evidence), StringComparison.Ordinal);
    }

    [Fact]
    public void CouldNotRun_LeavesEveryTestableCriterionNotVerified()
    {
        ValidationResult result = ValidationResult.CouldNotRun("repo", "dotnet is not installed", DateTimeOffset.Now);

        TestVerdict verdict = TestVerdictCalculator.Compute(Plan(), result, [], Root);

        Assert.All(verdict.Criteria.Take(3), c => Assert.Equal(CriterionVerdictKind.NotVerified, c.Kind));
        Assert.Contains("dotnet is not installed", verdict.Criteria[0].Explanation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Calc.Tests.CalculatorTests.Add_ReturnsSum", "Add_ReturnsSum", true)]
    [InlineData("Calc.Tests.CalculatorTests.Add_ReturnsSum(a: 1, b: 2)", "Add_ReturnsSum", true)]
    [InlineData("tests.test_ops.test_add_returns_sum", "test_add_returns_sum", true)]
    [InlineData("tests/test_ops.py::test_add[1-2]", "test_add", true)]
    [InlineData("Calculator > adds two numbers", "adds two numbers", true)]
    [InlineData("Calc.Tests.CalculatorTests.Add_ReturnsSumTwice", "Add_ReturnsSum", false)]
    [InlineData("Other.Divide", "Add", false)]
    public void SameTest_MatchesReportedNamesToPlannedOnes(string reported, string planned, bool same) =>
        Assert.Equal(same, TestOutcomeReader.SameTest(reported, planned));

    [Fact]
    public void Reader_ReadsPassingNamesFromTrxAndJUnit_AndCargoGoOutput()
    {
        const string trx = """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
              <UnitTestResult testName="Calc.Tests.CalculatorTests.Add_ReturnsSum" outcome="Passed" />
              <UnitTestResult testName="Calc.Tests.CalculatorTests.Divide_ByZero_Throws" outcome="Failed"><Output><ErrorInfo><Message>Assert.Throws() Failure</Message><StackTrace>at X in C:\work\repo\tests\Calc.Tests\CalculatorTests.cs:line 20</StackTrace></ErrorInfo></Output></UnitTestResult>
              <UnitTestResult testName="Calc.Tests.CalculatorTests.Later" outcome="NotExecuted" />
            </Results></TestRun>
            """;
        const string junit = """
            <testsuites><testsuite name="pytest"><testcase classname="tests.test_ops" name="test_add" /><testcase classname="tests.test_ops" name="test_div"><failure message="ZeroDivisionError">trace</failure></testcase><testcase classname="tests.test_ops" name="test_skip"><skipped/></testcase></testsuite></testsuites>
            """;

        IReadOnlyList<TestOutcome> fromTrx = TestOutcomeReader.ParseTrx(trx);
        IReadOnlyList<TestOutcome> fromJUnit = TestOutcomeReader.ParseJUnit(junit);
        IReadOnlyList<TestOutcome> cargo = TestOutcomeReader.FromOutput(ValidationEcosystem.Rust, "test add_works ... ok\ntest div_fails ... FAILED\n");
        IReadOnlyList<TestOutcome> go = TestOutcomeReader.FromOutput(ValidationEcosystem.Go, "=== RUN   TestAdd\n--- PASS: TestAdd (0.00s)\n--- FAIL: TestDiv (0.00s)\n");

        Assert.Equal([TestOutcomeKind.Passed, TestOutcomeKind.Failed, TestOutcomeKind.Skipped], fromTrx.Select(o => o.Kind));
        Assert.Equal(@"C:\work\repo\tests\Calc.Tests\CalculatorTests.cs", fromTrx[1].FilePath);
        Assert.Equal("tests.test_ops.test_add", fromJUnit[0].Name);
        Assert.Equal([TestOutcomeKind.Passed, TestOutcomeKind.Failed, TestOutcomeKind.Skipped], fromJUnit.Select(o => o.Kind));
        Assert.Equal([TestOutcomeKind.Passed, TestOutcomeKind.Failed], cargo.Select(o => o.Kind));
        Assert.Equal(["TestAdd", "TestDiv"], go.Select(o => o.Name));
    }
}

public sealed class ModelPlacementTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void Placement_TranslatesIdraksPlan_WithoutEstimatingAnything()
    {
        ModelPlacement whole = ModelPlacement.From("RTX 5050 Laptop GPU", 5 * Gb, 7 * Gb, null, "int4 (auto): 4.4 GB of weights");
        Assert.Equal(ModelPlacementKind.Gpu, whole.Kind);
        Assert.Equal("int4 (auto): 4.4 GB of weights", whole.Summary);

        ModelPlacement split = ModelPlacement.From("RTX 5050 Laptop GPU", 9 * Gb, 7 * Gb, (28, 12, true), "split: 12 of 28 layers on cuda:0");
        Assert.Equal(ModelPlacementKind.GpuCpuSplit, split.Kind);
        Assert.Equal(12, split.DeviceLayers);
        Assert.Equal(28, split.TotalLayers);

        Assert.Equal(ModelPlacementKind.Cpu, ModelPlacement.From("CPU", 2 * Gb, 12 * Gb, null, "bfloat16 (auto)").Kind);
    }

    [Fact]
    public void TierGuidance_DefaultsToLarge_WithHonestWarningsBelowIt()
    {
        Assert.Equal(AiModelTier.Large, TestWriterTiers.Default);
        Assert.Null(TestWriterTiers.QualityWarning(AiModelTier.Large));
        Assert.Contains("Quality warning", TestWriterTiers.QualityWarning(AiModelTier.Standard), StringComparison.Ordinal);
        Assert.Contains("Quality warning", TestWriterTiers.QualityWarning(AiModelTier.Tiny), StringComparison.Ordinal);
        var readiness = new AiModelReadiness(AiModelTier.Large, true, "Qwen2.5-Coder-7B-Instruct-GGUF", 4_680_000_000, 400_000_000, 12_000_000_000, 4096, "RTX", "ok", null)
        {
            Placement = ModelPlacement.From("RTX 5050", 5 * Gb, 7 * Gb, null, "All 28 layers on the GPU: int4 (auto)")
        };

        string text = TestWriterTiers.Describe(AiModelTier.Large, readiness);

        Assert.Contains("All 28 layers on the GPU", text, StringComparison.Ordinal);
        Assert.Contains("1–2 minutes", text, StringComparison.Ordinal);
        Assert.Contains("Quality warning", TestWriterTiers.Describe(AiModelTier.Tiny, null), StringComparison.Ordinal);
    }
}
