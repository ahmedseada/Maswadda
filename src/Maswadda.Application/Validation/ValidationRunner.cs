using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Workspaces;

namespace Maswadda.Application.Validation;

/// <summary>
/// Detect → isolate → build → test → parse. Every command goes through the shared <see cref="ISandboxedCommandRunner"/>
/// (allowlisted programs only) inside an <see cref="IIsolatedWorkspace"/>; nothing is ever written into the user's
/// folder, and failure locations are mapped back to the user's files so they can be opened.
/// </summary>
public sealed partial class ValidationRunner : IValidationRunner
{
    private const int MaxStoredOutputChars = 64 * 1024;

    private readonly ISandboxedCommandRunner _runner;
    private readonly IIsolatedWorkspaceFactory _workspaces;
    private readonly ProjectDetector _detector;
    private readonly Func<DateTimeOffset> _clock;

    public ValidationRunner(
        ISandboxedCommandRunner runner,
        IIsolatedWorkspaceFactory workspaces,
        ProjectDetector detector,
        Func<DateTimeOffset>? clock = null)
    {
        _runner = runner;
        _workspaces = workspaces;
        _detector = detector;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public ValidationPlan Preview(string folder, ValidationOverride? userOverride = null)
    {
        ProjectDetection detection = _detector.Detect(folder, userOverride?.Ecosystem);
        if (detection.Ecosystem == ValidationEcosystem.Unknown && userOverride?.HasCustomCommand != true)
        {
            return new ValidationPlan(detection, [], detection.Description);
        }

        return ValidationPlanner.CreatePlan(detection, Path.Combine("<sandbox>", "reports"), userOverride);
    }

    public async Task<ValidationResult> RunAsync(ValidationRequest request, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset started = _clock();
        try
        {
            return request.IsSnippet
                ? await RunSnippetAsync(request, started, progress, ct).ConfigureAwait(false)
                : await RunFolderAsync(request, started, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ValidationResult { Status = ValidationStatus.Cancelled, Target = request.Display, StartedAt = started, Duration = _clock() - started, Reason = "Cancelled" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return ValidationResult.CouldNotRun(request.Display, ex.Message, started) with { Duration = _clock() - started };
        }
    }

    public async Task<ValidationResult> RunInWorkspaceAsync(
        IIsolatedWorkspace workspace,
        ValidationRunOptions? options = null,
        IProgress<ValidationProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        options ??= new ValidationRunOptions();
        DateTimeOffset started = _clock();
        // Detect in the user's folder when there is one (finds its venv); the relative layout is identical.
        string detectIn = workspace.Kind != IsolatedWorkspaceKind.Empty && Directory.Exists(workspace.SourceFolder) ? workspace.SourceFolder : workspace.RootPath;
        ProjectDetection detection = _detector.Detect(detectIn, options.Override?.Ecosystem);
        if (!detection.HasTests && detectIn != workspace.RootPath && _detector.Detect(workspace.RootPath, options.Override?.Ecosystem) is { HasTests: true } staged)
        {
            detection = staged with { PythonExecutable = detection.PythonExecutable }; // the first tests exist only in the workspace
        }

        try
        {
            return await RunCoreAsync(workspace, detection, options, workspace.SourceFolder.Length > 0 ? workspace.SourceFolder : workspace.RootPath,
                started, snippet: null, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ValidationResult { Status = ValidationStatus.Cancelled, Target = workspace.RootPath, StartedAt = started, Duration = _clock() - started, Reason = "Cancelled" };
        }
    }

    private async Task<ValidationResult> RunFolderAsync(ValidationRequest request, DateTimeOffset started, IProgress<ValidationProgress>? progress, CancellationToken ct)
    {
        string folder = request.FolderPath!.Trim().Trim('"');
        if (!Directory.Exists(folder))
        {
            return ValidationResult.CouldNotRun(folder, $"Folder not found: {folder}", started);
        }

        ValidationOverride? userOverride = request.Options.Override;
        ProjectDetection detection = _detector.Detect(folder, userOverride?.Ecosystem);
        if (detection.Ecosystem == ValidationEcosystem.Unknown && userOverride?.HasCustomCommand != true)
        {
            return ValidationResult.CouldNotRun(folder, detection.Description, started);
        }

        progress?.Report(new ValidationProgress($"Project: {detection.Description}", "Preparing an isolated copy…"));
        await using IIsolatedWorkspace workspace = await _workspaces.CreateFromFolderAsync(folder, new IsolatedWorkspaceOptions
        {
            IncludeUncommittedChanges = request.IncludeUncommittedChanges,
            SeedFolders = detection.SeedFolders,
            Purpose = "validation"
        }, new SyncProgress<string>(line => progress?.Report(new ValidationProgress(line))), ct).ConfigureAwait(false);

        foreach (WorkspaceOverlayFile overlay in request.Overlays)
        {
            await workspace.WriteFileAsync(overlay.RelativePath, overlay.Content, ct).ConfigureAwait(false);
            progress?.Report(new ValidationProgress($"Applied card code to {overlay.RelativePath} (in the sandbox only)"));
        }

        return await RunCoreAsync(workspace, detection, request.Options, folder, started, snippet: null, progress, ct).ConfigureAwait(false);
    }

    private async Task<ValidationResult> RunSnippetAsync(ValidationRequest request, DateTimeOffset started, IProgress<ValidationProgress>? progress, CancellationToken ct)
    {
        string target = request.Display;
        await using IIsolatedWorkspace workspace = await _workspaces.CreateEmptyAsync("snippet", ct).ConfigureAwait(false);

        string? tfm = null;
        if (SnippetProjectScaffolder.EcosystemOf(request.SnippetLanguage) == ValidationEcosystem.DotNet)
        {
            progress?.Report(new ValidationProgress(null, "Checking the .NET SDK…"));
            SandboxRunResult version = await _runner.RunAsync(
                new SandboxCommand("dotnet", ["--version"], workspace.RootPath) { Timeout = TimeSpan.FromSeconds(60), TempDirectory = workspace.TempDirectory },
                null, ct).ConfigureAwait(false);
            if (version.WasRefused)
            {
                return ValidationResult.CouldNotRun(target, version.Refusal!, started);
            }

            Match major = SdkMajor().Match(version.Output);
            tfm = major.Success ? $"net{major.Groups[1].Value}.0" : null;
        }

        SnippetProject? project = SnippetProjectScaffolder.Create(request.SnippetLanguage, request.SnippetCode, tfm, out string? problem);
        if (project is null)
        {
            return ValidationResult.CouldNotRun(target, problem ?? "This snippet can't be built.", started);
        }

        foreach ((string path, string content) in project.Files)
        {
            await workspace.WriteFileAsync(path, content, ct).ConfigureAwait(false);
        }

        progress?.Report(new ValidationProgress($"Project: {project.Detection.Description}"));
        return await RunCoreAsync(workspace, project.Detection, request.Options with { Override = null }, target, started, project, progress, ct).ConfigureAwait(false);
    }

    private async Task<ValidationResult> RunCoreAsync(
        IIsolatedWorkspace workspace,
        ProjectDetection detection,
        ValidationRunOptions options,
        string target,
        DateTimeOffset started,
        SnippetProject? snippet,
        IProgress<ValidationProgress>? progress,
        CancellationToken ct)
    {
        string reports = Path.Combine(workspace.ArtifactsDirectory, "reports");
        ValidationPlan plan = ValidationPlanner.CreatePlan(detection, reports, options.Override);
        var notes = new List<string>(workspace.Notes);
        if (!plan.CanRun)
        {
            return ValidationResult.CouldNotRun(target, plan.Problem ?? "Nothing to run.", started) with { Ecosystem = detection.Ecosystem, Notes = notes };
        }

        var output = new TailBuffer(MaxStoredOutputChars);
        var lines = new SyncProgress<string>(line =>
        {
            output.AppendLine(line);
            progress?.Report(new ValidationProgress(line));
        });

        DateTimeOffset deadline = started + options.Timeout;
        ValidationStatus status = ValidationStatus.Passed;
        TestReport report = TestReport.Empty;
        IReadOnlyList<TestFailure> buildErrors = [];
        bool buildFailed = false;
        bool ranTests = false;
        int? exitCode = null;
        string? reason = null;
        string stepDirectory = workspace.RootPath;

        foreach (ValidationStep step in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan remaining = deadline - _clock();
            if (remaining <= TimeSpan.Zero)
            {
                status = ValidationStatus.TimedOut;
                reason = $"The {options.Timeout.TotalMinutes:0.#}-minute limit was reached before '{step.Name}'.";
                break;
            }

            stepDirectory = Path.GetFullPath(Path.Combine(workspace.RootPath, step.WorkingRelativeDirectory));
            if (step.ReportDirectory is not null)
            {
                Directory.CreateDirectory(step.ReportDirectory);
            }

            string banner = $"▶ {step.Name}: {step.Display}";
            output.AppendLine(banner);
            progress?.Report(new ValidationProgress(banner, $"{step.Name}: {step.Display}"));

            SandboxRunResult run = await _runner.RunAsync(new SandboxCommand(step.Executable, step.Arguments, stepDirectory)
            {
                Timeout = remaining,
                TempDirectory = workspace.TempDirectory,
                ExtraEnvironment = step.Environment
            }, lines, ct).ConfigureAwait(false);
            exitCode = run.ExitCode;

            if (run.WasRefused)
            {
                status = ValidationStatus.CouldNotRun;
                reason = run.Refusal;
                break;
            }

            if (run.Cancelled)
            {
                status = ValidationStatus.Cancelled;
                reason = "Cancelled";
                break;
            }

            if (run.TimedOut)
            {
                status = ValidationStatus.TimedOut;
                reason = $"'{step.Name}' was still running after {options.Timeout.TotalMinutes:0.#} min; it and every process it started were stopped.";
                break;
            }

            if (run.ExitCode != 0 && RestoreFailedReason(run.Output) is { } restoreProblem)
            {
                status = ValidationStatus.CouldNotRun;
                reason = restoreProblem;
                break;
            }

            if (step.IsBuild)
            {
                if (run.ExitCode != 0)
                {
                    status = ValidationStatus.Failed;
                    buildFailed = true;
                    buildErrors = OutputDiagnosticsParser.ParseBuildErrors(run.Output);
                    break;
                }

                continue;
            }

            ranTests = true;
            TestReport stepReport = ReadReport(step, detection.Ecosystem, run.Output);
            report = report.Merge(stepReport);
            if (run.ExitCode == 0)
            {
                continue;
            }

            if (detection.Ecosystem == ValidationEcosystem.Python && run.ExitCode == 5 && stepReport.Totals.Total == 0)
            {
                notes.Add($"{detection.TestRunnerHint ?? "pytest"} collected no tests.");
                continue; // pytest and unittest: exit code 5 = no tests collected
            }

            status = ValidationStatus.Failed;
            if (stepReport.Failures.Count == 0 && stepReport.Totals.Failed == 0)
            {
                IReadOnlyList<TestFailure> compileErrors = OutputDiagnosticsParser.ParseBuildErrors(run.Output);
                if (compileErrors.Count > 0)
                {
                    buildFailed = true;
                    buildErrors = compileErrors;
                }
                else if (CouldNotRunReason(run.Output, step) is { } why)
                {
                    status = ValidationStatus.CouldNotRun;
                    reason = why;
                }
            }

            break;
        }

        IEnumerable<TestFailure> failures = buildFailed ? buildErrors : report.Failures;
        var mapped = failures.Select(f => MapLocation(f, workspace, stepDirectory, snippet)).ToList();
        TimeSpan duration = _clock() - started;
        return new ValidationResult
        {
            Status = status,
            Ecosystem = detection.Ecosystem,
            Target = target,
            Command = plan.Display,
            Totals = report.Totals,
            Failures = mapped,
            BuildFailed = buildFailed,
            BuildOnly = status == ValidationStatus.Passed && (!ranTests || report.Totals.Total == 0),
            Reason = reason,
            ExitCode = exitCode,
            StartedAt = started,
            Duration = duration,
            OutputTail = output.ToString(),
            Notes = notes
        };
    }

    private static TestReport ReadReport(ValidationStep step, ValidationEcosystem ecosystem, string output)
    {
        if (step.ReportDirectory is not null && Directory.Exists(step.ReportDirectory) && step.Format != ValidationResultFormat.Output)
        {
            string pattern = step.Format == ValidationResultFormat.Trx ? "*.trx" : "*.xml";
            TestReport merged = TestReport.Empty;
            bool any = false;
            foreach (string file in Directory.EnumerateFiles(step.ReportDirectory, pattern, SearchOption.AllDirectories))
            {
                try
                {
                    string xml = File.ReadAllText(file);
                    merged = merged.Merge(step.Format == ValidationResultFormat.Trx ? TrxResultParser.Parse(xml) : JUnitResultParser.Parse(xml));
                    any = true;
                }
                catch (Exception ex) when (ex is System.Xml.XmlException or IOException)
                {
                    // A half-written report (killed run): fall back to the output below.
                }
            }

            if (any)
            {
                return merged;
            }
        }

        return OutputDiagnosticsParser.ParseTestOutput(ecosystem, output);
    }

    /// <summary>NuGet could not reach a package source for a package that is not stored on this PC.</summary>
    private static string? RestoreFailedReason(string output) =>
        output.Contains("error NU1301", StringComparison.Ordinal)
            ? "This project needs NuGet packages that are not stored on this PC, and they could not be downloaded. Connect to the internet once and run again; later runs work offline"
            : null;

    private static string? CouldNotRunReason(string output, ValidationStep step)
    {
        if (output.Contains("No module named pytest", StringComparison.Ordinal))
        {
            return $"pytest is not installed for {step.Executable}. Install it (pip install pytest), or set another command in Override.";
        }

        if (output.Contains("Missing script", StringComparison.OrdinalIgnoreCase))
        {
            return "package.json has no such script. Choose another command in Override.";
        }

        if (output.Contains("Cannot find module", StringComparison.Ordinal) && output.Contains("node_modules", StringComparison.Ordinal))
        {
            return "Dependencies are missing: run the package install in your project folder first (the sandbox copies node_modules, it never installs).";
        }

        return null;
    }

    private static TestFailure MapLocation(TestFailure failure, IIsolatedWorkspace workspace, string stepDirectory, SnippetProject? snippet)
    {
        if (failure.FilePath is null)
        {
            return failure;
        }

        string raw = failure.FilePath.Trim();
        if (raw.StartsWith("/_/", StringComparison.Ordinal))
        {
            raw = raw[3..]; // deterministic (CI) builds write /_/ for the repository root
        }

        string? full = null;
        try
        {
            if (Path.IsPathFullyQualified(raw))
            {
                full = raw;
            }
            else
            {
                string candidate = Path.GetFullPath(Path.Combine(stepDirectory, raw));
                full = File.Exists(candidate) ? candidate : FindUnique(workspace.RootPath, Path.GetFileName(raw));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
        }

        if (snippet is not null)
        {
            bool inSnippet = string.Equals(Path.GetFileName(full ?? raw), Path.GetFileName(snippet.SnippetRelativePath), StringComparison.OrdinalIgnoreCase);
            return inSnippet
                ? failure with { FilePath = null, Line = failure.Line is { } l ? Math.Max(1, l - snippet.LineOffset) : null }
                : failure with { FilePath = null, Line = null, Message = $"{failure.Message} ({Path.GetFileName(raw)}:{failure.Line})" };
        }

        return full is null ? failure : failure with { FilePath = workspace.MapToSource(full) };
    }

    private static string? FindUnique(string root, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string? found = null;
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        int visited = 0;
        while (stack.Count > 0 && visited++ < 3000)
        {
            (string dir, int depth) = stack.Pop();
            string candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                if (found is not null)
                {
                    return null; // ambiguous
                }

                found = candidate;
            }

            if (depth >= 6)
            {
                continue;
            }

            try
            {
                foreach (string child in Directory.EnumerateDirectories(dir))
                {
                    if (!ProjectDetector.IgnoredDirectoryNames.Contains(Path.GetFileName(child)))
                    {
                        stack.Push((child, depth + 1));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return found;
    }

    [GeneratedRegex(@"^\s*(\d+)\.\d+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SdkMajor();

    /// <summary>Keeps the newest characters of a long output.</summary>
    private sealed class TailBuffer(int capacity)
    {
        private readonly StringBuilder _text = new();
        private bool _cut;

        public void AppendLine(string line)
        {
            lock (_text)
            {
                _text.Append(line).Append('\n');
                if (_text.Length > capacity * 2)
                {
                    _text.Remove(0, _text.Length - capacity);
                    _cut = true;
                }
            }
        }

        public override string ToString()
        {
            lock (_text)
            {
                string text = _text.Length > capacity ? _text.ToString(_text.Length - capacity, capacity) : _text.ToString();
                return _cut || _text.Length > capacity ? "…(earlier output trimmed)\n" + text : text;
            }
        }
    }
}

/// <summary>An <see cref="IProgress{T}"/> that calls back on the reporting thread (keeps output in order).</summary>
public sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
