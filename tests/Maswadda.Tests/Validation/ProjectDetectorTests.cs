using Maswadda.Application.Validation;
using Xunit;

namespace Maswadda.Tests.Validation;

[Trait("Category", "Validation")]
public sealed class ProjectDetectorTests
{
    private readonly ProjectDetector _detector = new();

    [Fact]
    public void DotNet_PrefersSlnxAndFindsTestProjects()
    {
        using var folder = new TempFolder();
        folder.Write("App.sln", "");
        folder.Write("App.slnx", "<Solution />");
        folder.Write("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        folder.Write("tests/App.Tests/App.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"18.0.1\" /></ItemGroup></Project>");

        ProjectDetection detection = _detector.Detect(folder.Path);

        Assert.Equal(ValidationEcosystem.DotNet, detection.Ecosystem);
        Assert.Equal("App.slnx", detection.ProjectRelativePath);
        Assert.True(detection.HasTests);

        ValidationPlan plan = ValidationPlanner.CreatePlan(detection, @"C:\sandbox\reports");
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal(new[] { "build", "App.slnx" }, plan.Steps[0].Arguments.Take(2));
        Assert.True(plan.Steps[0].IsBuild);
        Assert.Equal(ValidationResultFormat.Trx, plan.Steps[1].Format);
        Assert.Contains("--no-build", plan.Steps[1].Arguments);
        Assert.Contains("trx", plan.Steps[1].Arguments);
    }

    [Fact]
    public void DotNet_ProjectWithoutTests_IsBuildOnly()
    {
        using var folder = new TempFolder();
        folder.Write("Tool.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        ProjectDetection detection = _detector.Detect(folder.Path);
        ValidationPlan plan = ValidationPlanner.CreatePlan(detection, "r");

        Assert.Equal(ValidationEcosystem.DotNet, detection.Ecosystem);
        Assert.False(detection.HasTests);
        Assert.Single(plan.Steps);
        Assert.True(plan.Steps[0].IsBuild);
    }

    [Fact]
    public void DotNet_NestedSolutionIsFound_BuildOutputFoldersAreSkipped()
    {
        using var folder = new TempFolder();
        folder.Write("bin/Debug/Stale.csproj", "<Project />");
        folder.Write("code/Real.sln", "");

        ProjectDetection detection = _detector.Detect(folder.Path);

        Assert.Equal(ValidationEcosystem.DotNet, detection.Ecosystem);
        Assert.Equal("code", detection.WorkingRelativeDirectory);
        Assert.Equal("Real.sln", detection.ProjectRelativePath);
    }

    [Fact]
    public void Python_DetectsPytestAndProjectVenv()
    {
        using var folder = new TempFolder();
        folder.Write("pyproject.toml", "[tool.pytest.ini_options]");
        folder.Write("tests/test_calc.py", "def test_add():\n    assert 1 + 1 == 2\n");
        folder.Write(".venv/pyvenv.cfg", "home = C:\\Python");
        folder.Write(".venv/Scripts/python.exe", "");

        ProjectDetection detection = _detector.Detect(folder.Path);
        ValidationPlan plan = ValidationPlanner.CreatePlan(detection, @"C:\r");

        Assert.Equal(ValidationEcosystem.Python, detection.Ecosystem);
        Assert.True(detection.HasTests);
        Assert.EndsWith(@".venv\Scripts\python.exe", detection.PythonExecutable);
        ValidationStep step = Assert.Single(plan.Steps);
        Assert.Equal(detection.PythonExecutable, step.Executable);
        Assert.Equal(ValidationResultFormat.JUnit, step.Format);
        Assert.Contains("junit_family=xunit1", step.Arguments);
        Assert.Contains(step.Arguments, a => a.StartsWith("--junitxml=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "npm")]
    [InlineData("pnpm-lock.yaml", "pnpm")]
    [InlineData("yarn.lock", "yarn")]
    public void Node_PicksPackageManagerFromLockFile(string? lockFile, string expected)
    {
        using var folder = new TempFolder();
        folder.Write("package.json", "{ \"scripts\": { \"test\": \"jest\" }, \"devDependencies\": { \"jest\": \"29\" } }");
        if (lockFile is not null)
        {
            folder.Write(lockFile, "");
        }

        ProjectDetection detection = _detector.Detect(folder.Path);

        Assert.Equal(ValidationEcosystem.Node, detection.Ecosystem);
        Assert.Equal(expected, detection.PackageManager);
        Assert.Equal(expected, ValidationPlanner.CreatePlan(detection, "r").Steps[0].Executable);
    }

    [Fact]
    public void Node_VitestGetsJUnitReporter_NodeModulesIsSeeded()
    {
        using var folder = new TempFolder();
        folder.Write("package.json", "{ \"scripts\": { \"test\": \"vitest run\" } }");
        folder.Write("node_modules/vitest/package.json", "{}");

        ProjectDetection detection = _detector.Detect(folder.Path);
        ValidationStep step = Assert.Single(ValidationPlanner.CreatePlan(detection, @"C:\r").Steps);

        Assert.Equal("vitest", detection.TestRunnerHint);
        Assert.Equal(new[] { "node_modules" }, detection.SeedFolders);
        Assert.Equal(ValidationResultFormat.JUnit, step.Format);
        Assert.Contains("--reporter=junit", step.Arguments);
    }

    [Fact]
    public void Node_DefaultNpmTestScript_IsNotATest()
    {
        using var folder = new TempFolder();
        folder.Write("package.json", "{ \"scripts\": { \"test\": \"echo \\\"Error: no test specified\\\" && exit 1\" } }");

        ProjectDetection detection = _detector.Detect(folder.Path);
        ValidationPlan plan = ValidationPlanner.CreatePlan(detection, "r");

        Assert.False(detection.HasTests);
        Assert.False(plan.CanRun);
        Assert.Contains("no test or build script", plan.Problem);
    }

    [Fact]
    public void Rust_And_Go_AreDetected()
    {
        using var rust = new TempFolder();
        rust.Write("Cargo.toml", "[package]\nname = \"x\"");
        using var go = new TempFolder();
        go.Write("go.mod", "module x");

        ProjectDetection rustDetection = _detector.Detect(rust.Path);
        ProjectDetection goDetection = _detector.Detect(go.Path);

        Assert.Equal(ValidationEcosystem.Rust, rustDetection.Ecosystem);
        Assert.Equal("cargo", ValidationPlanner.CreatePlan(rustDetection, "r").Steps[0].Executable);
        Assert.Equal(ValidationEcosystem.Go, goDetection.Ecosystem);
        Assert.Equal(new[] { "vet", "./..." }, ValidationPlanner.CreatePlan(goDetection, "r").Steps[0].Arguments);
    }

    [Fact]
    public void OnlyEcosystem_OverridesPrecedence_AndEmptyFolderReportsWhy()
    {
        using var folder = new TempFolder();
        folder.Write("App.csproj", "<Project />");
        folder.Write("package.json", "{ \"scripts\": { \"test\": \"mocha\" } }");

        Assert.Equal(ValidationEcosystem.DotNet, _detector.Detect(folder.Path).Ecosystem);
        Assert.Equal(ValidationEcosystem.Node, _detector.Detect(folder.Path, ValidationEcosystem.Node).Ecosystem);

        using var empty = new TempFolder();
        ProjectDetection none = _detector.Detect(empty.Path);
        Assert.Equal(ValidationEcosystem.Unknown, none.Ecosystem);
        Assert.Contains("No .NET, Python, Node, Rust or Go project was found", none.Description);
    }

    [Fact]
    public void CustomOverride_AddsReportsToDotnetTestAndPytest()
    {
        ProjectDetection detection = ProjectDetection.None("x");
        ValidationStep dotnet = ValidationPlanner.CreatePlan(detection, @"C:\r",
            new ValidationOverride { FolderPath = "f", Executable = "dotnet", Arguments = ["test", "src/A.Tests"] }).Steps.Single();
        ValidationStep pytest = ValidationPlanner.CreatePlan(detection, @"C:\r",
            new ValidationOverride { FolderPath = "f", Executable = "python", Arguments = ["-m", "pytest", "-k", "fast"] }).Steps.Single();

        Assert.Equal(ValidationResultFormat.Trx, dotnet.Format);
        Assert.Contains("--results-directory", dotnet.Arguments);
        Assert.Equal(ValidationResultFormat.JUnit, pytest.Format);
        Assert.Contains(pytest.Arguments, a => a.StartsWith("--junitxml=", StringComparison.Ordinal));
    }
}
