using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>One changed file in the staging copy: what changed, review marks and approval state.</summary>
public sealed class StagedFileViewModel : ObservableObject
{
    private string _actionLabel = string.Empty;
    private string _stats = string.Empty;
    private string _flags = string.Empty;
    private string? _message;
    private bool _changedByReview;
    private bool _isPending;

    public StagedFileViewModel(string relativePath)
    {
        RelativePath = relativePath;
    }

    public string RelativePath { get; }

    public string FileName => System.IO.Path.GetFileName(RelativePath);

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

    /// <summary>Marks such as "waiting for your approval", "changed by Claude Code", "not in plan", "looks like credentials".</summary>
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

    /// <summary>Changed by the step that waits for the user's approval.</summary>
    public bool IsPending
    {
        get => _isPending;
        private set => SetProperty(ref _isPending, value);
    }

    public StagedFileDiff? Diff { get; private set; }

    public void Update(StagedFileEntry? entry, StagedFileDiff diff, bool pendingApproval)
    {
        Diff = diff;
        ActionLabel = diff.Kind switch
        {
            StagedChangeKind.Added => "added",
            StagedChangeKind.Deleted => "deleted",
            _ => "modified"
        };
        Stats = diff.IsBinary ? "binary" : $"+{diff.Added} −{diff.Removed}";
        ChangedByReview = diff.ChangedSinceReview;
        IsPending = pendingApproval;
        var flags = new List<string>();
        if (pendingApproval)
        {
            flags.Add("waiting for your approval");
        }

        if (ChangedByReview)
        {
            flags.Add("changed by Claude Code");
        }

        if (entry is { InPlan: false } || (entry is null && !diff.InPlan))
        {
            flags.Add("not in plan");
        }

        if (!diff.OriginalKept)
        {
            flags.Add("original not kept: compared with your folder now");
        }

        if (diff.CredentialReason is { } credential)
        {
            flags.Add("looks like credentials: " + credential);
        }

        Flags = string.Join(" · ", flags);
        Message = entry?.Message;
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
