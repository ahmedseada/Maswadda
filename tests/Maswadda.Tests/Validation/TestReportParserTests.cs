using Maswadda.Application.Validation;
using Xunit;

namespace Maswadda.Tests.Validation;

[Trait("Category", "Validation")]
public sealed class TestReportParserTests
{
    private const string TrxFixture = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun id="1" name="run" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Times creation="2026-12-23T10:00:00.0000000+02:00" start="2026-12-23T10:00:00.0000000+02:00" finish="2026-12-23T10:00:02.5000000+02:00" />
          <Results>
            <UnitTestResult testId="a" testName="Calc.Tests.AddTests.Adds" outcome="Passed" duration="00:00:00.01" />
            <UnitTestResult testId="b" testName="Calc.Tests.AddTests.Subtracts" outcome="Failed" duration="00:00:00.02">
              <Output>
                <ErrorInfo>
                  <Message>Assert.Equal() Failure: Values differ
        Expected: 1
        Actual:   2</Message>
                  <StackTrace>   at Calc.Tests.AddTests.Subtracts() in C:\sandbox\w\tests\Calc.Tests\AddTests.cs:line 21
           at System.RuntimeMethodHandle.InvokeMethod(Object target)</StackTrace>
                </ErrorInfo>
              </Output>
            </UnitTestResult>
            <UnitTestResult testId="c" testName="Calc.Tests.AddTests.Later" outcome="NotExecuted" duration="00:00:00" />
          </Results>
          <ResultSummary outcome="Failed">
            <Counters total="3" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" inconclusive="0" notExecuted="1" />
          </ResultSummary>
        </TestRun>
        """;

    [Fact]
    public void Trx_TotalsFailuresLocationsAndDuration()
    {
        TestReport report = TrxResultParser.Parse(TrxFixture);

        Assert.Equal(new TestTotals(3, 1, 1, 1), report.Totals);
        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal("Calc.Tests.AddTests.Subtracts", failure.Name);
        Assert.StartsWith("Assert.Equal() Failure", failure.Message);
        Assert.Equal(@"C:\sandbox\w\tests\Calc.Tests\AddTests.cs", failure.FilePath);
        Assert.Equal(21, failure.Line);
        Assert.Equal(TimeSpan.FromSeconds(2.5), report.Duration);
    }

    [Fact]
    public void Trx_RejectsDtd()
    {
        const string evil = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><TestRun>&e;</TestRun>";
        Assert.ThrowsAny<System.Xml.XmlException>(() => TrxResultParser.Parse(evil));
    }

    [Fact]
    public void JUnit_PytestXunit1_UsesTracebackLine()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <testsuites><testsuite name="pytest" errors="0" failures="1" skipped="1" tests="3" time="0.12">
              <testcase classname="tests.test_calc" name="test_add" file="tests/test_calc.py" line="3" time="0.001" />
              <testcase classname="tests.test_calc" name="test_sub" file="tests/test_calc.py" line="6" time="0.002">
                <failure message="assert 2 == 1">def test_sub():
            &gt;       assert 1 + 1 == 1
            E       assert 2 == 1

            tests/test_calc.py:8: AssertionError</failure>
              </testcase>
              <testcase classname="tests.test_calc" name="test_skip" file="tests/test_calc.py" line="10" time="0"><skipped message="later" /></testcase>
            </testsuite></testsuites>
            """;

        TestReport report = JUnitResultParser.Parse(xml);

        Assert.Equal(new TestTotals(3, 1, 1, 1), report.Totals);
        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal("tests.test_calc.test_sub", failure.Name);
        Assert.Equal("assert 2 == 1", failure.Message);
        Assert.Equal("tests/test_calc.py", failure.FilePath);
        Assert.Equal(8, failure.Line);
        Assert.Equal(TimeSpan.FromSeconds(0.12), report.Duration);
    }

    [Fact]
    public void JUnit_JestStyle_FindsLocationOutsideNodeModules()
    {
        const string xml = """
            <testsuites name="jest tests" tests="2" failures="1" time="1.5">
              <testsuite name="sum.test.js" tests="2" failures="1">
                <testcase classname="sum adds" name="sum adds 1 + 2" time="0.003">
                  <failure>Error: expect(received).toBe(expected)
            Expected: 4
            Received: 3
                at Object.toBe (C:\proj\node_modules\expect\build\index.js:10:5)
                at Object.&lt;anonymous&gt; (C:\proj\src\sum.test.js:5:23)</failure>
                </testcase>
                <testcase classname="sum other" name="other" time="0.001" />
              </testsuite>
            </testsuites>
            """;

        TestReport report = JUnitResultParser.Parse(xml);

        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal(@"C:\proj\src\sum.test.js", failure.FilePath);
        Assert.Equal(5, failure.Line);
        Assert.Equal("Error: expect(received).toBe(expected)", failure.Message);
        Assert.Equal(2, report.Totals.Total);
    }

    [Fact]
    public void JUnit_SingleTestsuiteRootAndErrorElement()
    {
        const string xml = "<testsuite tests=\"1\"><testcase name=\"crash\" classname=\"m\"><error message=\"boom\">trace</error></testcase></testsuite>";
        TestReport report = JUnitResultParser.Parse(xml);
        Assert.Equal(1, report.Totals.Failed);
        Assert.Equal("boom", report.Failures[0].Message);
    }

    [Fact]
    public void Output_MsBuildErrors_AreDeduplicated()
    {
        const string output = """
              Determining projects to restore...
            C:\sandbox\w\src\Calc.cs(12,17): error CS1002: ; expected [C:\sandbox\w\src\Calc.csproj]
            C:\sandbox\w\src\Calc.cs(20,5): error CS0103: The name 'foo' does not exist in the current context [C:\sandbox\w\src\Calc.csproj]

            Build FAILED.

            C:\sandbox\w\src\Calc.cs(12,17): error CS1002: ; expected [C:\sandbox\w\src\Calc.csproj]
                0 Warning(s)
                2 Error(s)
            """;

        IReadOnlyList<TestFailure> errors = OutputDiagnosticsParser.ParseBuildErrors(output);

        Assert.Equal(2, errors.Count);
        Assert.Equal("CS1002", errors[0].Name);
        Assert.Equal("; expected", errors[0].Message);
        Assert.Equal(@"C:\sandbox\w\src\Calc.cs", errors[0].FilePath);
        Assert.Equal(12, errors[0].Line);
    }

    [Fact]
    public void Output_RustAndGoAndPythonCompileErrors()
    {
        IReadOnlyList<TestFailure> rust = OutputDiagnosticsParser.ParseBuildErrors("error[E0308]: mismatched types\n --> src/lib.rs:3:5\n  |\n");
        IReadOnlyList<TestFailure> go = OutputDiagnosticsParser.ParseBuildErrors("# snippet\n./snippet.go:4:2: undefined: foo\n");
        IReadOnlyList<TestFailure> python = OutputDiagnosticsParser.ParseBuildErrors("*** Error compiling './x.py'...\n  File \"./x.py\", line 2\n    def f(:\n          ^\nSyntaxError: invalid syntax\n");

        Assert.Equal("E0308", rust[0].Name);
        Assert.Equal("src/lib.rs", rust[0].FilePath);
        Assert.Equal(3, rust[0].Line);
        Assert.Equal("./snippet.go", go[0].FilePath);
        Assert.Equal(4, go[0].Line);
        Assert.Equal("undefined: foo", go[0].Message);
        Assert.Equal("SyntaxError", python[0].Name);
        Assert.Equal("./x.py", python[0].FilePath);
        Assert.Equal(2, python[0].Line);
    }

    [Fact]
    public void Output_CargoTestFailures()
    {
        const string output = """
            running 2 tests
            test tests::adds ... ok
            test tests::subtracts ... FAILED

            failures:

            ---- tests::subtracts stdout ----
            thread 'tests::subtracts' panicked at src/lib.rs:14:9:
            assertion `left == right` failed
              left: 2
             right: 1

            failures:
                tests::subtracts

            test result: FAILED. 1 passed; 1 failed; 0 ignored; 0 measured; 0 filtered out; finished in 0.00s
            """;

        TestReport report = OutputDiagnosticsParser.ParseTestOutput(ValidationEcosystem.Rust, output.Replace("\r\n", "\n"));

        Assert.Equal(new TestTotals(2, 1, 1, 0), report.Totals);
        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal("tests::subtracts", failure.Name);
        Assert.Equal("src/lib.rs", failure.FilePath);
        Assert.Equal(14, failure.Line);
        Assert.Equal("assertion `left == right` failed", failure.Message);
    }

    [Fact]
    public void Output_GoTestFailures()
    {
        const string output = """
            === RUN   TestAdd
            --- PASS: TestAdd (0.00s)
            === RUN   TestSub
                calc_test.go:12: expected 1, got 2
            --- FAIL: TestSub (0.00s)
            FAIL
            FAIL	example.com/calc	0.01s
            """;

        TestReport report = OutputDiagnosticsParser.ParseTestOutput(ValidationEcosystem.Go, output);

        Assert.Equal(new TestTotals(2, 1, 1, 0), report.Totals);
        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal("TestSub", failure.Name);
        Assert.Equal("calc_test.go", failure.FilePath);
        Assert.Equal(12, failure.Line);
        Assert.Equal("expected 1, got 2", failure.Message);
    }

    [Theory]
    [InlineData("Tests:       1 failed, 2 passed, 3 total", 2, 1, 0)]
    [InlineData("==== 1 failed, 4 passed, 2 skipped in 0.31s ====", 4, 1, 2)]
    [InlineData(" Tests  2 failed | 5 passed (7)", 5, 2, 0)]
    [InlineData("  3 passing (12ms)\n  1 failing", 3, 1, 0)]
    public void Output_SummaryLines(string output, int passed, int failed, int skipped)
    {
        TestReport report = OutputDiagnosticsParser.ParseTestOutput(ValidationEcosystem.Node, output);
        Assert.Equal((passed, failed, skipped), (report.Totals.Passed, report.Totals.Failed, report.Totals.Skipped));
    }
}
