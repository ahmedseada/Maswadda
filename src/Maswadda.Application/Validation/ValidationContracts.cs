using Maswadda.Application.Workspaces;

namespace Maswadda.Application.Validation;

/// <summary>
/// Runs a project's real build and tests in an isolated workspace and parses the results. No model involved.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: align with J's ICodeTaskExecutor (task packet → executor). A task packet's target folder maps to
/// <see cref="ValidationRequest.FolderPath"/>, its generated code to <see cref="ValidationRequest.Overlays"/> (or
/// <see cref="ValidationRequest.SnippetCode"/> for a stand-alone snippet); the executor's "validate" step should call
/// <see cref="RunAsync"/>. Agent P's staged writer calls <see cref="RunInWorkspaceAsync"/> on its staging workspace.
/// </remarks>
public interface IValidationRunner
{
    /// <summary>Validates a folder or a snippet in a fresh isolated workspace that is removed afterwards.</summary>
    Task<ValidationResult> RunAsync(ValidationRequest request, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Runs the build and tests of an existing workspace (it is neither created nor removed here).</summary>
    Task<ValidationResult> RunInWorkspaceAsync(
        IIsolatedWorkspace workspace,
        ValidationRunOptions? options = null,
        IProgress<ValidationProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>The project and commands a folder would run with (read-only scan, for previews).</summary>
    ValidationPlan Preview(string folder, ValidationOverride? userOverride = null);
}

/// <summary>Options shared by folder, snippet and workspace runs.</summary>
public sealed record ValidationRunOptions
{
    /// <summary>The user's per-folder override (forced ecosystem or custom allowlisted command).</summary>
    public ValidationOverride? Override { get; init; }

    /// <summary>Time budget for the whole run; the step running when it passes is killed with its process tree.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>A file written into the workspace before running, e.g. a Code card's text onto the file it names.</summary>
public sealed record WorkspaceOverlayFile(string RelativePath, string Content);

/// <summary>What to validate: a folder (FolderShortcut card, pinned folder, task packet target) or a snippet.</summary>
public sealed record ValidationRequest
{
    public string? FolderPath { get; init; }
    public string? SnippetLanguage { get; init; }
    public string? SnippetCode { get; init; }
    public IReadOnlyList<WorkspaceOverlayFile> Overlays { get; init; } = [];
    public bool IncludeUncommittedChanges { get; init; } = true;
    public ValidationRunOptions Options { get; init; } = new();

    public bool IsSnippet => string.IsNullOrWhiteSpace(FolderPath);

    public string Display => IsSnippet ? $"{SnippetLanguage ?? "code"} snippet" : FolderPath!;

    public static ValidationRequest ForFolder(string folder, ValidationRunOptions? options = null) =>
        new() { FolderPath = folder, Options = options ?? new ValidationRunOptions() };

    public static ValidationRequest ForSnippet(string? language, string code, ValidationRunOptions? options = null) =>
        new() { SnippetLanguage = language, SnippetCode = code, Options = options ?? new ValidationRunOptions() };
}

/// <summary>A live output line and/or a stage change ("Preparing isolated copy", "Build: dotnet build …").</summary>
public sealed record ValidationProgress(string? Line, string? Stage = null);

/// <summary>A result stored with its card (badge) and the linked failure card, if any.</summary>
public sealed record StoredValidationResult(Guid ItemId, Guid BoardId, ValidationResult Result, Guid? ResultItemId);

/// <summary>Persists badges (one result per card, removed with the card) and per-folder overrides.</summary>
public interface IValidationResultRepository
{
    Task<IReadOnlyList<StoredValidationResult>> GetAllAsync(CancellationToken ct = default);

    Task<StoredValidationResult?> GetAsync(Guid itemId, CancellationToken ct = default);

    Task SaveAsync(StoredValidationResult result, CancellationToken ct = default);

    Task DeleteAsync(Guid itemId, CancellationToken ct = default);

    Task<ValidationOverride?> GetOverrideAsync(string folderPath, CancellationToken ct = default);

    Task SaveOverrideAsync(ValidationOverride value, CancellationToken ct = default);

    Task DeleteOverrideAsync(string folderPath, CancellationToken ct = default);
}
