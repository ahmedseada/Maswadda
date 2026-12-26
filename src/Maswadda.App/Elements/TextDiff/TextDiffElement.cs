using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Two texts compared side by side or inline, with word highlights; "Compare Selected Cards" makes one from two cards.</summary>
public sealed class TextDiffElementDefinition : ElementDefinition, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.TextDiff;
    public override string DisplayName => "Text Diff";
    public override IReadOnlyList<string> OtherNames => ["compare", "difference", "changes", "مقارنة", "فرق"];
    public override string Description => "Compare two texts side by side or inline with word highlights (ignore whitespace / case, swap)";
    public override string BadgeText => "DIFF";
    public override string BadgeColor => "#EA580C";
    public override string IconKey => "IconElementTextDiff";
    public override ElementCategory Category => ElementCategory.Data;
    public override int SliderOrder => 20;
    public override Size DefaultSize => new(540, 330);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.EditableText;
    public override string? ResourceDictionaryPath => "Elements/TextDiff/TextDiffElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TextDiffElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new TextDiffElementCore(new TextDiffElementData()).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TextDiffElementViewModel(this, model, services);

    /// <summary>"Compare Selected Cards" on either of exactly two selected cards: a new diff card next to them.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        List<CanvasItemViewModel> selected = context.Board.Items.Where(i => i.IsSelected).ToList();
        if (selected.Count != 2 || !selected.Contains(element))
        {
            return;
        }

        bool hasText = selected.Any(c => !string.IsNullOrWhiteSpace(c.ToPlainText()));
        BoardViewModel board = context.Board;
        actions.Add(new ActionDescriptor(
            "diff.compareSelected",
            "Compare Selected Cards",
            new AsyncRelayCommand(
                () => CompareAsync(board, selected[0], selected[1]),
                onError: ex => (board.AppServices?.GetService(typeof(INotificationCenter)) as INotificationCenter)?.ReportCrash("Compare Selected Cards", ex)))
        {
            Group = ActionGroups.Card,
            Order = 60,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IconKey = "IconElementTextDiff",
            IsEnabled = hasText,
            ToolTip = hasText ? "Open a Text Diff of the two selected cards (left = the card further left)" : "Both cards are empty"
        });
    }

    /// <summary>The diff core for two cards: the card further left (then higher) is the original.</summary>
    public static TextDiffElementCore BuildComparison(CanvasItemViewModel first, CanvasItemViewModel second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        (CanvasItemViewModel left, CanvasItemViewModel right) =
            first.X < second.X || (first.X == second.X && first.Y <= second.Y) ? (first, second) : (second, first);
        return TextDiffElementCore.FromTexts(left.Title, left.ToPlainText(), right.Title, right.ToPlainText());
    }

    private async Task CompareAsync(BoardViewModel board, CanvasItemViewModel first, CanvasItemViewModel second)
    {
        TextDiffElementCore core = BuildComparison(first, second);
        double x = Math.Max(first.X + first.Width, second.X + second.Width) + 40;
        double y = Math.Min(first.Y, second.Y);
        await board.CreateElementAtAsync(
            Type,
            x,
            y,
            title: $"{core.LeftLabel} ↔ {core.RightLabel}",
            textContent: core.Save(),
            enterEditMode: false,
            size: DefaultSize);
    }
}

/// <summary>One side of a side-by-side row.</summary>
public sealed record DiffCellViewModel(int? LineNumber, DiffChangeKind Kind, IReadOnlyList<DiffSegment> Segments)
{
    public string NumberText => LineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    public bool IsBlank => Kind == DiffChangeKind.Empty;
}

/// <summary>One side-by-side row.</summary>
public sealed record DiffRowViewModel(DiffCellViewModel Left, DiffCellViewModel Right);

/// <summary>One line of the inline view: "−" lines from the original, "+" lines from the changed text.</summary>
public sealed record DiffInlineLineViewModel(int? LeftLineNumber, int? RightLineNumber, DiffChangeKind Kind, IReadOnlyList<DiffSegment> Segments)
{
    public string Prefix => Kind switch
    {
        DiffChangeKind.Deleted => "−",
        DiffChangeKind.Inserted => "+",
        _ => " "
    };

    public string LeftNumberText => LeftLineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    public string RightNumberText => RightLineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
}

/// <summary>Text Diff view model: editing the two texts, view mode, ignore options, swap and the computed rows.</summary>
public sealed class TextDiffElementViewModel : CoreElementViewModel<TextDiffElementCore>
{
    private IReadOnlyList<DiffRowViewModel> _rows = [];
    private IReadOnlyList<DiffInlineLineViewModel> _inlineLines = [];

    public TextDiffElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        SwapCommand = CoreCommand(core => core.Swap(), "Swap Texts");
        SetModeCommand = new AsyncRelayCommand<string>(
            mode => ApplyAsync(core => core.Mode = string.Equals(mode, "Inline", StringComparison.OrdinalIgnoreCase) ? DiffViewMode.Inline : DiffViewMode.SideBySide),
            onError: ex => Notifications.ReportCrash("Diff View", ex));
        ToggleIgnoreWhitespaceCommand = CoreCommand(core => core.IgnoreWhitespace = !core.IgnoreWhitespace, "Ignore Whitespace");
        ToggleIgnoreCaseCommand = CoreCommand(core => core.IgnoreCase = !core.IgnoreCase, "Ignore Case");
        ToggleEditCommand = new AsyncRelayCommand(ToggleEditAsync, onError: ex => Notifications.ReportCrash("Edit Texts", ex));

        // Edit mode can also end from outside (Escape, another card's commit): show the fresh diff then.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsEditing))
            {
                if (!IsEditing)
                {
                    Recompute();
                }

                Notify(nameof(ShowSideBySide), nameof(ShowInline), nameof(ShowEmptyHint), nameof(EditLabel));
            }
        };
    }

    public ICommand SwapCommand { get; }

    /// <summary>Parameter "SideBySide" or "Inline".</summary>
    public ICommand SetModeCommand { get; }
    public ICommand ToggleIgnoreWhitespaceCommand { get; }
    public ICommand ToggleIgnoreCaseCommand { get; }

    /// <summary>Edit texts ⇄ show the diff (also the card's primary action and "Edit Texts").</summary>
    public ICommand ToggleEditCommand { get; }

    public string Left
    {
        get => ElementCore.Left;
        set => SetText(value, isLeft: true);
    }

    public string Right
    {
        get => ElementCore.Right;
        set => SetText(value, isLeft: false);
    }

    public string LeftLabel
    {
        get => ElementCore.LeftLabel;
        set
        {
            ElementCore.LeftLabel = value;
            OnPropertyChanged();
        }
    }

    public string RightLabel
    {
        get => ElementCore.RightLabel;
        set
        {
            ElementCore.RightLabel = value;
            OnPropertyChanged();
        }
    }

    public bool IsSideBySide => ElementCore.Mode == DiffViewMode.SideBySide;

    public bool IsInline => ElementCore.Mode == DiffViewMode.Inline;

    public bool IgnoreWhitespace => ElementCore.IgnoreWhitespace;

    public bool IgnoreCase => ElementCore.IgnoreCase;

    public bool ShowSideBySide => !IsEditing && IsSideBySide;

    public bool ShowInline => !IsEditing && IsInline;

    public bool ShowEmptyHint => !IsEditing && Left.Length == 0 && Right.Length == 0;

    public string EditLabel => IsEditing ? "Show diff" : "Edit texts";

    public IReadOnlyList<DiffRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public IReadOnlyList<DiffInlineLineViewModel> InlineLines
    {
        get => _inlineLines;
        private set => SetProperty(ref _inlineLines, value);
    }

    /// <summary>"+2 −1 ~3" or "No differences".</summary>
    public string Summary => ElementCore.Compute().Statistics.Summary;

    public bool AreEqual => ElementCore.Compute().AreEqual;

    protected override void OnCoreReloaded()
    {
        Recompute();
        Notify(nameof(Left), nameof(Right), nameof(LeftLabel), nameof(RightLabel), nameof(IsSideBySide), nameof(IsInline),
            nameof(IgnoreWhitespace), nameof(IgnoreCase), nameof(ShowSideBySide), nameof(ShowInline), nameof(ShowEmptyHint), nameof(EditLabel));
    }

    /// <summary>Double-click edits the texts.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        new("card.edit", "Edit Texts", ToggleEditCommand);

    protected override string ContentName => "both texts";

    /// <summary>How the two are compared and shown stays.</summary>
    protected override string? EmptyContent => new TextDiffElementCore(new TextDiffElementData
    {
        Mode = ElementCore.Mode, IgnoreWhitespace = ElementCore.IgnoreWhitespace, IgnoreCase = ElementCore.IgnoreCase
    }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("card.edit", IsEditing ? "Show Diff" : "Edit Texts", ToggleEditCommand)
        {
            Group = ActionGroups.Open, Order = 10, Placement = Menus, IconKey = "IconEdit"
        });
        actions.Add(new ActionDescriptor("diff.view", "Diff View")
        {
            Group = ActionGroups.Element, Order = 0, Placement = Menus,
            Children =
            [
                Child("diff.view.sideBySide", "Side by Side", SetModeCommand, "SideBySide", IsSideBySide),
                Child("diff.view.inline", "Inline", SetModeCommand, "Inline", IsInline)
            ]
        });
        actions.Add(new ActionDescriptor("diff.ignoreWhitespace", "Ignore Whitespace", ToggleIgnoreWhitespaceCommand) { Group = ActionGroups.Element, Order = 10, Placement = Menus, IsChecked = IgnoreWhitespace });
        actions.Add(new ActionDescriptor("diff.ignoreCase", "Ignore Case", ToggleIgnoreCaseCommand) { Group = ActionGroups.Element, Order = 20, Placement = Menus, IsChecked = IgnoreCase });
        actions.Add(new ActionDescriptor("diff.swap", "Swap Left and Right", SwapCommand) { Group = ActionGroups.Element, Order = 30, Placement = Menus });
    }

    private async Task ToggleEditAsync()
    {
        if (IsEditing)
        {
            await CommitEditsAsync();
        }
        else
        {
            if (Host is not null && !IsSelected)
            {
                Host.SelectElement(this);
            }

            IsEditing = true;
        }
    }

    private void SetText(string? value, bool isLeft)
    {
        string text = value ?? string.Empty;
        if (isLeft)
        {
            if (text == ElementCore.Left)
            {
                return;
            }

            ElementCore.Left = text;
            OnPropertyChanged(nameof(Left));
        }
        else
        {
            if (text == ElementCore.Right)
            {
                return;
            }

            ElementCore.Right = text;
            OnPropertyChanged(nameof(Right));
        }

        Notify(nameof(Summary), nameof(AreEqual));
    }

    private void Recompute()
    {
        TextDiffResult result = ElementCore.Compute();
        Rows = result.SideBySide
            .Select(r => new DiffRowViewModel(
                new DiffCellViewModel(r.Left.LineNumber, r.Left.Kind, r.Left.Segments),
                new DiffCellViewModel(r.Right.LineNumber, r.Right.Kind, r.Right.Segments)))
            .ToList();
        InlineLines = BuildInline(result.SideBySide);
        Notify(nameof(Summary), nameof(AreEqual));
    }

    /// <summary>
    /// Inline lines with word highlights: unchanged lines once; each run of changed rows as all its original ("−") lines
    /// followed by all its changed ("+") lines, like a unified diff.
    /// </summary>
    internal static IReadOnlyList<DiffInlineLineViewModel> BuildInline(IReadOnlyList<DiffRow> rows)
    {
        var lines = new List<DiffInlineLineViewModel>(rows.Count);
        var removed = new List<DiffInlineLineViewModel>();
        var added = new List<DiffInlineLineViewModel>();
        foreach (DiffRow row in rows)
        {
            if (!row.IsChange)
            {
                Flush();
                lines.Add(new DiffInlineLineViewModel(row.Left.LineNumber, row.Right.LineNumber, DiffChangeKind.Unchanged, row.Right.Segments));
                continue;
            }

            if (row.Left.Kind != DiffChangeKind.Empty)
            {
                removed.Add(new DiffInlineLineViewModel(row.Left.LineNumber, null, DiffChangeKind.Deleted, row.Left.Segments));
            }

            if (row.Right.Kind != DiffChangeKind.Empty)
            {
                added.Add(new DiffInlineLineViewModel(null, row.Right.LineNumber, DiffChangeKind.Inserted, row.Right.Segments));
            }
        }

        Flush();
        return lines;

        void Flush()
        {
            lines.AddRange(removed);
            lines.AddRange(added);
            removed.Clear();
            added.Clear();
        }
    }
}

/// <summary>
/// Renders diff segments into a TextBlock's inlines: deleted words on a red tint (struck through), inserted words on a
/// green tint, unchanged text plain, so word highlights wrap with the text.
/// </summary>
public static class DiffSegmentText
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<DiffSegment>), typeof(DiffSegmentText), new PropertyMetadata(null, OnSegmentsChanged));

    private static readonly Brush DeletedBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xEF, 0x44, 0x44)));
    private static readonly Brush InsertedBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xC5, 0x5E)));

    public static IReadOnlyList<DiffSegment>? GetSegments(DependencyObject d) => (IReadOnlyList<DiffSegment>?)d.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject d, IReadOnlyList<DiffSegment>? value) => d.SetValue(SegmentsProperty, value);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block)
        {
            return;
        }

        block.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<DiffSegment> segments)
        {
            return;
        }

        foreach (DiffSegment segment in segments)
        {
            var run = new Run(segment.Text);
            switch (segment.Kind)
            {
                case DiffChangeKind.Deleted:
                    run.Background = DeletedBrush;
                    run.TextDecorations = TextDecorations.Strikethrough;
                    break;
                case DiffChangeKind.Inserted:
                    run.Background = InsertedBrush;
                    break;
            }

            block.Inlines.Add(run);
        }
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
