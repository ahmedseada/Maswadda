using System.Text;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Validation;
using Xunit;

namespace Maswadda.Tests.TestWriting;

/// <summary>A throwaway folder for read-only scans.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MaswaddaTW_" + Guid.NewGuid().ToString("N")[..8])).FullName;
    }

    public string Root { get; }

    public TempFolder Write(string relative, string content)
    {
        string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return this;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

public sealed class TestFrameworkDetectorTests
{
    [Theory]
    [InlineData("xunit", TestFrameworkKind.XUnit, "xUnit")]
    [InlineData("NUnit", TestFrameworkKind.NUnit, "NUnit")]
    [InlineData("MSTest.TestFramework", TestFrameworkKind.MSTest, "MSTest")]
    public void DotNet_ReadsTheTestProjectsFramework_AndItsFolder(string package, TestFrameworkKind kind, string display)
    {
        using var folder = new TempFolder()
            .Write("src/Calc/Calc.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>")
            .Write("src/Calc/Calculator.cs", "public class Calculator { public int Add(int a, int b) => a + b; }")
            .Write("tests/Calc.Tests/Calc.Tests.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" /><PackageReference Include=\"{package}\" /></ItemGroup><ItemGroup><ProjectReference Include=\"..\\..\\src\\Calc\\Calc.csproj\" /></ItemGroup></Project>")
            .Write("tests/Calc.Tests/ExistingTests.cs", "public class ExistingTests { }");

        TestFrameworkInfo info = TestFrameworkDetector.Detect(folder.Root);

        Assert.Equal(ValidationEcosystem.DotNet, info.Ecosystem);
        Assert.Equal(kind, info.Framework);
        Assert.Equal(display, info.DisplayName);
        Assert.Equal("tests/Calc.Tests", info.TestDirectory);
        Assert.Equal("tests/Calc.Tests/ExistingTests.cs", info.ExampleTestFile);
        Assert.Equal("src/Calc/Calc.csproj", info.ProductProjectPath);
        Assert.Null(info.NewTestProjectPath);
        Assert.Equal("tests/Calc.Tests/CalculatorTests.cs", info.SuggestFilePath("Calculator"));
    }

    [Fact]
    public void DotNet_WithoutATestProject_PlansANewXunitProject()
    {
        using var folder = new TempFolder()
            .Write("Calc.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>")
            .Write("Calculator.cs", "public class Calculator { }");

        TestFrameworkInfo info = TestFrameworkDetector.Detect(folder.Root);

        Assert.Equal(TestFrameworkKind.XUnit, info.Framework);
        Assert.Equal("tests/Calc.Tests/Calc.Tests.csproj", info.NewTestProjectPath);
        Assert.Equal("Calc.csproj", info.ProductProjectPath);
        string csproj = TestWriterPrompts.DotNetTestProject(info);
        Assert.Contains("<PackageReference Include=\"xunit\"", csproj, StringComparison.Ordinal);
        Assert.Contains(@"..\..\Calc.csproj", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void Python_PytestFromConfig_UnittestFromImports()
    {
        using var pytest = new TempFolder()
            .Write("pyproject.toml", "[tool.pytest.ini_options]\naddopts = \"-q\"\n")
            .Write("calc/__init__.py", "")
            .Write("calc/ops.py", "def add(a, b):\n    return a + b\n")
            .Write("tests/test_ops.py", "from calc.ops import add\n");
        using var unittest = new TempFolder()
            .Write("setup.py", "from setuptools import setup\n")
            .Write("calc.py", "def add(a, b): return a + b\n")
            .Write("test_calc.py", "import unittest\nclass T(unittest.TestCase): pass\n");

        TestFrameworkInfo first = TestFrameworkDetector.Detect(pytest.Root);
        TestFrameworkInfo second = TestFrameworkDetector.Detect(unittest.Root);

        Assert.Equal(TestFrameworkKind.Pytest, first.Framework);
        Assert.Equal("tests", first.TestDirectory);
        Assert.Equal("calc", first.PackageName);
        Assert.Equal("tests/test_ops.py", first.SuggestFilePath("Ops"));
        Assert.Equal(TestFrameworkKind.Unittest, second.Framework);
        Assert.Equal("python", second.Language);
    }

    [Theory]
    [InlineData("{\"devDependencies\":{\"vitest\":\"^1.0.0\"}}", TestFrameworkKind.Vitest)]
    [InlineData("{\"devDependencies\":{\"jest\":\"^29\"},\"scripts\":{\"test\":\"jest\"}}", TestFrameworkKind.Jest)]
    [InlineData("{\"devDependencies\":{\"mocha\":\"^10\"}}", TestFrameworkKind.Mocha)]
    [InlineData("{\"scripts\":{\"test\":\"node --test\"}}", TestFrameworkKind.NodeTest)]
    public void Node_ReadsTheRunnerFromPackageJson(string packageJson, TestFrameworkKind kind)
    {
        using var folder = new TempFolder()
            .Write("package.json", packageJson)
            .Write("tsconfig.json", "{}")
            .Write("src/sum.ts", "export const sum = (a: number, b: number) => a + b;");

        TestFrameworkInfo info = TestFrameworkDetector.Detect(folder.Root);

        Assert.Equal(ValidationEcosystem.Node, info.Ecosystem);
        Assert.Equal(kind, info.Framework);
        Assert.Equal("typescript", info.Language);
        Assert.EndsWith(".test.ts", info.SuggestFilePath("sum"), StringComparison.Ordinal);
    }

    [Fact]
    public void Node_FollowsExistingSpecFiles()
    {
        using var folder = new TempFolder()
            .Write("package.json", "{\"devDependencies\":{\"jest\":\"^29\"}}")
            .Write("src/sum.js", "module.exports = (a, b) => a + b;")
            .Write("src/__tests__/old.spec.js", "test('x', () => {});");

        TestFrameworkInfo info = TestFrameworkDetector.Detect(folder.Root);

        Assert.Equal("src/__tests__", info.TestDirectory);
        Assert.Equal("src/__tests__/sum.spec.js", info.SuggestFilePath("sum"));
    }

    [Fact]
    public void RustAndGo_AreDetected()
    {
        using var rust = new TempFolder().Write("Cargo.toml", "[package]\nname = \"my-calc\"\n").Write("src/lib.rs", "pub fn add(a: i32, b: i32) -> i32 { a + b }");
        using var go = new TempFolder().Write("go.mod", "module example.com/calc\n\ngo 1.22\n").Write("calc/calc.go", "package calc\nfunc Add(a, b int) int { return a + b }");

        TestFrameworkInfo r = TestFrameworkDetector.Detect(rust.Root);
        TestFrameworkInfo g = TestFrameworkDetector.Detect(go.Root);

        Assert.Equal(TestFrameworkKind.CargoTest, r.Framework);
        Assert.Equal("tests", r.TestDirectory);
        Assert.Equal("my_calc", r.PackageName);
        Assert.Equal(TestFrameworkKind.GoTest, g.Framework);
        Assert.Equal("calc", g.TestDirectory);
        Assert.Equal("example.com/calc", g.PackageName);
        Assert.Equal("calc/add_test.go", g.SuggestFilePath("add"));
    }

    [Fact]
    public void UnknownFolder_SaysSo()
    {
        using var folder = new TempFolder().Write("notes.txt", "hello");

        TestFrameworkInfo info = TestFrameworkDetector.Detect(folder.Root);

        Assert.False(info.IsKnown);
        Assert.Equal("No test framework detected", info.Headline);
    }
}

public sealed class TestPathPolicyTests
{
    private static TestFrameworkInfo DotNet() => new()
    {
        Ecosystem = ValidationEcosystem.DotNet,
        Framework = TestFrameworkKind.XUnit,
        TestDirectory = "tests/Calc.Tests",
        TestRoots = ["tests/Calc.Tests"]
    };

    [Theory]
    [InlineData("tests/Calc.Tests/CalculatorTests.cs", true)]
    [InlineData("tests/Calc.Tests/Fixtures/data.json", true)]
    [InlineData("src/Calc/Calculator.cs", false)]
    [InlineData("src/Calc/Calc.csproj", false)]
    [InlineData("tests/Calc.Tests/Calc.Tests.csproj", false)]
    [InlineData("Directory.Build.props", false)]
    [InlineData("../outside/Evil.cs", false)]
    [InlineData(".maswadda/review.md", false)]
    [InlineData("tests/test_ops.py", true)]
    [InlineData("calc/ops_test.py", true)]
    [InlineData("calc/ops.py", false)]
    [InlineData("conftest.py", true)]
    [InlineData("src/sum.test.ts", true)]
    [InlineData("src/__tests__/sum.js", true)]
    [InlineData("src/sum.ts", false)]
    [InlineData("tests/add.rs", true)]
    [InlineData("src/lib.rs", false)]
    [InlineData("calc/calc_test.go", true)]
    [InlineData("calc/calc.go", false)]
    [InlineData("package.json", false)]
    public void OnlyTestFilesAreAllowed(string path, bool allowed)
    {
        var policy = new TestPathPolicy(DotNet());

        Assert.Equal(allowed, policy.IsTestPath(path));
        if (!allowed)
        {
            Assert.False(string.IsNullOrWhiteSpace(policy.Explain(path)));
        }
    }

    [Fact]
    public void ANewTestProjectFileIsAllowed_OnlyWhenThePlanCreatesIt()
    {
        var policy = new TestPathPolicy(DotNet() with { NewTestProjectPath = "tests/Calc.Tests/Calc.Tests.csproj" });

        Assert.True(policy.IsTestPath("tests/Calc.Tests/Calc.Tests.csproj"));
        Assert.False(policy.IsTestPath("src/Calc/Calc.csproj"));
        (IReadOnlyList<string> allowed, IReadOnlyList<string> refused) = policy.Partition(["tests/Calc.Tests/ATests.cs", "src/Calc/Calculator.cs"]);
        Assert.Equal(["tests/Calc.Tests/ATests.cs"], allowed);
        Assert.Contains("Product code is never modified", Assert.Single(refused), StringComparison.Ordinal);
    }
}

public sealed class TestPlanTests
{
    private static readonly TestFrameworkInfo Framework = new()
    {
        Ecosystem = ValidationEcosystem.DotNet,
        Framework = TestFrameworkKind.XUnit,
        Language = "csharp",
        TestDirectory = "tests/Calc.Tests",
        TestRoots = ["tests/Calc.Tests"],
        FileNamePattern = "{Name}Tests.cs"
    };

    [Fact]
    public void Default_MapsOneTestPerTestableCriterion_AndMarksSubjectiveOnesNotTestable()
    {
        TestPlan plan = TestPlanBuilder.Default(["Add(2, 3) returns 5", "Divide by zero throws", "The output looks good"], Framework, "Calculator");

        Assert.Equal(3, plan.Criteria.Count);
        Assert.Equal(2, plan.Cases.Count);
        Assert.All(plan.Cases, c => Assert.Equal("tests/Calc.Tests/CalculatorTests.cs", c.FilePath));
        Assert.Equal([1], plan.Cases[0].Criteria);
        Assert.Equal([2], plan.Cases[1].Criteria);
        Assert.False(plan.Criteria[2].IsTestable);
        Assert.Contains("judgement", plan.Criteria[2].NotTestableReason, StringComparison.Ordinal);
        Assert.Equal("Add_2_3_returns_5", plan.Cases[0].Name);
    }

    [Fact]
    public void Text_RoundTrips_AndACaseUnderTwoCriteriaCoversBoth()
    {
        const string text = """
            C1: Add returns the sum
              - Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs: 2 + 3 = 5
              - Add_HandlesNegatives @ tests/Calc.Tests/CalculatorTests.cs
            C2: Results are integers
              - Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs
            C3: The UI is pleasant
              ! not testable: needs a person
            """;
        var problems = new List<string>();

        TestPlan plan = TestPlanText.Parse(text, ["Add returns the sum", "Results are integers", "The UI is pleasant", "Fourth criterion from the task"], problems);
        TestPlan again = TestPlanText.Parse(TestPlanText.Render(plan), plan.Criteria.Select(c => c.Text).ToList());

        Assert.Empty(problems);
        Assert.Equal(4, plan.Criteria.Count);                                  // C4 comes from the task's criteria
        Assert.Equal(2, plan.Cases.Count);
        Assert.Equal([1, 2], plan.Cases[0].Criteria);
        Assert.False(plan.Criteria[2].IsTestable);
        Assert.Equal("needs a person", plan.Criteria[2].NotTestableReason);
        Assert.Single(plan.Uncovered);                                          // C4
        Assert.Equal(plan.Cases.Count, again.Cases.Count);
        Assert.Equal(plan.Cases[0].Criteria, again.Cases[0].Criteria);
        Assert.Equal(plan.Criteria.Count, again.Criteria.Count);
    }

    [Fact]
    public void Parse_ReportsLinesItCannotRead()
    {
        var problems = new List<string>();

        TestPlan plan = TestPlanText.Parse("stray line\nC1: works\n  - just a name without file\n", ["works"], problems);

        Assert.Empty(plan.Cases);
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void NormalizeNames_RewritesNamesThatAreNotIdentifiers_ButKeepsJsTitles()
    {
        TestPlan fromModel = TestPlanText.Parse("C1: Add(2, 3) returns 5\n  - Add(2, 3) @ tests/Calc.Tests/AddTests.cs\n  - Add_Works @ tests/Calc.Tests/AddTests.cs\n", ["Add(2, 3) returns 5"]);
        var notes = new List<string>();

        TestPlan plan = TestPlanBuilder.NormalizeNames(fromModel, Framework, notes);
        TestPlan js = TestPlanBuilder.NormalizeNames(fromModel, Framework with { Language = "typescript" }, []);

        Assert.Equal(["Add_2_3", "Add_Works"], plan.Cases.Select(c => c.Name));
        Assert.Contains("Add(2, 3)", Assert.Single(notes), StringComparison.Ordinal);
        Assert.Equal("Add(2, 3)", js.Cases[0].Name);
    }

    [Fact]
    public void Complete_KeepsCheckableCriteriaTestable_WhenAModelSaysOtherwise()
    {
        TestPlan fromModel = TestPlanText.Parse(
            "C1: Divide(1, 0) throws DivideByZeroException\n  ! not testable: the criteria do not say how\nC2: The invoice screen looks good\n  ! not testable: visual\n",
            ["Divide(1, 0) throws DivideByZeroException", "The invoice screen looks good"]);
        var notes = new List<string>();

        TestPlan plan = TestPlanBuilder.Complete(fromModel, Framework, new TestPathPolicy(Framework), "Calculator", notes);

        Assert.True(plan.Criteria[0].IsTestable);
        Assert.Single(plan.CasesFor(1));
        Assert.False(plan.Criteria[1].IsTestable);                       // needs a person's judgement: stays
        Assert.Contains(notes, n => n.StartsWith("The model marked C1 not testable", StringComparison.Ordinal));
    }

    [Fact]
    public void Complete_RefusesProductPaths_AndCoversForgottenCriteria()
    {
        TestPlan fromModel = TestPlanText.Parse("C1: a\n  - A_Works @ src/Calc/Calculator.cs\nC2: b\n  - B_Works @ tests/Calc.Tests/CalcTests.cs\n", ["a", "b"]);
        var notes = new List<string>();

        TestPlan plan = TestPlanBuilder.Complete(fromModel, Framework, new TestPathPolicy(Framework), "Calc", notes);

        Assert.DoesNotContain(plan.Cases, c => c.FilePath.StartsWith("src/", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.StartsWith("Refused: src/Calc/Calculator.cs", StringComparison.Ordinal));
        Assert.Contains(plan.Cases, c => c.Criteria.Contains(1) && c.FilePath == "tests/Calc.Tests/CalcTests.cs");
    }
}
