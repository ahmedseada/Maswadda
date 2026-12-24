namespace Maswadda.Application.Validation;

/// <summary>
/// Turns a <see cref="ProjectDetection"/> (or a user override) into the allowlisted commands that build and test
/// it, with machine-readable reports where the toolchain supports them (TRX for dotnet, JUnit XML for pytest,
/// vitest, jest-junit and node --test; exit code plus parsed output for cargo, go and other runners).
/// </summary>
public static class ValidationPlanner
{
    public static ValidationPlan CreatePlan(ProjectDetection detection, string reportsDirectory, ValidationOverride? userOverride = null)
    {
        if (userOverride?.HasCustomCommand == true)
        {
            return new ValidationPlan(detection, [CustomStep(userOverride, detection, reportsDirectory)]);
        }

        string work = detection.WorkingRelativeDirectory;
        switch (detection.Ecosystem)
        {
            case ValidationEcosystem.DotNet:
            {
                string[] project = detection.ProjectRelativePath.Length == 0 ? [] : [detection.ProjectRelativePath];
                var build = new ValidationStep("Build", "dotnet", ["build", .. project, "--nologo", "-nodeReuse:false", "-v:minimal"], work, ValidationResultFormat.Output, IsBuild: true);
                if (!detection.HasTests)
                {
                    return new ValidationPlan(detection, [build]);
                }

                var test = new ValidationStep("Test", "dotnet",
                    ["test", .. project, "--no-build", "--nologo", "--logger", "trx", "--results-directory", reportsDirectory],
                    work, ValidationResultFormat.Trx, IsBuild: false) { ReportDirectory = reportsDirectory };
                return new ValidationPlan(detection, [build, test]);
            }

            case ValidationEcosystem.Python:
            {
                string python = detection.PythonExecutable ?? "python";
                if (!detection.HasTests)
                {
                    return new ValidationPlan(detection, [new ValidationStep("Compile", python, ["-m", "compileall", "-q", "."], work, ValidationResultFormat.Output, IsBuild: true)]);
                }

                if (detection.TestRunnerHint == PythonTestRunner.UnittestHint)
                {
                    return new ValidationPlan(detection,
                    [
                        new ValidationStep("Test", python, ["-m", "unittest", "discover", "-v", "-b", "-s", detection.ProjectRelativePath.Length == 0 ? "." : detection.ProjectRelativePath],
                            work, ValidationResultFormat.Output, IsBuild: false)
                    ]);
                }

                string report = Path.Combine(reportsDirectory, "pytest.xml");
                return new ValidationPlan(detection,
                [
                    new ValidationStep("Test", python, ["-m", "pytest", "-q", "-o", "junit_family=xunit1", "--junitxml=" + report, "-p", "no:cacheprovider"],
                        work, ValidationResultFormat.JUnit, IsBuild: false) { ReportDirectory = reportsDirectory }
                ]);
            }

            case ValidationEcosystem.Node:
                return NodePlan(detection, reportsDirectory);

            case ValidationEcosystem.Rust:
                return new ValidationPlan(detection, [new ValidationStep("Test", "cargo", ["test", "--color", "never"], work, ValidationResultFormat.Output, IsBuild: false)]);

            case ValidationEcosystem.Go:
                return new ValidationPlan(detection,
                [
                    new ValidationStep("Build", "go", ["vet", "./..."], work, ValidationResultFormat.Output, IsBuild: true),
                    new ValidationStep("Test", "go", ["test", "-v", "./..."], work, ValidationResultFormat.Output, IsBuild: false)
                ]);

            default:
                return new ValidationPlan(detection, [], detection.Description);
        }
    }

    private static ValidationPlan NodePlan(ProjectDetection detection, string reportsDirectory)
    {
        string pm = detection.PackageManager ?? "npm";
        string work = detection.WorkingRelativeDirectory;
        string report = Path.Combine(reportsDirectory, "junit.xml");
        switch (detection.TestRunnerHint)
        {
            case "node-test":
                return new ValidationPlan(detection,
                [
                    new ValidationStep("Test", "node",
                        ["--test", "--test-reporter=spec", "--test-reporter-destination=stdout", "--test-reporter=junit", "--test-reporter-destination=" + report],
                        work, ValidationResultFormat.JUnit, IsBuild: false) { ReportDirectory = reportsDirectory }
                ]);
            case "build":
                return new ValidationPlan(detection, [new ValidationStep("Build", pm, ["run", "build"], work, ValidationResultFormat.Output, IsBuild: true)]);
            case "node-check":
                return new ValidationPlan(detection, [new ValidationStep("Syntax", "node", ["--check", detection.ProjectRelativePath], work, ValidationResultFormat.Output, IsBuild: true)]);
        }

        if (!detection.HasTests)
        {
            return new ValidationPlan(detection, [], "package.json has no test or build script. Add one, or set a command in Override.");
        }

        // Extra reporter flags only through npm, which forwards everything after "--" to the script unchanged.
        if (pm == "npm" && detection.TestRunnerHint == "vitest")
        {
            return new ValidationPlan(detection,
            [
                new ValidationStep("Test", pm, ["test", "--", "--reporter=default", "--reporter=junit", "--outputFile.junit=" + report],
                    work, ValidationResultFormat.JUnit, IsBuild: false) { ReportDirectory = reportsDirectory }
            ]);
        }

        if (pm == "npm" && detection.TestRunnerHint == "jest-junit")
        {
            return new ValidationPlan(detection,
            [
                new ValidationStep("Test", pm, ["test", "--", "--ci", "--reporters=default", "--reporters=jest-junit"], work, ValidationResultFormat.JUnit, IsBuild: false)
                {
                    ReportDirectory = reportsDirectory,
                    Environment = new Dictionary<string, string> { ["JEST_JUNIT_OUTPUT_DIR"] = reportsDirectory, ["JEST_JUNIT_OUTPUT_NAME"] = "junit.xml" }
                }
            ]);
        }

        return new ValidationPlan(detection, [new ValidationStep("Test", pm, ["test"], work, ValidationResultFormat.Output, IsBuild: false)]);
    }

    private static ValidationStep CustomStep(ValidationOverride custom, ProjectDetection detection, string reportsDirectory)
    {
        string executable = custom.Executable!.Trim();
        var args = custom.Arguments.ToList();
        string name = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
        string work = custom.WorkingRelativeDirectory ?? detection.WorkingRelativeDirectory;
        ValidationResultFormat format = ValidationResultFormat.Output;
        string? reportDir = null;

        if (name == "dotnet" && args.FirstOrDefault() is "test")
        {
            if (!args.Any(a => a.Equals("--logger", StringComparison.OrdinalIgnoreCase) || a.Equals("-l", StringComparison.OrdinalIgnoreCase)))
            {
                args.AddRange(["--logger", "trx"]);
            }

            if (!args.Contains("--results-directory", StringComparer.OrdinalIgnoreCase))
            {
                args.AddRange(["--results-directory", reportsDirectory]);
                format = ValidationResultFormat.Trx;
                reportDir = reportsDirectory;
            }
        }
        else if ((name == "pytest" || (name is "python" or "python3" or "py" && args.Contains("pytest"))) && !args.Any(a => a.StartsWith("--junitxml", StringComparison.Ordinal)))
        {
            args.AddRange(["-o", "junit_family=xunit1", "--junitxml=" + Path.Combine(reportsDirectory, "pytest.xml")]);
            format = ValidationResultFormat.JUnit;
            reportDir = reportsDirectory;
        }

        bool isBuild = args.FirstOrDefault() is "build" or "vet" or "check" || (args.Count > 1 && args[0] == "run" && args[1] == "build");
        return new ValidationStep("Custom", executable, args, work, format, isBuild) { ReportDirectory = reportDir };
    }
}
