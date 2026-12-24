using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Infrastructure.Workspaces;
using Xunit;

namespace Maswadda.Tests.Validation;

/// <summary>Orchestration with a scripted sandbox (no real toolchains): plan order, report parsing, path mapping.</summary>
[Trait("Category", "Validation")]
public sealed class ValidationRunnerTests : IDisposable
{
    private readonly TempFolder _root = new("MswRun");
    private readonly TempFolder _project = new("MswProj");

    public void Dispose()
    {
        _project.Dispose();
        _root.Dispose();
    }

    /// <summary>Plays back scripted results; "dotnet test" writes a TRX into its results directory.</summary>
    private sealed class ScriptedRunner(Func<SandboxCommand, SandboxRunResult> script) : ISandboxedCommandRunner
    {
        public List<SandboxCommand> Commands { get; } = [];

        public Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default)
        {
            Commands.Add(command);
            if (CommandAllowlist.Default.Validate(command, out _) is { } refusal && command.Executable != "git")
            {
                return Task.FromResult(SandboxRunResult.Refused(refusal));
            }

            SandboxRunResult result = script(command);
            foreach (string line in result.Output.Split('\n'))
            {
                output?.Report(line);
            }

            return Task.FromResult(result);
        }
    }

    private static SandboxRunResult Exit(int code, string output = "") => new(code, false, false, output, false, TimeSpan.FromMilliseconds(5));

    private ValidationRunner CreateRunner(ScriptedRunner sandbox) =>
        new(sandbox, new IsolatedWorkspaceFactory(sandbox, Path.Combine(_root.Path, "ws")), new ProjectDetector());

    private void CreateDotNetProject()
    {
        _project.Write("Calc.slnx", "<Solution />");
        _project.Write("tests/Calc.Tests/Calc.Tests.csproj", "<Project><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" /></ItemGroup></Project>");
        _project.Write("tests/Calc.Tests/AddTests.cs", "// test");
    }

    [Fact]
    public async Task FailingTests_AreParsedFromTrx_AndMappedToTheUsersFiles()
    {
        CreateDotNetProject();
        string? sandboxRoot = null;
        var sandbox = new ScriptedRunner(cmd =>
        {
            if (cmd.Executable == "git")
            {
                return Exit(128, "fatal: not a git repository");
            }

            if (cmd.Arguments[0] == "build")
            {
                sandboxRoot = cmd.WorkingDirectory;
                return Exit(0, "Build succeeded.");
            }

            string results = cmd.Arguments[cmd.Arguments.ToList().IndexOf("--results-directory") + 1];
            string file = Path.Combine(cmd.WorkingDirectory, "tests", "Calc.Tests", "AddTests.cs");
            File.WriteAllText(Path.Combine(results, "run.trx"), $"""
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
                <UnitTestResult testName="Calc.Tests.AddTests.Adds" outcome="Passed" />
                <UnitTestResult testName="Calc.Tests.AddTests.Subtracts" outcome="Failed"><Output><ErrorInfo>
                <Message>Expected 1</Message><StackTrace>at Calc.Tests.AddTests.Subtracts() in {file}:line 7</StackTrace>
                </ErrorInfo></Output></UnitTestResult></Results></TestRun>
                """);
            return Exit(1, "Failed!  - Failed: 1, Passed: 1");
        });

        ValidationResult result = await CreateRunner(sandbox).RunAsync(ValidationRequest.ForFolder(_project.Path));

        Assert.Equal(ValidationStatus.Failed, result.Status);
        Assert.False(result.BuildFailed);
        Assert.Equal(new TestTotals(2, 1, 1, 0), result.Totals);
        TestFailure failure = Assert.Single(result.Failures);
        Assert.Equal(Path.Combine(_project.Path, "tests", "Calc.Tests", "AddTests.cs"), failure.FilePath);
        Assert.Equal(7, failure.Line);
        Assert.Contains("dotnet build Calc.slnx", result.Command);
        Assert.NotNull(sandboxRoot);
        Assert.False(sandboxRoot!.StartsWith(_project.Path, StringComparison.OrdinalIgnoreCase), "commands must run in the sandbox, not the user's folder");
        Assert.False(Directory.Exists(sandboxRoot), "the sandbox is removed after the run");
        Assert.Contains("Failed: 1", result.OutputTail);
    }

    [Fact]
    public async Task BuildErrors_StopTheRun_AndBecomeFailures()
    {
        CreateDotNetProject();
        var sandbox = new ScriptedRunner(cmd => cmd.Executable == "git"
            ? Exit(128)
            : Exit(1, $"{Path.Combine(cmd.WorkingDirectory, "src", "Calc.cs")}(3,9): error CS1002: ; expected [x.csproj]"));

        ValidationResult result = await CreateRunner(sandbox).RunAsync(ValidationRequest.ForFolder(_project.Path));

        Assert.Equal(ValidationStatus.Failed, result.Status);
        Assert.True(result.BuildFailed);
        Assert.Equal("✖ build: 1 error", $"{ValidationBadge.From(result).Glyph} {ValidationBadge.From(result).Text}");
        Assert.Equal(Path.Combine(_project.Path, "src", "Calc.cs"), result.Failures[0].FilePath);
        Assert.DoesNotContain(sandbox.Commands, c => c.Arguments.FirstOrDefault() == "test");
    }

    [Fact]
    public async Task PackagesThatCannotBeDownloaded_AreExplained_NotReportedAsABuildError()
    {
        CreateDotNetProject();
        var offline = new ScriptedRunner(cmd => cmd.Executable == "git"
            ? Exit(128)
            : Exit(1, "C:\\x\\Calc.Tests.csproj : error NU1301: Unable to load the service index for source https://api.nuget.org/v3/index.json."));

        ValidationResult result = await CreateRunner(offline).RunAsync(ValidationRequest.ForFolder(_project.Path));

        Assert.Equal(ValidationStatus.CouldNotRun, result.Status);
        Assert.False(result.BuildFailed);
        Assert.Contains("Connect to the internet once", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TimeoutAndRefusal_AreReportedWithReasons()
    {
        CreateDotNetProject();
        var timeout = new ScriptedRunner(cmd => cmd.Executable == "git" ? Exit(128) : new SandboxRunResult(null, true, false, "", false, TimeSpan.FromMinutes(1)));
        ValidationResult timedOut = await CreateRunner(timeout).RunAsync(ValidationRequest.ForFolder(_project.Path));
        Assert.Equal(ValidationStatus.TimedOut, timedOut.Status);
        Assert.Equal("⏱", ValidationBadge.From(timedOut).Glyph);

        var custom = new ValidationRunOptions { Override = new ValidationOverride { FolderPath = _project.Path, Executable = "cmd", Arguments = ["/c", "del", "*"] } };
        var refusing = new ScriptedRunner(cmd => cmd.Executable == "git" ? Exit(128) : Exit(0));
        ValidationResult refused = await CreateRunner(refusing).RunAsync(ValidationRequest.ForFolder(_project.Path, custom));
        Assert.Equal(ValidationStatus.CouldNotRun, refused.Status);
        Assert.Contains("allowlist", refused.Reason);
    }

    [Fact]
    public async Task MissingFolderOrProject_CouldNotRun()
    {
        var sandbox = new ScriptedRunner(_ => Exit(0));
        ValidationRunner runner = CreateRunner(sandbox);

        ValidationResult missing = await runner.RunAsync(ValidationRequest.ForFolder(Path.Combine(_project.Path, "nope")));
        ValidationResult empty = await runner.RunAsync(ValidationRequest.ForFolder(_project.Path));

        Assert.Equal(ValidationStatus.CouldNotRun, missing.Status);
        Assert.Equal(ValidationStatus.CouldNotRun, empty.Status);
        Assert.Contains("No .NET", empty.Reason);
        Assert.DoesNotContain(sandbox.Commands, c => c.Executable != "git");
    }

    [Fact]
    public async Task CSharpSnippet_IsScaffoldedForTheInstalledSdk_AndErrorsMapToCardLines()
    {
        var sandbox = new ScriptedRunner(cmd =>
        {
            if (cmd.Arguments[0] == "--version")
            {
                return Exit(0, "9.0.300");
            }

            string csproj = File.ReadAllText(Path.Combine(cmd.WorkingDirectory, "Snippet.csproj"));
            Assert.Contains("<TargetFramework>net9.0</TargetFramework>", csproj);
            return Exit(1, $"{Path.Combine(cmd.WorkingDirectory, "Snippet.cs")}(4,20): error CS0029: Cannot implicitly convert type 'string' to 'int' [x]");
        });

        ValidationResult result = await CreateRunner(sandbox).RunAsync(ValidationRequest.ForSnippet("csharp", "public int Add(int a, int b)\n{\n    return \"x\";\n}"));

        Assert.True(result.BuildFailed);
        TestFailure error = Assert.Single(result.Failures);
        Assert.Null(error.FilePath);
        Assert.Equal(2, error.Line); // file line 4 minus the 2 wrapper lines
        Assert.Equal("line 2", error.LocationText);
    }

    [Fact]
    public async Task Overlay_ReplacesTheNamedFileInTheSandboxOnly()
    {
        CreateDotNetProject();
        string? seen = null;
        var sandbox = new ScriptedRunner(cmd =>
        {
            if (cmd.Executable == "git")
            {
                return Exit(128);
            }

            seen ??= File.ReadAllText(Path.Combine(cmd.WorkingDirectory, "tests", "Calc.Tests", "AddTests.cs"));
            return Exit(0, "Passed!");
        });
        var request = ValidationRequest.ForFolder(_project.Path) with { Overlays = [new WorkspaceOverlayFile(Path.Combine("tests", "Calc.Tests", "AddTests.cs"), "// from the card")] };

        ValidationResult result = await CreateRunner(sandbox).RunAsync(request);

        Assert.Equal(ValidationStatus.Passed, result.Status);
        Assert.Equal("// from the card", seen);
        Assert.Equal("// test", File.ReadAllText(Path.Combine(_project.Path, "tests", "Calc.Tests", "AddTests.cs")));
    }

    [Fact]
    public async Task RunInWorkspace_UsesTheGivenWorkspaceAndLeavesIt()
    {
        CreateDotNetProject();
        var sandbox = new ScriptedRunner(cmd => cmd.Executable == "git" ? Exit(128) : Exit(0, "ok"));
        var factory = new IsolatedWorkspaceFactory(sandbox, Path.Combine(_root.Path, "ws"));
        var runner = new ValidationRunner(sandbox, factory, new ProjectDetector());
        await using IIsolatedWorkspace workspace = await factory.CreateFromFolderAsync(_project.Path, new IsolatedWorkspaceOptions { ForceCopy = true });

        ValidationResult result = await runner.RunInWorkspaceAsync(workspace);

        Assert.Equal(ValidationStatus.Passed, result.Status);
        Assert.All(sandbox.Commands.Where(c => c.Executable == "dotnet"), c => Assert.StartsWith(workspace.RootPath, c.WorkingDirectory, StringComparison.OrdinalIgnoreCase));
        Assert.True(Directory.Exists(workspace.RootPath), "RunInWorkspaceAsync must not remove the caller's workspace");
    }
}
