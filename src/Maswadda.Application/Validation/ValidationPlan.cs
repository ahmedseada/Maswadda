namespace Maswadda.Application.Validation;

/// <summary>What <see cref="ProjectDetector"/> found in a folder.</summary>
/// <param name="Ecosystem">The build/test ecosystem.</param>
/// <param name="ProjectRelativePath">Solution/project file relative to <paramref name="WorkingRelativeDirectory"/> ("" = the folder itself).</param>
/// <param name="WorkingRelativeDirectory">Folder the commands run in, relative to the validated folder ("" = root).</param>
/// <param name="Description">Shown in the panel, e.g. "Maswadda.slnx (.NET solution)".</param>
/// <param name="HasTests">False when only a build/compile check is possible.</param>
public sealed record ProjectDetection(
    ValidationEcosystem Ecosystem,
    string ProjectRelativePath,
    string WorkingRelativeDirectory,
    string Description,
    bool HasTests)
{
    /// <summary>npm, pnpm or yarn (Node only).</summary>
    public string? PackageManager { get; init; }

    /// <summary>vitest, jest, jest-junit, node-test, build (Node); pytest, unittest (Python).</summary>
    public string? TestRunnerHint { get; init; }

    /// <summary>Absolute path of the project's own virtual-env python, when it has one.</summary>
    public string? PythonExecutable { get; init; }

    /// <summary>Ignored folders to copy into the workspace (relative to the validated folder), e.g. node_modules.</summary>
    public IReadOnlyList<string> SeedFolders { get; init; } = [];

    public static ProjectDetection None(string description) => new(ValidationEcosystem.Unknown, string.Empty, string.Empty, description, false);
}

/// <summary>A user's per-folder override: a forced project/ecosystem and/or a custom allowlisted command.</summary>
public sealed record ValidationOverride
{
    public string FolderPath { get; init; } = string.Empty;

    /// <summary>Only look for this ecosystem.</summary>
    public ValidationEcosystem? Ecosystem { get; init; }

    /// <summary>Custom program (must be allowlisted); when set, it replaces the detected steps.</summary>
    public string? Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Folder the custom command runs in, relative to the validated folder.</summary>
    public string? WorkingRelativeDirectory { get; init; }

    public bool HasCustomCommand => !string.IsNullOrWhiteSpace(Executable);
}

/// <summary>One command of a plan.</summary>
public sealed record ValidationStep(
    string Name,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingRelativeDirectory,
    ValidationResultFormat Format,
    bool IsBuild)
{
    /// <summary>Folder (absolute) the step writes its TRX/JUnit report(s) into.</summary>
    public string? ReportDirectory { get; init; }

    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public string Display => CommandLineText.Join(Executable, Arguments);
}

/// <summary>The commands that validate a folder, in order (a failing build stops the run).</summary>
public sealed record ValidationPlan(ProjectDetection Detection, IReadOnlyList<ValidationStep> Steps, string? Problem = null)
{
    public bool CanRun => Problem is null && Steps.Count > 0;

    public string Display => Steps.Count == 0 ? Problem ?? "Nothing to run" : string.Join("  →  ", Steps.Select(s => s.Display));
}
