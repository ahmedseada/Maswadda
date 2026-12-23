using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>An editable plan row (file, action, reason).</summary>
public sealed class PlanRowViewModel : ObservableObject
{
    private string _path;
    private PlannedChangeAction _action;
    private string _reason;

    public PlanRowViewModel(PlannedFileChange step)
    {
        _path = step.RelativePath;
        _action = step.Action;
        _reason = step.Reason;
    }

    public static IReadOnlyList<PlannedChangeAction> Actions { get; } = [PlannedChangeAction.Create, PlannedChangeAction.Modify, PlannedChangeAction.Delete];

    public string Path
    {
        get => _path;
        set => SetProperty(ref _path, value ?? string.Empty);
    }

    public PlannedChangeAction Action
    {
        get => _action;
        set => SetProperty(ref _action, value);
    }

    public string Reason
    {
        get => _reason;
        set => SetProperty(ref _reason, value ?? string.Empty);
    }

    public PlannedFileChange ToStep() => new(Path.Trim(), Action, Reason.Trim());
}

/// <summary>A choice in a file's apply drop-down.</summary>
public sealed record ApplyChoiceOption(ApplyChoice Choice, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One file in the staged list: plan status, diff stats, review marks and apply decision.</summary>
public sealed class StagedFileViewModel : ObservableObject
{
    private static readonly ApplyChoiceOption[] CleanChoices =
    [
        new(ApplyChoice.Apply, "Apply"),
        new(ApplyChoice.Skip, "Skip")
    ];

    private static readonly ApplyChoiceOption[] ConflictChoices =
    [
        new(ApplyChoice.Skip, "Skip (keep my folder's file)"),
        new(ApplyChoice.WriteWithConflictMarkers, "Write with conflict markers"),
        new(ApplyChoice.OverwriteWithStaged, "Overwrite with staged version")
    ];

    private string _statusLabel = string.Empty;
    private string _actionLabel = string.Empty;
    private string _stats = string.Empty;
    private string _flags = string.Empty;
    private string? _message;
    private bool _isApplySelected = true;
    private ApplyCheck? _applyCheck;
    private ApplyChoiceOption? _selectedApplyChoice;
    private bool _changedByReview;
    private bool _hasChanges;
    private bool _isCredential;
    private StagedFileStatus _status;
    private bool _credentialDefaultApplied;

    public StagedFileViewModel(string relativePath)
    {
        RelativePath = relativePath;
    }

    public string RelativePath { get; }

    public string FileName => System.IO.Path.GetFileName(RelativePath);

    public StagedFileStatus Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string StatusLabel
    {
        get => _statusLabel;
        private set => SetProperty(ref _statusLabel, value);
    }

    public string ActionLabel
    {
        get => _actionLabel;
        private set => SetProperty(ref _actionLabel, value);
    }

    /// <summary>"+12 −3", or "binary".</summary>
    public string Stats
    {
        get => _stats;
        private set => SetProperty(ref _stats, value);
    }

    /// <summary>Marks such as "changed by Claude Code", "not in plan", "looks like credentials".</summary>
    public string Flags
    {
        get => _flags;
        private set => SetProperty(ref _flags, value);
    }

    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool ChangedByReview
    {
        get => _changedByReview;
        private set => SetProperty(ref _changedByReview, value);
    }

    public bool HasChanges
    {
        get => _hasChanges;
        private set => SetProperty(ref _hasChanges, value);
    }

    public bool IsCredential
    {
        get => _isCredential;
        private set => SetProperty(ref _isCredential, value);
    }

    /// <summary>Included in "Check against my folder" and "Apply".</summary>
    public bool IsApplySelected
    {
        get => _isApplySelected;
        set => SetProperty(ref _isApplySelected, value);
    }

    public StagedFileDiff? Diff { get; private set; }

    public ApplyCheck? ApplyCheck
    {
        get => _applyCheck;
        private set
        {
            if (SetProperty(ref _applyCheck, value))
            {
                OnPropertyChanged(nameof(ApplyStateLabel));
                OnPropertyChanged(nameof(ApplyChoices));
                OnPropertyChanged(nameof(HasApplyCheck));
                OnPropertyChanged(nameof(IsConflict));
            }
        }
    }

    public bool HasApplyCheck => ApplyCheck is not null;

    public bool IsConflict => ApplyCheck?.State == ApplyState.Conflict;

    public string ApplyStateLabel => ApplyCheck is null ? string.Empty : ApplyCheck.State switch
    {
        ApplyState.Clean => "Ready to apply",
        ApplyState.MergedCleanly => "Merges with your changes",
        ApplyState.Conflict => $"Conflict ({Math.Max(1, ApplyCheck.ConflictCount)})",
        ApplyState.AlreadyApplied => "Already in your folder",
        _ => "Nothing to apply"
    };

    public IReadOnlyList<ApplyChoiceOption> ApplyChoices => ApplyCheck is null || !ApplyCheck.NeedsWrite
        ? []
        : ApplyCheck.State == ApplyState.Conflict ? ConflictChoices : CleanChoices;

    public ApplyChoiceOption? SelectedApplyChoice
    {
        get => _selectedApplyChoice;
        set => SetProperty(ref _selectedApplyChoice, value);
    }

    public void Update(StagedFileEntry? entry, StagedFileDiff? diff)
    {
        Diff = diff;
        HasChanges = diff is not null;
        Status = entry?.Status ?? StagedFileStatus.Written;
        StatusLabel = Status switch
        {
            StagedFileStatus.Planned => "Not written",
            StagedFileStatus.Writing => "Writing…",
            StagedFileStatus.Written => diff is null ? "No changes" : "To review",
            StagedFileStatus.Approved => "Approved",
            StagedFileStatus.Edited => "Edited by you",
            StagedFileStatus.Rejected => "Rejected",
            StagedFileStatus.Failed => "Failed",
            _ => Status.ToString()
        };
        PlannedChangeAction action = entry?.Action ?? (diff?.Kind switch
        {
            StagedChangeKind.Added => PlannedChangeAction.Create,
            StagedChangeKind.Deleted => PlannedChangeAction.Delete,
            _ => PlannedChangeAction.Modify
        });
        ActionLabel = action switch
        {
            PlannedChangeAction.Create => "create",
            PlannedChangeAction.Delete => "delete",
            _ => "modify"
        };
        Stats = diff is null ? string.Empty : diff.IsBinary ? "binary" : $"+{diff.Added} −{diff.Removed}";
        ChangedByReview = diff?.ChangedSinceReview == true;
        IsCredential = diff?.CredentialReason is not null;
        var flags = new List<string>();
        if (ChangedByReview)
        {
            flags.Add("changed by Claude Code");
        }

        if (entry is { InPlan: false } || (entry is null && diff is { InPlan: false }))
        {
            flags.Add("not in plan");
        }

        if (diff is { OriginalKept: false })
        {
            flags.Add("original not kept: compared with your folder now");
        }

        if (diff?.CredentialReason is { } credential)
        {
            flags.Add("looks like credentials: " + credential);
        }

        Flags = string.Join(" · ", flags);
        Message = entry?.Message;
        if (IsCredential && !_credentialDefaultApplied)
        {
            // Files that look like credentials start unticked (once); the user can still tick them.
            _credentialDefaultApplied = true;
            IsApplySelected = false;
        }
    }

    public void SetApplyCheck(ApplyCheck? check)
    {
        ApplyCheck = check;
        SelectedApplyChoice = ApplyChoices.FirstOrDefault();
    }
}

/// <summary>Kinds of row in the diff view.</summary>
public enum DiffLineKind
{
    Context = 0,
    Added = 1,
    Removed = 2,
    Gap = 3
}

/// <summary>One row of the inline diff view.</summary>
/// <param name="OldNumber">Line number in the original ("" for added lines).</param>
/// <param name="NewNumber">Line number in the staged file ("" for removed lines).</param>
/// <param name="Text">The line.</param>
/// <param name="Kind">Context, added, removed or a gap marker.</param>
/// <param name="ChangedByReview">True when Claude Code changed this line after the review was sent.</param>
public sealed record DiffLineViewModel(string OldNumber, string NewNumber, string Text, DiffLineKind Kind, bool ChangedByReview)
{
    public string Prefix => Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "−",
        _ => " "
    };

    public string ReviewMark => ChangedByReview ? "CC" : string.Empty;
}

/// <summary>Builds the inline diff rows with D2's shared <see cref="TextDiffEngine"/>.</summary>
public static class DiffLineBuilder
{
    public const int ContextLines = 3;

    public static IReadOnlyList<DiffLineViewModel> Build(StagedFileDiff? diff, bool changesOnly)
    {
        if (diff is null)
        {
            return [];
        }

        if (diff.IsBinary)
        {
            return [new DiffLineViewModel(string.Empty, string.Empty, "Binary or very large file: no line diff.", DiffLineKind.Gap, false)];
        }

        if (diff.CredentialReason is not null && diff.BaseText is null && diff.StagedText is null)
        {
            return [new DiffLineViewModel(string.Empty, string.Empty, "Content hidden: looks like credentials.", DiffLineKind.Gap, false)];
        }

        TextDiffResult result = TextDiffEngine.Compare(TrimFinalBreak(diff.BaseText), TrimFinalBreak(diff.StagedText));
        var all = result.Inline
            .Select(line => new DiffLineViewModel(
                line.LeftLineNumber?.ToString() ?? string.Empty,
                line.RightLineNumber?.ToString() ?? string.Empty,
                line.Text,
                line.Kind switch
                {
                    DiffChangeKind.Inserted => DiffLineKind.Added,
                    DiffChangeKind.Deleted => DiffLineKind.Removed,
                    _ => DiffLineKind.Context
                },
                line.RightLineNumber is int number && line.Kind != DiffChangeKind.Deleted && diff.ReviewChangedLines.Contains(number)))
            .ToList();

        if (!changesOnly)
        {
            return all;
        }

        var keep = new bool[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Kind != DiffLineKind.Context || all[i].ChangedByReview)
            {
                for (int j = Math.Max(0, i - ContextLines); j <= Math.Min(all.Count - 1, i + ContextLines); j++)
                {
                    keep[j] = true;
                }
            }
        }

        var rows = new List<DiffLineViewModel>();
        int skipped = 0;
        for (int i = 0; i < all.Count; i++)
        {
            if (keep[i])
            {
                if (skipped > 0)
                {
                    rows.Add(Gap(skipped));
                    skipped = 0;
                }

                rows.Add(all[i]);
            }
            else
            {
                skipped++;
            }
        }

        if (skipped > 0)
        {
            rows.Add(Gap(skipped));
        }

        return rows;
    }

    private static DiffLineViewModel Gap(int count) =>
        new(string.Empty, string.Empty, $"⋯ {count} unchanged line{(count == 1 ? string.Empty : "s")}", DiffLineKind.Gap, false);

    private static string? TrimFinalBreak(string? text) =>
        text is null ? null
        : text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2]
        : text.EndsWith('\n') ? text[..^1]
        : text;
}
