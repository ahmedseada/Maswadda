using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>A row read from one stored line.</summary>
public readonly record struct ParsedListRow(string Text, int Depth, bool IsChecked = false, bool IsExpanded = true);

/// <summary>
/// The List element, shown as bullets, tasks or a tree (its modes): rows with nesting, parsed from and written
/// to <see cref="CanvasItemViewModel.TextContent"/> one line per row (two spaces per level), and the editing
/// operations the shared keyboard behaviour (<see cref="ElementBehaviors"/> RowEditing) and the drag-to-reorder grip
/// call: Enter inserts / splits a row, Backspace on an empty row removes it, Tab / Shift+Tab indent / outdent,
/// Alt+Up / Alt+Down and drag move a row with its children, fold hides children.
/// Subclasses only define the line format, the marker and the renderings of a row.
/// </summary>
public abstract class StructuredListElementViewModel : CanvasItemViewModel, IRowKeys
{
    /// <summary>Deepest nesting level.</summary>
    public const int MaxDepth = 8;

    public static IReadOnlyList<CanvasItemType> Modes { get; } = [CanvasItemType.BulletList, CanvasItemType.TaskList, CanvasItemType.TreeView];

    /// <summary>Spaces written per nesting level.</summary>
    public const int IndentWidth = 2;

    private bool _syncingRows;
    private string _savedRows = string.Empty;

    protected StructuredListElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddRowCommand = new AsyncRelayCommand(() => EditAndSaveAsync(() => AddRowToTypeIn(null)), onError: ex => Notifications.ReportCrash("Add Row", ex));
        AddChildCommand = new AsyncRelayCommand<ListRowViewModel>(row => EditAndSaveAsync(() => row is null ? null : AddRowToTypeIn(row)), onError: ex => Notifications.ReportCrash("Add Node", ex));
        RemoveRowCommand = new AsyncRelayCommand<ListRowViewModel>(row => EditAndSaveAsync(() => RemoveRowFromButton(row)), onError: ex => Notifications.ReportCrash("Remove Row", ex));
        ToggleRowFoldCommand = new AsyncRelayCommand<ListRowViewModel>(row => EditAndSaveAsync(() => row is not null && ToggleFold(row)), onError: ex => Notifications.ReportCrash("Fold Row", ex));
        MoveRowCommand = new AsyncRelayCommand<DropRequest>(
            request => EditAndSaveAsync(() => request is not null && MoveRow(request)),
            request => request is not null && CanMoveRow(request),
            ex => Notifications.ReportCrash("Move Row", ex));
    }

    public ObservableCollection<ListRowViewModel> Rows { get; } = [];

    /// <summary>"+ Add" at the bottom: appends a top-level row.</summary>
    public ICommand AddRowCommand { get; }

    /// <summary>"+" on a node of a tree: adds a child at the end of its children and unfolds it.</summary>
    public ICommand AddChildCommand { get; }

    /// <summary>The row's "×" (parameter: the row).</summary>
    public ICommand RemoveRowCommand { get; }

    /// <summary>Folds or unfolds a row's children (parameter: the row); the fold state is saved.</summary>
    public ICommand ToggleRowFoldCommand { get; }

    /// <summary>Drop target of the shared <see cref="DragReorder"/> behaviour (parameter: <see cref="DropRequest"/>).</summary>
    public ICommand MoveRowCommand { get; }

    /// <summary>Marker style for rows (bullet glyph, "Check" for tasks).</summary>
    protected abstract string RowMarkerStyle { get; }

    /// <summary>True when rows with children can be folded (and the fold is stored).</summary>
    public virtual bool SupportsFolding => false;

    /// <summary>True when rows carry a done check (Task List).</summary>
    public virtual bool HasChecks => false;

    /// <summary>True when each row has a marker in front.</summary>
    public bool HasMarkers => !HasChecks && !SupportsFolding;

    /// <summary>What one row is called: "+ Add Task", "Type a task".</summary>
    public string RowNoun => HasChecks ? "Task" : SupportsFolding ? "Node" : "Item";

    public string RowHint => HasMarkers ? "Type an item" : $"Type a {RowNoun.ToLowerInvariant()}";

    public string RemoveRowToolTip => SupportsFolding ? "Remove node and its children" : "Remove it (the rows under it move up)";

    /// <summary>
    /// Parses one stored line (indentation already removed: <paramref name="depth"/> holds it); return null to skip
    /// the line. <paramref name="lineCount"/> is the number of stored lines.
    /// </summary>
    protected abstract ParsedListRow? ParseLine(string content, int depth, int lineCount);

    /// <summary>One row as a stored line, without indentation.</summary>
    protected string FormatLine(ListRowViewModel row) => FormatLine(ItemType, row.Text, row.IsChecked, row.IsFolded);

    private static string FormatLine(CanvasItemType mode, string text, bool isDone, bool isFolded) => mode switch
    {
        CanvasItemType.TaskList => $"{(isDone ? "[x]" : "[ ]")} {text}",
        CanvasItemType.TreeView when isFolded => TreeViewElementViewModel.FoldedMarker + text,
        _ => text
    };

    /// <summary>Markdown for one row without indentation (e.g. "- text", "1. text", "- [x] text").</summary>
    protected abstract string ToMarkdownLine(ListRowViewModel row);

    /// <summary>Spaces of Markdown indentation per level (the marker width, so nested lists stay lists).</summary>
    protected virtual int MarkdownIndentWidth => 2;

    /// <summary>Plain text for one row (default: marker and text).</summary>
    protected virtual string ToPlainLine(ListRowViewModel row) => $"{row.DisplayMarker} {row.Text}";

    /// <summary>Rows with a text; what is typed in one but not saved yet counts too.</summary>
    protected int FilledRows => Rows.Count(r => !r.IsBlank);

    /// <summary>The rows that are saved and copied: a blank one only when others hang under it.</summary>
    private IEnumerable<ListRowViewModel> KeptRows => Rows.Where(r => !r.IsBlank || r.HasChildren);

    protected override bool HasOwnContent => FilledRows > 0;

    protected override string ContentName => HasChecks ? Counted(FilledRows, "task", "tasks") : Counted(FilledRows, "row", "rows");

    public override bool CanFormat => true;

    /// <summary>Trims the rows. Empty ones are gone already, except those with others under them.</summary>
    protected override Task<TidyResult> TidyAsync(string text, CancellationToken ct) => Task.FromResult(new TidyResult(string.Join('\n', KeptRows.Select(r =>
        Indent(r.Depth, IndentWidth) + FormatLine(r)[..^r.Text.Length] + r.Text.Trim()))));

    protected override bool HasUnsavedEdits => base.HasUnsavedEdits || RowsText() != _savedRows;

    /// <summary>Each code row is laid out LTR on its own, so the whole list keeps its direction.</summary>
    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    /// <summary>A list reads RTL when its non-code rows are mostly Arabic (code rows are laid out LTR on their own).</summary>
    protected override FlowDirection DetectInitialDirection(string? title, string? content)
    {
        string prose = string.Join('\n', (content ?? string.Empty).Split('\n').Where(l => !TextDirectionRules.IsCodeLine(l)));
        return SupportsDirection && TextDirectionRules.DetectRightToLeft(title, prose)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
    }

    public override string ToPlainText() =>
        string.Join('\n', KeptRows.Select(r => Indent(r.Depth, IndentWidth) + ToPlainLine(r)));

    /// <summary>
    /// Plain text of <paramref name="row"/> and its children, without the indent the row itself has in the list. Uses the
    /// rows as they are now, also what is typed but not saved yet. Empty when the row is not in the list.
    /// </summary>
    public string ToPlainText(ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        int index = Rows.IndexOf(row);
        return index < 0
            ? string.Empty
            : string.Join('\n', Rows.Take(SubtreeEnd(index)).Skip(index).Select(r => Indent(r.Depth - row.Depth, IndentWidth) + ToPlainLine(r)));
    }

    /// <summary>The places of <paramref name="row"/> and the rows under it.</summary>
    protected IEnumerable<int> RowsUnder(ListRowViewModel row) => Rows.IndexOf(row) is >= 0 and var index ? Enumerable.Range(index, SubtreeEnd(index) - index) : [];

    public override string ToMarkdown() =>
        MarkdownBlocks.Heading(Title) + string.Join('\n', KeptRows.Select(r => Indent(r.Depth, MarkdownIndentWidth) + ToMarkdownLine(r)));

    // ------------------------------------------------------------------ row operations (UI-free, unit-tested)

    /// <summary>Appends a top-level row.</summary>
    public ListRowViewModel AppendRow(string text)
    {
        var row = CreateRow(text, 0);
        Rows.Add(row);
        Refresh();
        return row;
    }

    /// <summary>
    /// "+ Add": an empty row with the cursor in it, at the end of the list or of the children of <paramref name="parent"/>.
    /// It takes the place of an empty row that is there already. Nothing is saved until something is typed in it.
    /// </summary>
    protected ListRowViewModel AddRowToTypeIn(ListRowViewModel? parent)
    {
        int parentIndex = parent is null ? -1 : Rows.IndexOf(parent);
        int end = parentIndex < 0 ? Rows.Count : SubtreeEnd(parentIndex);
        int depth = parentIndex < 0 ? 0 : Math.Min(MaxDepth, Rows[parentIndex].Depth + 1);
        if (end - 1 > parentIndex && Rows[end - 1].IsBlank && Rows[end - 1].Depth == depth)
        {
            Rows.RemoveAt(--end);
        }

        if (parentIndex >= 0)
        {
            Rows[parentIndex].IsExpanded = true;
        }

        ListRowViewModel row = CreateRow(string.Empty, depth);
        row.StartTyping();
        Rows.Insert(end, row);
        Refresh();
        return row;
    }

    /// <summary>A new list has one empty row; the cursor goes there.</summary>
    public override void StartTyping() => Rows.FirstOrDefault()?.StartTyping();

    /// <summary>Kept for callers of the earlier API: appends a row and writes the data.</summary>
    public void AddRow(string text)
    {
        AppendRow(text);
        WriteElementData();
    }

    /// <summary>
    /// Enter: splits <paramref name="row"/> at <paramref name="caretIndex"/> (the text after the caret moves to the
    /// new row) and returns the new row. On an unfolded row with children the new row becomes its first child;
    /// otherwise it is the next sibling (after any folded children).
    /// </summary>
    public ListRowViewModel InsertRowAfter(ListRowViewModel row, int caretIndex = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(row);
        int index = Rows.IndexOf(row);
        if (index < 0)
        {
            return AppendRow(string.Empty);
        }

        string text = row.Text;
        int caret = Math.Clamp(caretIndex, 0, text.Length);
        string moved = text[caret..];
        row.Text = text[..caret];

        ListRowViewModel created;
        if (row.HasChildren && row.IsExpanded)
        {
            created = CreateRow(moved, row.Depth + 1);
            Rows.Insert(index + 1, created);
        }
        else
        {
            created = CreateRow(moved, row.Depth);
            Rows.Insert(SubtreeEnd(index), created);
        }

        Refresh();
        return created;
    }

    /// <summary>
    /// Backspace on an empty row: removes it (its children move up one level, so nothing else is lost) and returns
    /// the row to focus next (the previous visible row, else the next one), or null when the list is empty.
    /// </summary>
    public ListRowViewModel? RemoveRowKeepingChildren(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0)
        {
            return null;
        }

        int end = SubtreeEnd(index);
        for (int i = index + 1; i < end; i++)
        {
            Rows[i].Depth--;
        }

        Rows.RemoveAt(index);
        Refresh();
        return PreviousVisible(index - 1) ?? NextVisible(index);
    }

    /// <summary>Removes a row together with its children.</summary>
    public void RemoveRowWithChildren(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        int end = SubtreeEnd(index);
        for (int i = end - 1; i >= index; i--)
        {
            Rows.RemoveAt(i);
        }

        Refresh();
    }

    /// <summary>Kept for callers of the earlier API: removes a row (children move up) and writes the data.</summary>
    public void RemoveRow(ListRowViewModel row)
    {
        RemoveRowKeepingChildren(row);
        WriteElementData();
    }

    /// <summary>Tab: nests the row (with its children) under the previous row. False when it cannot nest deeper.</summary>
    public bool IndentRow(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index <= 0 || row.Depth >= MaxDepth || Rows[index - 1].Depth < row.Depth)
        {
            return false;
        }

        int end = SubtreeEnd(index);
        for (int i = index; i < end; i++)
        {
            Rows[i].Depth = Math.Min(MaxDepth, Rows[i].Depth + 1);
        }

        Rows[index - 1].IsExpanded = true;
        Refresh();
        return true;
    }

    /// <summary>Shift+Tab: moves the row (with its children) one level out. False at the top level.</summary>
    public bool OutdentRow(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || row.Depth == 0)
        {
            return false;
        }

        // The row and its children move out one level; later siblings then sit deeper than the row and become its
        // children, as in any outliner, so nothing is reordered.
        int end = SubtreeEnd(index);
        for (int i = index; i < end; i++)
        {
            Rows[i].Depth--;
        }

        Refresh();
        return true;
    }

    /// <summary>Alt+Up: swaps the row (with children) with the previous sibling. False when it is the first.</summary>
    public bool MoveRowUp(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        int previous = PreviousSibling(index);
        return previous >= 0 && MoveBlock(index, previous, row.Depth);
    }

    /// <summary>Alt+Down: swaps the row (with children) with the next sibling. False when it is the last.</summary>
    public bool MoveRowDown(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0)
        {
            return false;
        }

        int next = SubtreeEnd(index);
        if (next >= Rows.Count || Rows[next].Depth != row.Depth)
        {
            return false;
        }

        // Moving down past the next sibling = inserting after that sibling's subtree.
        int target = SubtreeEnd(next);
        return MoveBlock(index, target, row.Depth);
    }

    /// <summary>True when a drag of one of this list's rows may drop before/after another of its rows.</summary>
    public bool CanMoveRow(DropRequest request)
    {
        if (request.Payload is not ListRowViewModel moving || request.Target is not ListRowViewModel target ||
            request.Placement == DropPlacement.Into || ReferenceEquals(moving, target))
        {
            return false;
        }

        int from = Rows.IndexOf(moving);
        int to = Rows.IndexOf(target);
        if (from < 0 || to < 0)
        {
            return false;
        }

        // Not into its own subtree.
        return to < from || to >= SubtreeEnd(from);
    }

    /// <summary>Drag-to-reorder: moves the dragged row (with children) before or after the target row, at its level.</summary>
    public bool MoveRow(DropRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CanMoveRow(request))
        {
            return false;
        }

        var moving = (ListRowViewModel)request.Payload;
        var target = (ListRowViewModel)request.Target!;
        int from = Rows.IndexOf(moving);
        int targetIndex = Rows.IndexOf(target);
        int insertAt = request.Placement == DropPlacement.Before
            ? targetIndex
            : target.HasChildren && target.IsExpanded ? targetIndex + 1 : SubtreeEnd(targetIndex);
        int depth = request.Placement == DropPlacement.After && target.HasChildren && target.IsExpanded
            ? target.Depth + 1
            : target.Depth;
        return MoveBlock(from, insertAt, depth);
    }

    /// <summary>Folds or unfolds a row's children. False for rows without children or lists that do not fold.</summary>
    public bool ToggleFold(ListRowViewModel row)
    {
        if (!SupportsFolding || !row.HasChildren)
        {
            return false;
        }

        row.IsExpanded = !row.IsExpanded;
        Refresh();
        return true;
    }

    /// <summary>The previous visible row, for Up-arrow navigation.</summary>
    public ListRowViewModel? RowAbove(ListRowViewModel row) => PreviousVisible(Rows.IndexOf(row) - 1);

    /// <summary>The next visible row, for Down-arrow navigation.</summary>
    public ListRowViewModel? RowBelow(ListRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        return index < 0 ? null : NextVisible(index + 1);
    }

    /// <summary>Runs a row edit; when it changed something, writes the rows and saves the card.</summary>
    public async Task EditAndSaveAsync(Func<bool> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (edit())
        {
            await CommitEditsAsync();
        }
    }

    /// <summary>The same for edits that return a row (focus target); non-null means it changed something.</summary>
    public Task EditAndSaveAsync(Func<ListRowViewModel?> edit) => EditAndSaveAsync(() => edit() is not null);

    RowEdit? IRowKeys.Edit(ElementBehaviors.RowKeyAction action, object row, int caret)
    {
        if (row is not ListRowViewModel at)
        {
            return null;
        }

        switch (action)
        {
            case ElementBehaviors.RowKeyAction.InsertRow:
                return new RowEdit(InsertRowAfter(at, caret), 0, CommitEditsAsync());
            case ElementBehaviors.RowKeyAction.RemoveEmptyRow:
                return new RowEdit(RemoveRowKeepingChildren(at), int.MaxValue, CommitEditsAsync());
            case ElementBehaviors.RowKeyAction.Indent:
                return new RowEdit(at, caret, EditAndSaveAsync(() => IndentRow(at)));
            case ElementBehaviors.RowKeyAction.Outdent:
                return new RowEdit(at, caret, EditAndSaveAsync(() => OutdentRow(at)));
            case ElementBehaviors.RowKeyAction.MoveUp:
                return new RowEdit(at, caret, EditAndSaveAsync(() => MoveRowUp(at)));
            case ElementBehaviors.RowKeyAction.MoveDown:
                return new RowEdit(at, caret, EditAndSaveAsync(() => MoveRowDown(at)));
            case ElementBehaviors.RowKeyAction.FocusAbove:
                return new RowEdit(RowAbove(at), caret, Task.CompletedTask);
            case ElementBehaviors.RowKeyAction.FocusBelow:
                return new RowEdit(RowBelow(at), caret, Task.CompletedTask);
            default:
                return new RowEdit(null, 0, this is TaskListElementViewModel tasks ? EditAndSaveAsync(() => tasks.ToggleChecked(at)) : Task.CompletedTask);
        }
    }

    // ------------------------------------------------------------------ persistence

    /// <summary>The rows as lines of the other mode. Done and fold marks it does not show are kept beside the text.</summary>
    protected override (string? Text, CardMetadata Metadata) ContentInMode(CanvasItemType mode)
    {
        List<ListRowViewModel> rows = [.. KeptRows];
        string name = ModeContent.NameOf(ItemType);
        List<KeptRow?> earlier = Match(rows, Metadata.GetText(name));
        List<KeptRow> now = [.. rows.Select((r, i) => new KeptRow(
            HasChecks ? r.IsChecked : earlier[i]?.IsDone == true,
            SupportsFolding ? r.IsFolded : earlier[i]?.IsFolded == true && r.HasChildren,
            r.Text))];
        bool hides = now.Exists(r => (r.IsDone && mode != CanvasItemType.TaskList) || (r.IsFolded && mode != CanvasItemType.TreeView));
        return (rows.Count == 0 ? null : string.Join('\n', rows.Zip(now, (r, k) => Indent(r.Depth, IndentWidth) + FormatLine(mode, k.Text, k.IsDone, k.IsFolded))),
            Metadata.WithText(name, hides ? string.Join('\n', now) : null));
    }

    protected override void ResetContent(DateTimeOffset now)
    {
        base.ResetContent(now);
        Model.SetMetadata(Metadata.WithText(ModeContent.NameOf(ItemType), null).ToJson(), now);
    }

    /// <summary>The kept marks of each row: those of the row with its text, else of the one that stood after the row above (it was renamed).</summary>
    private static List<KeptRow?> Match(List<ListRowViewModel> rows, string? stored)
    {
        List<KeptRow?> kept = [.. (stored ?? string.Empty).Split('\n').Where(l => l.Length >= 2).Select(l => new KeptRow(l[0] == 'x', l[1] == '>', l[2..]))];
        List<KeptRow?> all = [.. kept];
        ILookup<string, int> byText = Enumerable.Range(0, kept.Count).ToLookup(i => kept[i]!.Text);
        var used = new Dictionary<string, int>();
        int[] from = [.. rows.Select(r =>
        {
            int nth = used[r.Text] = used.GetValueOrDefault(r.Text, -1) + 1;
            return byText[r.Text].Skip(nth).FirstOrDefault(-1);
        })];
        foreach (int i in from.Where(i => i >= 0))
        {
            kept[i] = null; // taken
        }

        for (int row = 0; row < from.Length; row++)
        {
            int next = row == 0 ? 0 : from[row - 1] + 1;
            if (from[row] < 0 && (row == 0 || next > 0) && next < kept.Count && kept[next] is not null)
            {
                (from[row], kept[next]) = (next, null);
            }
        }

        return [.. from.Select(i => i < 0 ? null : all[i])];
    }

    /// <summary>A row as it waits in the metadata: done, folded, text.</summary>
    private sealed record KeptRow(bool IsDone, bool IsFolded, string Text)
    {
        public override string ToString() => $"{(IsDone ? 'x' : '.')}{(IsFolded ? '>' : '.')}{Text}";
    }

    /// <summary>Raised after rows were rebuilt or changed (update summaries here).</summary>
    protected virtual void OnRowsChanged()
    {
    }

    protected override void LoadElementData() => RebuildRows();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_syncingRows)
        {
            RebuildRows();
        }
    }

    protected override void WriteElementData()
    {
        _syncingRows = true;
        try
        {
            _savedRows = RowsText();
            if (_savedRows.Length > 0 || !string.IsNullOrEmpty(TextContent))
            {
                TextContent = _savedRows;
            }
        }
        finally
        {
            _syncingRows = false;
        }

        OnRowsChanged();
    }

    /// <summary>Strips a leading bullet glyph ("• ", "- ", "* ", "◦ ", "▪ ", "▸ ", "✓ ").</summary>
    protected static string StripLeadingBulletMarker(string line)
    {
        string trimmed = line.TrimStart();
        string[] markers = ["• ", "- ", "* ", "◦ ", "▪ ", "▸ ", "✓ "];
        return markers.Any(m => trimmed.StartsWith(m, StringComparison.Ordinal)) ? trimmed[2..] : trimmed;
    }

    /// <summary>Splits a stored line into its nesting depth (two spaces or one tab per level) and the rest.</summary>
    public static (int Depth, string Content) SplitIndent(string line)
    {
        int spaces = 0;
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            spaces += line[i] == '\t' ? IndentWidth : 1;
            i++;
        }

        return (Math.Min(MaxDepth, spaces / IndentWidth), line[i..]);
    }

    private static string Indent(int depth, int width) => new(' ', Math.Max(0, depth) * width);

    private ListRowViewModel CreateRow(string text, int depth, bool isChecked = false, bool isExpanded = true) =>
        new(text, Math.Clamp(depth, 0, MaxDepth), isChecked, isExpanded, RowMarkerStyle);

    private bool RemoveRowFromButton(ListRowViewModel? row)
    {
        if (row is null || !Rows.Contains(row))
        {
            return false;
        }

        if (SupportsFolding)
        {
            RemoveRowWithChildren(row);
        }
        else
        {
            RemoveRowKeepingChildren(row);
        }

        return true;
    }

    private void RebuildRows()
    {
        Rows.Clear();
        string[] lines = (TextContent ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string raw in lines)
        {
            (int depth, string content) = SplitIndent(raw.TrimEnd('\r'));
            if (ParseLine(content, depth, lines.Length) is { } parsed)
            {
                Rows.Add(CreateRow(parsed.Text, parsed.Depth, parsed.IsChecked, parsed.IsExpanded));
            }
        }

        OnRowsParsed();
        if (Rows.Count == 0)
        {
            // The row to type in first; it is not saved while it is empty.
            Rows.Add(CreateRow(string.Empty, 0));
        }

        Refresh();
        _savedRows = RowsText();
    }

    private string RowsText() => string.Join('\n', KeptRows.Select(r => Indent(r.Depth, IndentWidth) + FormatLine(r)));

    /// <summary>Called after stored lines were parsed into <see cref="Rows"/>, before indices and visibility are computed.</summary>
    protected virtual void OnRowsParsed()
    {
    }

    /// <summary>
    /// Recomputes indices, sibling numbers, child flags and visibility after any change; keeps the outline well formed
    /// (a row is at most one level deeper than the row above it).
    /// </summary>
    protected void Refresh()
    {
        var counters = new int[MaxDepth + 2];
        for (int i = 0; i < Rows.Count; i++)
        {
            ListRowViewModel row = Rows[i];
            int maxDepth = i == 0 ? 0 : Rows[i - 1].Depth + 1;
            if (row.Depth > maxDepth)
            {
                row.Depth = maxDepth;
            }

            row.RowIndex = i;
            counters[row.Depth]++;
            for (int d = row.Depth + 1; d < counters.Length; d++)
            {
                counters[d] = 0;
            }

            row.Number = counters[row.Depth];
            row.MarkerStyle = RowMarkerStyle;
            row.HasChildren = i + 1 < Rows.Count && Rows[i + 1].Depth > row.Depth;
        }

        int? hiddenBelowDepth = null;
        foreach (ListRowViewModel row in Rows)
        {
            if (hiddenBelowDepth is { } hidden && row.Depth > hidden)
            {
                row.IsVisible = false;
                continue;
            }

            hiddenBelowDepth = null;
            row.IsVisible = true;
            if (SupportsFolding && row.HasChildren && !row.IsExpanded)
            {
                hiddenBelowDepth = row.Depth;
            }
        }

        OnRowsChanged();
    }

    /// <summary>Index just past the row's children.</summary>
    private int SubtreeEnd(int index)
    {
        int depth = Rows[index].Depth;
        int end = index + 1;
        while (end < Rows.Count && Rows[end].Depth > depth)
        {
            end++;
        }

        return end;
    }

    private int PreviousSibling(int index)
    {
        if (index <= 0)
        {
            return -1;
        }

        int depth = Rows[index].Depth;
        for (int i = index - 1; i >= 0; i--)
        {
            if (Rows[i].Depth < depth)
            {
                return -1;
            }

            if (Rows[i].Depth == depth)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Moves the block [from, SubtreeEnd(from)) so it starts at <paramref name="insertAt"/> (an index before the move) at <paramref name="depth"/>.</summary>
    private bool MoveBlock(int from, int insertAt, int depth)
    {
        if (from < 0)
        {
            return false;
        }

        int end = SubtreeEnd(from);
        if (insertAt >= from && insertAt <= end)
        {
            // Dropping on itself: only the level can change.
            if (Rows[from].Depth == depth)
            {
                return false;
            }
        }

        List<ListRowViewModel> block = Rows.Skip(from).Take(end - from).ToList();
        int shift = depth - block[0].Depth;
        for (int i = end - 1; i >= from; i--)
        {
            Rows.RemoveAt(i);
        }

        int target = insertAt > from ? insertAt - block.Count : insertAt;
        target = Math.Clamp(target, 0, Rows.Count);
        for (int i = 0; i < block.Count; i++)
        {
            block[i].Depth = Math.Clamp(block[i].Depth + shift, 0, MaxDepth);
            Rows.Insert(target + i, block[i]);
        }

        Refresh();
        return true;
    }

    private ListRowViewModel? PreviousVisible(int index)
    {
        for (int i = Math.Min(index, Rows.Count - 1); i >= 0; i--)
        {
            if (Rows[i].IsVisible)
            {
                return Rows[i];
            }
        }

        return null;
    }

    private ListRowViewModel? NextVisible(int index)
    {
        for (int i = Math.Max(0, index); i < Rows.Count; i++)
        {
            if (Rows[i].IsVisible)
            {
                return Rows[i];
            }
        }

        return null;
    }
}
