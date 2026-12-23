namespace Maswadda.Application.StagedWriting;

/// <summary>Where a staged file is in the per-file review.</summary>
public enum StagedFileStatus
{
    /// <summary>In the approved plan, not written yet.</summary>
    Planned = 0,

    /// <summary>The model is writing it now.</summary>
    Writing = 1,

    /// <summary>Written into the staging copy; waiting for the user's verdict.</summary>
    Written = 2,

    /// <summary>The user approved the change.</summary>
    Approved = 3,

    /// <summary>The user edited the change by hand.</summary>
    Edited = 4,

    /// <summary>The user rejected the change: the staging copy holds the original again.</summary>
    Rejected = 5,

    /// <summary>Writing failed (the message says why).</summary>
    Failed = 6
}

/// <summary>A file the staged writer tracks: from the plan, or changed in the staging copy by someone else (Claude Code).</summary>
public sealed class StagedFileEntry(string relativePath, PlannedChangeAction action, string reason, bool inPlan)
{
    public string RelativePath { get; } = relativePath;

    public PlannedChangeAction Action { get; internal set; } = action;

    public string Reason { get; internal set; } = reason;

    /// <summary>False for files that changed in the staging copy without being in the plan.</summary>
    public bool InPlan { get; internal set; } = inPlan;

    public StagedFileStatus Status { get; internal set; } = StagedFileStatus.Planned;

    /// <summary>Last error or note for the user.</summary>
    public string? Message { get; internal set; }
}

/// <summary>How a file differs between the original and the staging copy.</summary>
public enum StagedChangeKind
{
    Added = 0,
    Modified = 1,
    Deleted = 2
}

/// <summary>A changed file: original vs staging copy, with its full unified diff.</summary>
/// <param name="RelativePath">'/'-separated path.</param>
/// <param name="Kind">Added, modified or deleted.</param>
/// <param name="BaseText">The original text (null when added, binary or too large).</param>
/// <param name="StagedText">The staged text (null when deleted, binary or too large).</param>
/// <param name="IsBinary">Binary or too large to diff.</param>
/// <param name="UnifiedDiff">Git-style unified diff (empty for binary files).</param>
/// <param name="Added">Lines added.</param>
/// <param name="Removed">Lines removed.</param>
/// <param name="CredentialReason">Why the file looks like credentials, or null.</param>
/// <param name="InPlan">True when the plan lists the file.</param>
/// <param name="ChangedSinceReview">True when the file changed after the review was sent to Claude Code.</param>
/// <param name="ReviewChangedLines">1-based line numbers of <paramref name="StagedText"/> that changed after the review was sent.</param>
/// <param name="OriginalKept">False when the original was not kept and <paramref name="BaseText"/> is the user's file as it is now.</param>
public sealed record StagedFileDiff(
    string RelativePath,
    StagedChangeKind Kind,
    string? BaseText,
    string? StagedText,
    bool IsBinary,
    string UnifiedDiff,
    int Added,
    int Removed,
    string? CredentialReason,
    bool InPlan,
    bool ChangedSinceReview,
    IReadOnlySet<int> ReviewChangedLines,
    bool OriginalKept = true)
{
    public string KindLabel => Kind switch
    {
        StagedChangeKind.Added => "added",
        StagedChangeKind.Deleted => "deleted",
        _ => "modified"
    };
}

/// <summary>The review bundle that was written.</summary>
/// <param name="BundlePath">Full path of <c>.maswadda/review.md</c> in the staging copy.</param>
/// <param name="Markdown">Its content.</param>
/// <param name="Prompt">The single-line prompt to type into Claude Code.</param>
/// <param name="Warnings">Files whose content was withheld, and similar notes for the user.</param>
/// <param name="FileCount">Changed files listed in the bundle.</param>
public sealed record ReviewBundleResult(string BundlePath, string Markdown, string Prompt, IReadOnlyList<string> Warnings, int FileCount);

/// <summary>What applying a file to the real folder would do.</summary>
public enum ApplyState
{
    /// <summary>The real file still matches the original: the staged version can be written as is.</summary>
    Clean = 0,

    /// <summary>The real file already holds the staged content.</summary>
    AlreadyApplied = 1,

    /// <summary>The staged file matches the original: nothing to apply.</summary>
    NothingToApply = 2,

    /// <summary>The real file changed since staging, and the changes merge without overlap.</summary>
    MergedCleanly = 3,

    /// <summary>The real file changed since staging in a way that clashes with the staged change.</summary>
    Conflict = 4
}

/// <summary>The result of checking one file against the real folder before applying.</summary>
/// <param name="RelativePath">'/'-separated path.</param>
/// <param name="Kind">The staged change (added, modified, deleted).</param>
/// <param name="State">What applying would do.</param>
/// <param name="Message">One sentence for the user.</param>
/// <param name="MergedText">The merge result (MergedCleanly, or Conflict with markers) for text files.</param>
/// <param name="ConflictCount">Clashing regions (Conflict).</param>
/// <param name="CurrentFingerprint">The real file's fingerprint when checked (apply refuses if it changed since).</param>
/// <param name="CredentialReason">Why the file looks like credentials, or null.</param>
/// <param name="CurrentUsesBom">The real file starts with a UTF-8 BOM (kept when writing a merge).</param>
public sealed record ApplyCheck(
    string RelativePath,
    StagedChangeKind Kind,
    ApplyState State,
    string Message,
    string? MergedText,
    int ConflictCount,
    string CurrentFingerprint,
    string? CredentialReason,
    bool CurrentUsesBom)
{
    public bool NeedsWrite => State is ApplyState.Clean or ApplyState.MergedCleanly or ApplyState.Conflict;
}

/// <summary>What the user chose for one file.</summary>
public enum ApplyChoice
{
    /// <summary>Leave the real file alone.</summary>
    Skip = 0,

    /// <summary>Clean: write the staged version. MergedCleanly: write the merge. Not allowed for conflicts.</summary>
    Apply = 1,

    /// <summary>Conflict only, explicit: replace the real file with the staged version (their newer edits are lost).</summary>
    OverwriteWithStaged = 2,

    /// <summary>Conflict only, explicit: write the merge with conflict markers for the user to resolve.</summary>
    WriteWithConflictMarkers = 3
}

/// <summary>A user decision for one checked file.</summary>
public sealed record ApplyDecision(ApplyCheck Check, ApplyChoice Choice);

/// <summary>What happened to one file on apply.</summary>
public sealed record ApplyOutcome(string RelativePath, bool Applied, string Message);
