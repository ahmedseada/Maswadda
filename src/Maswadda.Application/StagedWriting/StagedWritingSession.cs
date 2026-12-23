using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting.Diff;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Application.Models;

namespace Maswadda.Application.StagedWriting;

/// <summary>
/// UI-free core of the staged writer: stage an isolated copy, plan, write file by file, build the Claude Code review
/// bundle, re-diff, and apply to the real folder with conflict detection. Every method is one user action; nothing runs
/// on its own, and the real folder is written only by <see cref="ApplyAsync"/>.
/// </summary>
public sealed partial class StagedWritingSession
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".vscode", ".maswadda", "bin", "obj", "node_modules", "packages", "__pycache__", ".venv", "venv", "dist", "TestResults", "artifacts"
    };

    private readonly IIsolatedWorkspaceFactory _workspaces;
    private readonly ICodeCheckModelPort? _model;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<StagedFileEntry> _files = [];
    private readonly List<PlannedFileChange> _plan = [];
    private Dictionary<string, string?>? _reviewSnapshot;
    private StagingBaseline? _baseline;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StagedWritingSession(IIsolatedWorkspaceFactory workspaces, ICodeCheckModelPort? model, Func<DateTimeOffset>? clock = null)
    {
        _workspaces = workspaces ?? throw new ArgumentNullException(nameof(workspaces));
        _model = model;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The task (agent J's packet).</summary>
    public CodeTaskPacket Packet { get; set; } = new();

    /// <summary>Label of the staging copy's branch and workspace purpose, e.g. "staged" or "tests".</summary>
    public string StagingLabel { get; init; } = "staged";

    /// <summary>The Checker's findings for the task, when it ran (added to the review bundle as hints).</summary>
    public CheckerResult? Findings { get; set; }

    /// <summary>The staging copy (the shared isolated workspace, agent L's implementation).</summary>
    public IIsolatedWorkspace? Workspace { get; private set; }

    /// <summary>One line for the UI and the bundle, e.g. "git worktree on branch maswadda/staged-1a2b3c4d".</summary>
    public string WorkspaceDescription => Workspace switch
    {
        null => string.Empty,
        { Kind: IsolatedWorkspaceKind.GitWorktree, BranchName: { } branch } => $"git worktree on branch {branch}",
        { Kind: IsolatedWorkspaceKind.GitWorktree } => "temporary git worktree",
        _ => "temporary copy"
    };

    public IReadOnlyList<PlannedFileChange> Plan => _plan;

    public bool IsPlanApproved { get; private set; }

    public IReadOnlyList<StagedFileEntry> Files => _files;

    /// <summary>True after the review bundle was sent to Claude Code (changes after that are marked).</summary>
    public bool ReviewStarted => _reviewSnapshot is not null;

    /// <summary>The model that wrote the last file (for the bundle and the record card).</summary>
    public string? WrittenWith { get; private set; }

    /// <summary>Repository name shown in the bundle.</summary>
    public string RepositoryName => Workspace is null ? string.Empty : Path.GetFileName(Workspace.SourceFolder.TrimEnd('\\', '/'));

    // ---------------------------------------------------------------- staging

    public Task<IIsolatedWorkspace> StageAsync(string folder, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Locked(() => StageCoreAsync(folder, progress, ct), ct);

    private async Task<IIsolatedWorkspace> StageCoreAsync(string folder, IProgress<string>? progress, CancellationToken ct)
    {
        if (Workspace is not null)
        {
            throw new InvalidOperationException("A staging copy already exists for this session.");
        }

        string slug = Slug(Packet.Goal.Split('\n')[0]);
        var options = new IsolatedWorkspaceOptions
        {
            BranchName = CommandAllowlist.WorkspaceBranchPrefix + StagingLabel + "-" + Guid.NewGuid().ToString("N")[..8] + (slug.Length > 0 ? "-" + slug : string.Empty),
            DeleteBranchOnDispose = true,
            IncludeUncommittedChanges = true,
            Purpose = StagingLabel == "staged" ? "staged-writer" : StagingLabel
        };
        IIsolatedWorkspace workspace = await _workspaces.CreateFromFolderAsync(folder, options, progress, ct).ConfigureAwait(false);
        Workspace = workspace;
        _baseline = new StagingBaseline(workspace, DateTime.UtcNow);
        return workspace;
    }

    /// <summary>Removes the staging copy (discard, or clean up after apply). The real folder is not touched.</summary>
    public Task DiscardAsync(CancellationToken ct = default) => Locked(() => DiscardCoreAsync(ct), ct);

    private async Task DiscardCoreAsync(CancellationToken ct)
    {
        if (Workspace is null)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();
        IIsolatedWorkspace workspace = Workspace;
        Workspace = null;
        _baseline = null;
        await workspace.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Repository paths for the plan prompt (build output and tool folders skipped), at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<string> ListRepositoryFiles(string root, int max = 2000)
    {
        var results = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0 && results.Count < max)
        {
            string directory = queue.Dequeue();
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    results.Add(ToRelative(root, file));
                    if (results.Count >= max)
                    {
                        break;
                    }
                }

                foreach (string sub in Directory.EnumerateDirectories(directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (!SkippedFolders.Contains(Path.GetFileName(sub)))
                    {
                        queue.Enqueue(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable folders.
            }
        }

        return results;
    }

    // ---------------------------------------------------------------- plan

    /// <summary>Plan steps whose action does not match <paramref name="root"/> are corrected (modify a missing file becomes create).</summary>
    public static IReadOnlyList<PlannedFileChange> FixActions(IReadOnlyList<PlannedFileChange> plan, string root)
    {
        return plan.Select(step =>
        {
            bool exists = File.Exists(ResolveInside(root, step.RelativePath));
            return step.Action switch
            {
                PlannedChangeAction.Modify when !exists => step with { Action = PlannedChangeAction.Create },
                PlannedChangeAction.Create when exists => step with { Action = PlannedChangeAction.Modify },
                _ => step
            };
        }).ToList();
    }

    /// <summary>
    /// Approves the (possibly edited) plan: the steps become the per-file list. Returns problems that kept steps out
    /// (unsafe paths, deleting a file that does not exist); an empty list means every step was accepted.
    /// </summary>
    public Task<IReadOnlyList<string>> ApprovePlanAsync(IReadOnlyList<PlannedFileChange> plan, CancellationToken ct = default) =>
        Locked(() => ApprovePlanCoreAsync(plan, ct), ct);

    private async Task<IReadOnlyList<string>> ApprovePlanCoreAsync(IReadOnlyList<PlannedFileChange> plan, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        var problems = new List<string>();
        var accepted = new List<PlannedFileChange>();
        foreach (PlannedFileChange step in plan)
        {
            string? path = StagedPlanParser.NormalizePath(step.RelativePath);
            if (path is null)
            {
                problems.Add($"\"{step.RelativePath}\" is not a safe path inside the repository.");
                continue;
            }

            if (accepted.Any(a => a.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            bool exists = File.Exists(ResolveInside(workspace.RootPath, path));
            if (step.Action == PlannedChangeAction.Delete && !exists)
            {
                problems.Add($"{path}: cannot delete a file that does not exist.");
                continue;
            }

            accepted.Add(step with { RelativePath = path });
        }

        _plan.Clear();
        _plan.AddRange(accepted);
        foreach (PlannedFileChange step in accepted)
        {
            StagedFileEntry? entry = Find(step.RelativePath);
            if (entry is null)
            {
                _files.Add(new StagedFileEntry(step.RelativePath, step.Action, step.Reason, inPlan: true));
            }
            else
            {
                entry.Action = step.Action;
                entry.Reason = step.Reason;
                entry.InPlan = true;
            }
        }

        // Remember each planned file's original now, before anyone changes it (the merge base for Apply).
        foreach (PlannedFileChange step in accepted)
        {
            await Baseline.KeepAsync(step.RelativePath, ct).ConfigureAwait(false);
        }

        // Steps removed from the plan before anything was written leave the list.
        _files.RemoveAll(f => f.Status == StagedFileStatus.Planned && !accepted.Any(a => a.RelativePath.Equals(f.RelativePath, StringComparison.OrdinalIgnoreCase)));
        IsPlanApproved = true;
        return problems;
    }

    // ---------------------------------------------------------------- per-file writing

    /// <summary>
    /// Writes one planned file into the staging copy: the model writes create/modify steps (a delete step needs no model).
    /// <paramref name="tier"/> may be null only for delete steps.
    /// </summary>
    public Task<AiResult<string>> WriteFileAsync(string relativePath, AiModelTier? tier, string? extraInstruction = null, CancellationToken ct = default) =>
        Locked(() => WriteFileCoreAsync(relativePath, tier, extraInstruction, ct), ct);

    private async Task<AiResult<string>> WriteFileCoreAsync(string relativePath, AiModelTier? tier, string? extraInstruction, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        StagedFileEntry entry = Find(relativePath) ?? throw new InvalidOperationException($"{relativePath} is not in the plan.");
        string fullPath = ResolveInside(workspace.RootPath, entry.RelativePath);
        await Baseline.KeepAsync(entry.RelativePath, ct).ConfigureAwait(false);

        if (entry.Action == PlannedChangeAction.Delete)
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            entry.Status = StagedFileStatus.Written;
            entry.Message = "Deleted in the staging copy.";
            return AiResult<string>.Ok(string.Empty);
        }

        if (tier is null || _model is null)
        {
            return AiResult<string>.Fail("No local model is set up: skip this step and let Claude Code write the file in the review step.");
        }

        byte[]? baseBytes = (await Baseline.ReadAsync(entry.RelativePath, null, ct).ConfigureAwait(false)).Bytes;
        if (FileBytes.LooksBinary(baseBytes))
        {
            entry.Status = StagedFileStatus.Failed;
            entry.Message = "Binary file: the model cannot write it.";
            return AiResult<string>.Fail(entry.Message);
        }

        byte[]? stagedBytes = await FileBytes.ReadOrNullAsync(fullPath, ct).ConfigureAwait(false);
        string? current = stagedBytes is null ? null : FileBytes.Decode(stagedBytes);
        if (current is { Length: > StagedWriterPrompts.MaxFileCharsForModel })
        {
            entry.Status = StagedFileStatus.Failed;
            entry.Message = $"Too large for the local model ({current.Length:N0} characters; it can rewrite up to {StagedWriterPrompts.MaxFileCharsForModel:N0}). Edit it yourself or let Claude Code change it.";
            return AiResult<string>.Fail(entry.Message);
        }

        StagedFileStatus previousStatus = entry.Status;
        string? previousMessage = entry.Message;
        entry.Status = StagedFileStatus.Writing;
        entry.Message = null;
        PlannedFileChange step = new(entry.RelativePath, entry.Action, entry.Reason);
        (string system, string user) = StagedWriterPrompts.WriteFile(Packet, _plan, step, current, extraInstruction);
        AiResult<CodeModelReply> reply;
        try
        {
            // Purpose WriteCode: the adapter picks an instruct coder or a chat model of the tier (base coders echo prompts).
            reply = await _model.GenerateAsync(new CodeModelRequest(tier.Value, CodeModelPurpose.WriteCode, system, user, MaxTokens: 2048, Temperature: 0.1f), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            entry.Status = previousStatus;
            entry.Message = previousMessage is null ? "Writing was cancelled." : previousMessage;
            throw;
        }

        if (!reply.IsSuccess || reply.Value is null || string.IsNullOrWhiteSpace(reply.Value.Text))
        {
            entry.Status = StagedFileStatus.Failed;
            entry.Message = reply.Message ?? "The model returned nothing.";
            return AiResult<string>.Fail(entry.Message);
        }

        string code = StagedWriterPrompts.ExtractCode(reply.Value.Text);
        if (string.IsNullOrWhiteSpace(code))
        {
            entry.Status = StagedFileStatus.Failed;
            entry.Message = "The model's reply had no code.";
            return AiResult<string>.Fail(entry.Message);
        }

        await WriteStagedTextAsync(workspace, entry.RelativePath, code, stagedBytes ?? baseBytes, ct).ConfigureAwait(false);
        entry.Status = StagedFileStatus.Written;
        entry.Message = $"Written by {reply.Value.ModelName}.";
        WrittenWith = reply.Value.ModelName;
        return AiResult<string>.Ok(code);
    }

    /// <summary>
    /// Writes text an executor generated itself (e.g. the test writer's tests) into the staging copy, keeping the
    /// file's line-break style and BOM, and marks the file written by <paramref name="writtenWith"/>.
    /// </summary>
    public Task WriteGeneratedAsync(string relativePath, string content, string writtenWith, CancellationToken ct = default) =>
        Locked(() => WriteGeneratedCoreAsync(relativePath, content, writtenWith, ct), ct);

    private async Task WriteGeneratedCoreAsync(string relativePath, string content, string writtenWith, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        StagedFileEntry entry = FindOrAdd(relativePath);
        string fullPath = ResolveInside(workspace.RootPath, entry.RelativePath);
        await Baseline.KeepAsync(entry.RelativePath, ct).ConfigureAwait(false);
        byte[]? existing = await FileBytes.ReadOrNullAsync(fullPath, ct).ConfigureAwait(false)
            ?? (await Baseline.ReadAsync(entry.RelativePath, null, ct).ConfigureAwait(false)).Bytes;
        await WriteStagedTextAsync(workspace, entry.RelativePath, content, existing, ct).ConfigureAwait(false);
        entry.Status = StagedFileStatus.Written;
        entry.Message = $"Written by {writtenWith}.";
        WrittenWith = writtenWith;
    }

    public void Approve(string relativePath)
    {
        StagedFileEntry entry = FindOrAdd(relativePath);
        entry.Status = StagedFileStatus.Approved;
        entry.Message = null;
    }

    /// <summary>Puts the original back into the staging copy (or removes a new file) and marks the file rejected.</summary>
    public Task RejectAsync(string relativePath, CancellationToken ct = default) => Locked(() => RejectCoreAsync(relativePath, ct), ct);

    private async Task RejectCoreAsync(string relativePath, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        StagedFileEntry entry = FindOrAdd(relativePath);
        string fullPath = ResolveInside(workspace.RootPath, entry.RelativePath);
        BaseContent original = await Baseline.ReadAsync(entry.RelativePath, null, ct).ConfigureAwait(false);
        byte[]? baseBytes = original.IsKnown
            ? original.Bytes
            : await FileBytes.ReadOrNullAsync(ResolveInside(workspace.SourceFolder, entry.RelativePath), ct).ConfigureAwait(false);
        if (baseBytes is null)
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        else
        {
            await FileBytes.WriteAtomicAsync(fullPath, baseBytes, ct).ConfigureAwait(false);
        }

        entry.Status = StagedFileStatus.Rejected;
        entry.Message = original.IsKnown
            ? "Rejected: the staging copy holds the original again."
            : "Rejected: the original was not kept, so your folder's current version was put back.";
    }

    /// <summary>Saves the user's own edit of a file into the staging copy.</summary>
    public Task SaveEditAsync(string relativePath, string content, CancellationToken ct = default) => Locked(() => SaveEditCoreAsync(relativePath, content, ct), ct);

    private async Task SaveEditCoreAsync(string relativePath, string content, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        StagedFileEntry entry = FindOrAdd(relativePath);
        string fullPath = ResolveInside(workspace.RootPath, entry.RelativePath);
        await Baseline.KeepAsync(entry.RelativePath, ct).ConfigureAwait(false);
        byte[]? existing = await FileBytes.ReadOrNullAsync(fullPath, ct).ConfigureAwait(false)
            ?? (await Baseline.ReadAsync(entry.RelativePath, null, ct).ConfigureAwait(false)).Bytes;
        await WriteStagedTextAsync(workspace, entry.RelativePath, content, existing, ct).ConfigureAwait(false);
        if (entry.Action == PlannedChangeAction.Delete)
        {
            entry.Action = existing is null ? PlannedChangeAction.Create : PlannedChangeAction.Modify;
        }

        entry.Status = StagedFileStatus.Edited;
        entry.Message = "Edited by you.";
    }

    /// <summary>Sets a staged file to <paramref name="content"/> (null deletes it), keeping its line-break style and BOM.</summary>
    public Task RestoreAsync(string relativePath, string? content, CancellationToken ct = default) => Locked(() => RestoreCoreAsync(relativePath, content, ct), ct);

    private async Task RestoreCoreAsync(string relativePath, string? content, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        string fullPath = ResolveInside(workspace.RootPath, relativePath);
        await Baseline.KeepAsync(relativePath, ct).ConfigureAwait(false);
        if (content is null)
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            return;
        }

        byte[]? existing = await FileBytes.ReadOrNullAsync(fullPath, ct).ConfigureAwait(false)
            ?? (await Baseline.ReadAsync(relativePath, null, ct).ConfigureAwait(false)).Bytes;
        await WriteStagedTextAsync(workspace, relativePath, content, existing, ct).ConfigureAwait(false);
    }

    /// <summary>A file's text when the review was sent to Claude Code (<paramref name="fallback"/> when it was untouched then).</summary>
    public string? TextBeforeReview(string relativePath, string? fallback) =>
        _reviewSnapshot is not null && _reviewSnapshot.TryGetValue(relativePath.Replace('\\', '/'), out string? text) ? text : fallback;

    /// <summary>The staged text of a file (null when it does not exist or is binary).</summary>
    public Task<string?> ReadStagedTextAsync(string relativePath, CancellationToken ct = default) => Locked(() => ReadStagedTextCoreAsync(relativePath, ct), ct);

    private async Task<string?> ReadStagedTextCoreAsync(string relativePath, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        byte[]? bytes = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.RootPath, relativePath), ct).ConfigureAwait(false);
        return bytes is null || FileBytes.LooksBinary(bytes) ? null : FileBytes.Decode(bytes);
    }

    // ---------------------------------------------------------------- diffs

    /// <summary>Every file whose staged content differs from the original, with its full diff. Files that changed but are not in the plan are added to <see cref="Files"/>.</summary>
    public Task<IReadOnlyList<StagedFileDiff>> ComputeDiffsAsync(CancellationToken ct = default) => Locked(() => ComputeDiffsCoreAsync(ct), ct);

    private async Task<IReadOnlyList<StagedFileDiff>> ComputeDiffsCoreAsync(CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        Dictionary<string, WorkspaceChangeKind> changes = await GetChangesAsync(workspace, ct).ConfigureAwait(false);
        var candidates = new SortedSet<string>(changes.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (StagedFileEntry entry in _files)
        {
            candidates.Add(entry.RelativePath);
        }

        var diffs = new List<StagedFileDiff>();
        foreach (string path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (IsInternalPath(path))
            {
                continue;
            }

            BaseContent original = await Baseline.ReadAsync(path, changes.TryGetValue(path, out WorkspaceChangeKind kind) ? kind : null, ct).ConfigureAwait(false);
            byte[]? stagedBytes = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.RootPath, path), ct).ConfigureAwait(false);
            byte[]? baseBytes = original.IsKnown
                ? original.Bytes
                : await FileBytes.ReadOrNullAsync(ResolveInside(workspace.SourceFolder, path), ct).ConfigureAwait(false);
            if (FileBytes.SameContent(baseBytes, stagedBytes))
            {
                continue;
            }

            StagedFileEntry? entry = Find(path);
            if (entry is null)
            {
                entry = new StagedFileEntry(path, stagedBytes is null ? PlannedChangeAction.Delete : baseBytes is null ? PlannedChangeAction.Create : PlannedChangeAction.Modify, string.Empty, inPlan: false)
                {
                    Status = StagedFileStatus.Written,
                    Message = ReviewStarted ? "Changed in the staging copy (not in the plan)." : "Changed in the staging copy outside the plan."
                };
                _files.Add(entry);
            }
            else if (entry.Status is StagedFileStatus.Planned or StagedFileStatus.Rejected or StagedFileStatus.Failed)
            {
                entry.Status = StagedFileStatus.Written;
                entry.Message = "Changed in the staging copy.";
            }

            diffs.Add(BuildDiff(path, baseBytes, stagedBytes, entry.InPlan, original.IsKnown));
        }

        return diffs;
    }

    private StagedFileDiff BuildDiff(string path, byte[]? baseBytes, byte[]? stagedBytes, bool inPlan, bool originalKept)
    {
        StagedChangeKind kind = baseBytes is null ? StagedChangeKind.Added : stagedBytes is null ? StagedChangeKind.Deleted : StagedChangeKind.Modified;
        bool binary = FileBytes.LooksBinary(baseBytes) || FileBytes.LooksBinary(stagedBytes)
            || (baseBytes?.Length ?? 0) > FileBytes.MaxDiffBytes || (stagedBytes?.Length ?? 0) > FileBytes.MaxDiffBytes;
        string? baseText = binary || baseBytes is null ? null : FileBytes.Decode(baseBytes);
        string? stagedText = binary || stagedBytes is null ? null : FileBytes.Decode(stagedBytes);
        string unified = binary ? string.Empty : UnifiedDiffWriter.Write(path, baseText, stagedText);
        (int added, int removed) = binary ? (0, 0) : UnifiedDiffWriter.CountChanges(unified);
        string? credential = CredentialFileDetector.Detect(path, stagedText ?? baseText);

        bool changedSinceReview = false;
        IReadOnlySet<int> reviewLines = new HashSet<int>();
        if (_reviewSnapshot is not null)
        {
            string? before = _reviewSnapshot.TryGetValue(path, out string? snap) ? snap : BaseSnapshotMarker(baseText, baseBytes);
            string? nowText = stagedBytes is null ? null : binary ? FileBytes.Fingerprint(stagedBytes) : stagedText;
            changedSinceReview = !string.Equals(before, nowText, StringComparison.Ordinal);
            if (changedSinceReview && !binary && stagedText is not null)
            {
                reviewLines = ChangedLines(before, stagedText);
            }
        }

        return new StagedFileDiff(path, kind, baseText, stagedText, binary, unified, added, removed, credential, inPlan, changedSinceReview, reviewLines, originalKept);
    }

    private static string? BaseSnapshotMarker(string? baseText, byte[]? baseBytes) =>
        baseBytes is null ? null : baseText ?? FileBytes.Fingerprint(baseBytes);

    /// <summary>1-based line numbers of <paramref name="after"/> that are new or changed relative to <paramref name="before"/>.</summary>
    public static IReadOnlySet<int> ChangedLines(string? before, string after)
    {
        SplitText from = TextLines.Split(before);
        SplitText to = TextLines.Split(after);
        var lines = new HashSet<int>();
        foreach (LineHunk hunk in TextLines.Diff(from.Lines, to.Lines))
        {
            for (int i = hunk.OtherStart; i < hunk.OtherEnd; i++)
            {
                lines.Add(i + 1);
            }
        }

        return lines;
    }

    // ---------------------------------------------------------------- Claude Code review

    /// <summary>Writes <c>.maswadda/review.md</c> into the staging copy and returns it with the prompt to type.</summary>
    public Task<ReviewBundleResult> WriteReviewBundleAsync(string? testResults = null, CancellationToken ct = default) =>
        Locked(() => WriteReviewBundleCoreAsync(testResults, ct), ct);

    private async Task<ReviewBundleResult> WriteReviewBundleCoreAsync(string? testResults, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        IReadOnlyList<StagedFileDiff> diffs = await ComputeDiffsCoreAsync(ct).ConfigureAwait(false);
        var warnings = new List<string>();
        var files = new List<ReviewBundleFile>();
        foreach (StagedFileDiff diff in diffs)
        {
            if (diff.CredentialReason is not null)
            {
                warnings.Add($"{diff.RelativePath}: content left out of the bundle ({diff.CredentialReason}).");
            }

            string? planReason = _plan.FirstOrDefault(p => p.RelativePath.Equals(diff.RelativePath, StringComparison.OrdinalIgnoreCase))?.Reason;
            files.Add(new ReviewBundleFile(
                diff.RelativePath,
                diff.KindLabel,
                diff.CredentialReason is null && !diff.IsBinary ? diff.UnifiedDiff : null,
                diff.CredentialReason,
                diff.IsBinary,
                planReason));
        }

        string markdown = ReviewBundleBuilder.Build(new ReviewBundleInput(
            Packet,
            Findings,
            _plan,
            files,
            RepositoryName,
            WorkspaceDescription,
            _clock(),
            WrittenWith is null ? null : $"a small local model ({WrittenWith})",
            testResults));

        string bundlePath = ResolveInside(workspace.RootPath, ReviewBundleBuilder.BundleRelativePath);
        await FileBytes.WriteAtomicAsync(bundlePath, Encoding.UTF8.GetBytes(markdown), ct).ConfigureAwait(false);
        return new ReviewBundleResult(bundlePath, markdown, ClaudeReviewPrompt.Build(), warnings, files.Count);
    }

    /// <summary>Remembers the staged content now, so later changes (by Claude Code) can be marked.</summary>
    public Task MarkReviewStartedAsync(CancellationToken ct = default) => Locked(() => MarkReviewStartedCoreAsync(ct), ct);

    private async Task MarkReviewStartedCoreAsync(CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        IReadOnlyList<StagedFileDiff> diffs = await ComputeDiffsCoreAsync(ct).ConfigureAwait(false);
        var snapshot = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (StagedFileDiff diff in diffs)
        {
            if (diff.Kind == StagedChangeKind.Deleted)
            {
                snapshot[diff.RelativePath] = null;
            }
            else if (diff.IsBinary)
            {
                byte[]? bytes = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.RootPath, diff.RelativePath), ct).ConfigureAwait(false);
                snapshot[diff.RelativePath] = FileBytes.Fingerprint(bytes);
            }
            else
            {
                snapshot[diff.RelativePath] = diff.StagedText;
            }
        }

        _reviewSnapshot = snapshot;
    }

    // ---------------------------------------------------------------- apply

    /// <summary>Compares each file's original, staged and current real content and says what applying would do. Writes nothing.</summary>
    public Task<IReadOnlyList<ApplyCheck>> CheckApplyAsync(IEnumerable<string> relativePaths, CancellationToken ct = default) =>
        Locked(() => CheckApplyCoreAsync(relativePaths, ct), ct);

    private async Task<IReadOnlyList<ApplyCheck>> CheckApplyCoreAsync(IEnumerable<string> relativePaths, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        Dictionary<string, WorkspaceChangeKind> changes = await GetChangesAsync(workspace, ct).ConfigureAwait(false);
        var checks = new List<ApplyCheck>();
        foreach (string path in relativePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (IsInternalPath(path))
            {
                continue;
            }

            BaseContent original = await Baseline.ReadAsync(path, changes.TryGetValue(path, out WorkspaceChangeKind kind) ? kind : null, ct).ConfigureAwait(false);
            byte[]? staged = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.RootPath, path), ct).ConfigureAwait(false);
            byte[]? current = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.SourceFolder, path), ct).ConfigureAwait(false);
            checks.Add(original.IsKnown ? Check(path, original.Bytes, staged, current) : CheckWithoutOriginal(path, staged, current));
        }

        return checks;
    }

    /// <summary>Both sides changed a file whose original was not kept: never merged silently.</summary>
    private static ApplyCheck CheckWithoutOriginal(string path, byte[]? staged, byte[]? current)
    {
        StagedChangeKind kind = staged is null ? StagedChangeKind.Deleted : current is null ? StagedChangeKind.Added : StagedChangeKind.Modified;
        string fingerprint = FileBytes.Fingerprint(current);
        bool bom = FileBytes.HasUtf8Bom(current);
        string? credential = CredentialFileDetector.Detect(path, staged is null || FileBytes.LooksBinary(staged) ? null : FileBytes.Decode(staged));
        if (FileBytes.SameContent(current, staged))
        {
            return new ApplyCheck(path, kind, ApplyState.AlreadyApplied, "Your folder already has this change.", null, 0, fingerprint, credential, bom);
        }

        string? merged = staged is null || current is null || FileBytes.LooksBinary(staged) || FileBytes.LooksBinary(current)
            ? null
            : ThreeWayTextMerge.Merge(null, FileBytes.Decode(staged), FileBytes.Decode(current)).MergedText;
        return new ApplyCheck(path, kind, ApplyState.Conflict,
            "Changed in your folder and in staging, and the original was not kept, so it cannot be merged automatically.",
            merged, 1, fingerprint, credential, bom);
    }

    private static ApplyCheck Check(string path, byte[]? baseBytes, byte[]? staged, byte[]? current)
    {
        StagedChangeKind kind = baseBytes is null ? StagedChangeKind.Added : staged is null ? StagedChangeKind.Deleted : StagedChangeKind.Modified;
        string fingerprint = FileBytes.Fingerprint(current);
        bool bom = FileBytes.HasUtf8Bom(current);
        string? credential = CredentialFileDetector.Detect(path, staged is null || FileBytes.LooksBinary(staged) ? null : FileBytes.Decode(staged));

        ApplyCheck Make(ApplyState state, string message, string? merged = null, int conflicts = 0) =>
            new(path, kind, state, message, merged, conflicts, fingerprint, credential, bom);

        if (FileBytes.SameContent(staged, baseBytes))
        {
            return Make(ApplyState.NothingToApply, "Same as the original: nothing to apply.");
        }

        if (FileBytes.SameContent(current, staged))
        {
            return Make(ApplyState.AlreadyApplied, "Your folder already has this change.");
        }

        if (FileBytes.SameContent(current, baseBytes))
        {
            string message = kind switch
            {
                StagedChangeKind.Added => "New file: will be created.",
                StagedChangeKind.Deleted => "Will be deleted from your folder.",
                _ => "Unchanged in your folder since staging: the staged version will replace it."
            };
            return Make(ApplyState.Clean, message);
        }

        // Only the line-break style differs (e.g. git's autocrlf wrote the staging checkout differently): not a real change.
        if (current is not null && baseBytes is not null && staged is not null
            && !FileBytes.LooksBinary(current) && !FileBytes.LooksBinary(baseBytes) && !FileBytes.LooksBinary(staged)
            && TextLines.SameIgnoringLineBreakStyle(FileBytes.Decode(current), FileBytes.Decode(baseBytes)))
        {
            SplitText stagedLines = TextLines.Split(FileBytes.Decode(staged));
            string converted = TextLines.Join(stagedLines.Lines, TextLines.DetectEol(FileBytes.Decode(current)), stagedLines.EndsWithNewline);
            return Make(ApplyState.Clean, "Unchanged in your folder since staging: the staged version will replace it, keeping your line endings.", converted);
        }

        // The real file changed since staging.
        if (staged is null)
        {
            return Make(ApplyState.Conflict, "Deleted in staging, but changed in your folder since staging.");
        }

        if (current is null)
        {
            return Make(ApplyState.Conflict, baseBytes is null
                ? "Conflict: unexpected state."
                : "Changed in staging, but deleted from your folder since staging.");
        }

        if (FileBytes.LooksBinary(baseBytes) || FileBytes.LooksBinary(staged) || FileBytes.LooksBinary(current))
        {
            return Make(ApplyState.Conflict, "Binary file changed in your folder since staging: it cannot be merged.");
        }

        ThreeWayMergeResult merge = ThreeWayTextMerge.Merge(
            baseBytes is null ? null : FileBytes.Decode(baseBytes),
            FileBytes.Decode(staged),
            FileBytes.Decode(current));
        if (merge.IsClean)
        {
            return Make(ApplyState.MergedCleanly, baseBytes is null
                ? "A file with this name appeared in your folder since staging; both versions merge without overlap."
                : "Changed in your folder since staging; both changes merge without overlap.", merge.MergedText);
        }

        return Make(
            ApplyState.Conflict,
            $"Changed in your folder since staging; {merge.ConflictCount} region{(merge.ConflictCount == 1 ? "" : "s")} clash with the staged change.",
            merge.MergedText,
            merge.ConflictCount);
    }

    /// <summary>
    /// Writes the user's decisions into the real folder. A file is skipped (not overwritten) if it changed again after it
    /// was checked; conflicts are only written when the user explicitly chose how.
    /// </summary>
    public Task<IReadOnlyList<ApplyOutcome>> ApplyAsync(IEnumerable<ApplyDecision> decisions, CancellationToken ct = default) =>
        Locked(() => ApplyCoreAsync(decisions, ct), ct);

    private async Task<IReadOnlyList<ApplyOutcome>> ApplyCoreAsync(IEnumerable<ApplyDecision> decisions, CancellationToken ct)
    {
        IIsolatedWorkspace workspace = RequireWorkspace();
        var outcomes = new List<ApplyOutcome>();
        foreach (ApplyDecision decision in decisions)
        {
            ct.ThrowIfCancellationRequested();
            ApplyCheck check = decision.Check;
            string path = check.RelativePath;
            if (decision.Choice == ApplyChoice.Skip || !check.NeedsWrite || IsInternalPath(path))
            {
                outcomes.Add(new ApplyOutcome(path, false, decision.Choice == ApplyChoice.Skip ? "Skipped." : check.Message));
                continue;
            }

            string target = ResolveInside(workspace.SourceFolder, path);
            byte[]? current = await FileBytes.ReadOrNullAsync(target, ct).ConfigureAwait(false);
            if (FileBytes.Fingerprint(current) != check.CurrentFingerprint)
            {
                outcomes.Add(new ApplyOutcome(path, false, "Changed again in your folder after the check: not written. Check again."));
                continue;
            }

            try
            {
                switch (check.State, decision.Choice)
                {
                    case (ApplyState.Clean, ApplyChoice.Apply) when check.MergedText is not null:
                        await FileBytes.WriteAtomicAsync(target, FileBytes.Encode(check.MergedText, check.CurrentUsesBom), ct).ConfigureAwait(false);
                        outcomes.Add(new ApplyOutcome(path, true, "Applied (your line endings kept)."));
                        break;

                    case (ApplyState.Clean, ApplyChoice.Apply):
                    case (ApplyState.Conflict, ApplyChoice.OverwriteWithStaged):
                        byte[]? staged = await FileBytes.ReadOrNullAsync(ResolveInside(workspace.RootPath, path), ct).ConfigureAwait(false);
                        if (staged is null)
                        {
                            if (File.Exists(target))
                            {
                                File.Delete(target);
                            }

                            outcomes.Add(new ApplyOutcome(path, true, "Deleted."));
                        }
                        else
                        {
                            await FileBytes.WriteAtomicAsync(target, staged, ct).ConfigureAwait(false);
                            outcomes.Add(new ApplyOutcome(path, true, check.State == ApplyState.Conflict ? "Overwritten with the staged version." : "Applied."));
                        }

                        break;

                    case (ApplyState.MergedCleanly, ApplyChoice.Apply) when check.MergedText is not null:
                        await FileBytes.WriteAtomicAsync(target, FileBytes.Encode(check.MergedText, check.CurrentUsesBom), ct).ConfigureAwait(false);
                        outcomes.Add(new ApplyOutcome(path, true, "Merged with your changes and applied."));
                        break;

                    case (ApplyState.Conflict, ApplyChoice.WriteWithConflictMarkers) when check.MergedText is not null:
                        await FileBytes.WriteAtomicAsync(target, FileBytes.Encode(check.MergedText, check.CurrentUsesBom), ct).ConfigureAwait(false);
                        outcomes.Add(new ApplyOutcome(path, true, $"Written with {check.ConflictCount} conflict marker block(s) to resolve."));
                        break;

                    default:
                        outcomes.Add(new ApplyOutcome(path, false, check.State == ApplyState.Conflict
                            ? "Conflict: choose to overwrite or to write conflict markers; not written."
                            : "Not written."));
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                outcomes.Add(new ApplyOutcome(path, false, "Could not write: " + ex.Message));
            }
        }

        return outcomes;
    }

    // ---------------------------------------------------------------- record

    /// <summary>Markdown for the record card left on the pad after apply or discard.</summary>
    public string BuildRecordMarkdown(IReadOnlyList<StagedFileDiff> diffs, IReadOnlyList<ApplyOutcome> outcomes, string summary, int maxDiffChars = 60_000)
    {
        var md = new StringBuilder();
        md.Append("# Staged change: ").AppendLine(string.IsNullOrWhiteSpace(Packet.Goal) ? "untitled task" : Packet.Goal.Trim().Split('\n')[0]);
        md.AppendLine();
        md.Append(summary.Trim()).Append(" · ").AppendLine(_clock().ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (Workspace is not null)
        {
            md.Append("Folder: `").Append(Workspace.SourceFolder).AppendLine("`");
        }

        md.AppendLine();
        md.AppendLine("## Task");
        md.AppendLine(string.IsNullOrWhiteSpace(Packet.Goal) ? "(no goal written)" : Packet.Goal.Trim());
        if (Packet.AcceptanceCriteria.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Acceptance criteria");
            foreach (string criterion in Packet.AcceptanceCriteria)
            {
                md.Append("- ").AppendLine(criterion.Trim());
            }
        }

        if (_plan.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Plan");
            foreach (PlannedFileChange step in _plan)
            {
                md.Append("- ").Append(step.Action.ToString().ToLowerInvariant()).Append(" `").Append(step.RelativePath).Append('`');
                if (!string.IsNullOrWhiteSpace(step.Reason))
                {
                    md.Append(": ").Append(step.Reason.Trim());
                }

                md.AppendLine();
            }
        }

        md.AppendLine();
        md.AppendLine("## Files");
        if (outcomes.Count == 0)
        {
            md.AppendLine("Nothing was applied.");
        }

        foreach (ApplyOutcome outcome in outcomes)
        {
            md.Append(outcome.Applied ? "- [x] `" : "- [ ] `").Append(outcome.RelativePath).Append("`: ").AppendLine(outcome.Message);
        }

        md.AppendLine();
        md.AppendLine("## Diffs");
        int used = 0;
        foreach (StagedFileDiff diff in diffs)
        {
            md.AppendLine();
            md.Append("### `").Append(diff.RelativePath).Append("` (").Append(diff.KindLabel).AppendLine(")");
            if (diff.CredentialReason is not null)
            {
                md.AppendLine("Content not recorded (looks like credentials).");
                continue;
            }

            if (diff.IsBinary || string.IsNullOrEmpty(diff.UnifiedDiff))
            {
                md.AppendLine("Binary or empty change.");
                continue;
            }

            if (used + diff.UnifiedDiff.Length > maxDiffChars)
            {
                md.AppendLine($"Diff not recorded (record limit reached): +{diff.Added} −{diff.Removed}.");
                continue;
            }

            used += diff.UnifiedDiff.Length;
            string fence = StagedWriterPrompts.Fence(diff.UnifiedDiff);
            md.Append(fence).AppendLine("diff").Append(diff.UnifiedDiff.TrimEnd('\n')).AppendLine().AppendLine(fence);
        }

        return md.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>True for Maswadda's own files in the staging copy (<c>.maswadda/</c>) and git internals.</summary>
    public static bool IsInternalPath(string relativePath)
    {
        string normalized = relativePath.Replace('\\', '/');
        return normalized.StartsWith(ReviewBundleBuilder.FolderName + "/", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(ReviewBundleBuilder.FolderName, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(".git", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The full path of <paramref name="relativePath"/> under <paramref name="root"/>; throws if it would leave the root.</summary>
    public static string ResolveInside(string root, string relativePath)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"\"{relativePath}\" is outside {fullRoot}.");
        }

        return full;
    }

    public static string ToRelative(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private IIsolatedWorkspace RequireWorkspace() =>
        Workspace ?? throw new InvalidOperationException("Create the staging copy first.");

    /// <summary>One operation at a time: the UI's diff refresh and the executor's steps share this session.</summary>
    private async Task<T> Locked<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task Locked(Func<Task> work, CancellationToken ct) => Locked(async () =>
    {
        await work().ConfigureAwait(false);
        return true;
    }, ct);

    private StagingBaseline Baseline =>
        _baseline ?? throw new InvalidOperationException("Create the staging copy first.");

    /// <summary>The workspace's changed files, keyed by '/'-separated relative path.</summary>
    private static async Task<Dictionary<string, WorkspaceChangeKind>> GetChangesAsync(IIsolatedWorkspace workspace, CancellationToken ct)
    {
        var map = new Dictionary<string, WorkspaceChangeKind>(StringComparer.OrdinalIgnoreCase);
        foreach (WorkspaceFileChange change in await workspace.GetChangesAsync(ct).ConfigureAwait(false))
        {
            map[change.RelativePath.Replace('\\', '/')] = change.Kind;
        }

        return map;
    }

    private static string Slug(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        string slug = NonSlug().Replace(label.Trim().ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 24 ? slug[..24].Trim('-') : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    private StagedFileEntry? Find(string relativePath) =>
        _files.FirstOrDefault(f => f.RelativePath.Equals(relativePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));

    private StagedFileEntry FindOrAdd(string relativePath)
    {
        string? path = StagedPlanParser.NormalizePath(relativePath) ?? throw new InvalidOperationException($"\"{relativePath}\" is not a safe path.");
        StagedFileEntry? entry = Find(path);
        if (entry is null)
        {
            entry = new StagedFileEntry(path, PlannedChangeAction.Modify, string.Empty, inPlan: false);
            _files.Add(entry);
        }

        return entry;
    }

    /// <summary>Writes text into the staging copy, keeping the file's existing line-break style and BOM.</summary>
    private static async Task WriteStagedTextAsync(IIsolatedWorkspace workspace, string relativePath, string text, byte[]? existing, CancellationToken ct)
    {
        string fullPath = ResolveInside(workspace.RootPath, relativePath);
        string eol = existing is { Length: > 0 } && !FileBytes.LooksBinary(existing)
            ? TextLines.DetectEol(FileBytes.Decode(existing))
            : GuessEolForNewFile(fullPath);
        SplitText split = TextLines.Split(text);
        string normalized = TextLines.Join(split.Lines, eol, split.EndsWithNewline || split.Lines.Length > 0);
        await FileBytes.WriteAtomicAsync(fullPath, FileBytes.Encode(normalized, FileBytes.HasUtf8Bom(existing)), ct).ConfigureAwait(false);
    }

    private static string GuessEolForNewFile(string fullPath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(fullPath);
            for (int up = 0; up < 3 && directory is not null; up++, directory = Path.GetDirectoryName(directory))
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (string sibling in Directory.EnumerateFiles(directory).Take(8))
                {
                    var info = new FileInfo(sibling);
                    if (info.Length is 0 or > 256 * 1024)
                    {
                        continue;
                    }

                    byte[] bytes = File.ReadAllBytes(sibling);
                    if (!FileBytes.LooksBinary(bytes) && Array.IndexOf(bytes, (byte)'\n') >= 0)
                    {
                        return TextLines.DetectEol(FileBytes.Decode(bytes));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall back below.
        }

        return "\n";
    }
}
