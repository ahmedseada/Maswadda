using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Table: an editable grid with a header row; Copy with format gives a Markdown table.</summary>
public sealed class TableElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Table;
    public override string DisplayName => "Table";
    public override IReadOnlyList<string> OtherNames => ["grid", "spreadsheet", "excel", "csv", "جدول"];
    public override string Description => "Editable grid: Tab/Enter to move, paste from Excel/CSV, add or remove rows and columns";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementTable";
    public override ElementCategory Category => ElementCategory.Data;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(440, 230);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/Table/TableElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TableElementCore.Load(storedText);

    protected override string? CreateInitialContent() => TableElementCore.CreateEmpty().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TableElementViewModel(this, model, services);
}

/// <summary>
/// Table element: rows of editable cells over <see cref="TableElementCore"/>. Tab/Shift+Tab and Enter/Shift+Enter move
/// between cells (growing the table at the end), multi-cell clipboard text (TSV, CSV, a Markdown table) fills the grid from
/// the current cell, and rows/columns are inserted or removed around the current cell.
/// </summary>
public sealed class TableElementViewModel : CoreElementViewModel<TableElementCore>
{
    private TableCellPosition _current;

    public TableElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Action<Exception> onError = ex => Notifications.ReportCrash("Table", ex);
        AddRowCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.AddRow(), _current with { Row = Table.RowCount }), onError: onError);
        AddColumnCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.AddColumn(), _current with { Column = Table.ColumnCount }), onError: onError);
        InsertRowAboveCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.InsertRow(_current.Row), _current), onError: onError);
        InsertRowBelowCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.InsertRow(_current.Row + 1), _current with { Row = _current.Row + 1 }), onError: onError);
        InsertColumnLeftCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.InsertColumn(_current.Column), _current), onError: onError);
        InsertColumnRightCommand = new AsyncRelayCommand(() => ChangeAsync(() => Table.InsertColumn(_current.Column + 1), _current with { Column = _current.Column + 1 }), onError: onError);
        RemoveRowCommand = new AsyncRelayCommand(() => ChangeAsync(() => { Table.RemoveRow(_current.Row); return true; }, _current), onError: onError);
        RemoveColumnCommand = new AsyncRelayCommand(() => ChangeAsync(() => { Table.RemoveColumn(_current.Column); return true; }, _current), onError: onError);
        ToggleHeaderRowCommand = new AsyncRelayCommand(() => ChangeAsync(() => { Table.SetHasHeaderRow(!Table.HasHeaderRow); return true; }, _current), onError: onError);
    }

    public ObservableCollection<TableRowViewModel> Rows { get; } = [];

    public ICommand AddRowCommand { get; }
    public ICommand AddColumnCommand { get; }
    public ICommand InsertRowAboveCommand { get; }
    public ICommand InsertRowBelowCommand { get; }
    public ICommand InsertColumnLeftCommand { get; }
    public ICommand InsertColumnRightCommand { get; }
    public ICommand RemoveRowCommand { get; }
    public ICommand RemoveColumnCommand { get; }
    public ICommand ToggleHeaderRowCommand { get; }

    private TableElementCore Table => ElementCore;

    public int RowCount => Table.RowCount;

    public int ColumnCount => Table.ColumnCount;

    /// <summary>The first row is the header (bold, and the Markdown table header). Setting it saves the card.</summary>
    public bool HasHeaderRow
    {
        get => Table.HasHeaderRow;
        set
        {
            if (value != Table.HasHeaderRow)
            {
                _ = ChangeAsync(() => { Table.SetHasHeaderRow(value); return true; }, _current);
            }
        }
    }

    /// <summary>"3 × 4" (rows × columns).</summary>
    public string SizeLabel => $"{Table.RowCount} × {Table.ColumnCount}";

    /// <summary>The cell that has (or last had) keyboard focus; row/column commands act around it.</summary>
    public TableCellPosition CurrentCell
    {
        get => _current;
        set
        {
            TableCellPosition clamped = Clamp(value);
            if (_current != clamped)
            {
                _current = clamped;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Moves from <paramref name="from"/> (Tab/Enter keys), growing the table at the end, and focuses the target cell.</summary>
    public TableCellPosition Navigate(TableCellPosition from, TableNavigation move)
    {
        SyncCellsToCore();
        int rowsBefore = Table.RowCount;
        TableCellPosition target = Table.Navigate(Clamp(from), move);
        if (Table.RowCount != rowsBefore)
        {
            Rebuild();
            _ = PersistAsync();
        }

        CurrentCell = target;
        RequestFocus(target);
        return target;
    }

    /// <summary>Pastes tabular text with its top-left at <paramref name="at"/>; returns false for single-cell text.</summary>
    public bool TryPaste(TableCellPosition at, string? text)
    {
        if (!TableElementCore.IsMultiCellText(text))
        {
            return false;
        }

        SyncCellsToCore();
        TablePasteResult result = Table.Paste(Clamp(at), text);
        if (result.RowsPasted == 0)
        {
            return false;
        }

        Rebuild();
        CurrentCell = Clamp(at);
        RequestFocus(CurrentCell);
        _ = PersistAsync();
        return true;
    }

    public string GetCellText(int row, int column) => Table.GetCell(row, column);

    internal void OnCellEdited(TableCellViewModel cell) => Table.SetCell(cell.Row, cell.Column, cell.Text);

    protected override void OnCoreReloaded() => Rebuild();

    public override void StartTyping() => RequestFocus(new TableCellPosition(0, 0));

    protected override void WriteElementData()
    {
        SyncCellsToCore();
        base.WriteElementData();
        RefreshNumericColumns();
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => TidyCore(TableElementCore.Load(text), text, core =>
    {
        core.Tidy();
        return null;
    });

    protected override string ContentName => Counted(Table.RowCount, "row", "rows");

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("table.rows", "Rows")
        {
            Group = ActionGroups.Element,
            Order = 0,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.Popover,
            Children =
            [
                new ActionDescriptor("table.row.above", "Insert Row Above", InsertRowAboveCommand),
                new ActionDescriptor("table.row.below", "Insert Row Below", InsertRowBelowCommand),
                new ActionDescriptor("table.row.add", "Add Row at End", AddRowCommand),
                new ActionDescriptor("table.row.remove", "Delete Current Row", RemoveRowCommand) { IsDestructive = true }
            ]
        });
        actions.Add(new ActionDescriptor("table.columns", "Columns")
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.Popover,
            Children =
            [
                new ActionDescriptor("table.column.left", "Insert Column Left", InsertColumnLeftCommand),
                new ActionDescriptor("table.column.right", "Insert Column Right", InsertColumnRightCommand),
                new ActionDescriptor("table.column.add", "Add Column at End", AddColumnCommand),
                new ActionDescriptor("table.column.remove", "Delete Current Column", RemoveColumnCommand) { IsDestructive = true }
            ]
        });
        actions.Add(new ActionDescriptor("table.headerRow", "Header Row", ToggleHeaderRowCommand)
        {
            Group = ActionGroups.Element,
            Order = 20,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IsChecked = HasHeaderRow,
            ToolTip = "Treat the first row as column headers (bold, and the Markdown table header)"
        });
    }

    private async Task ChangeAsync(Func<bool> change, TableCellPosition focusAfter)
    {
        SyncCellsToCore();
        if (!change())
        {
            Notifications.Publish("Table", $"A table holds at most {TableElementCore.MaxRows} rows and {TableElementCore.MaxColumns} columns.");
            return;
        }

        Rebuild();
        CurrentCell = focusAfter;
        RequestFocus(CurrentCell);
        await PersistAsync();
    }

    /// <summary>Pushes any cell text typed since the last sync into the core (cells write through, so this is cheap).</summary>
    private void SyncCellsToCore()
    {
        foreach (TableRowViewModel row in Rows)
        {
            foreach (TableCellViewModel cell in row.Cells)
            {
                if (cell.Row < Table.RowCount && cell.Column < Table.ColumnCount &&
                    !string.Equals(Table.GetCell(cell.Row, cell.Column), cell.Text, StringComparison.Ordinal))
                {
                    Table.SetCell(cell.Row, cell.Column, cell.Text);
                }
            }
        }
    }

    private void Rebuild()
    {
        if (PersistedCore is not TableElementCore table)
        {
            return;
        }

        Rows.Clear();
        for (int r = 0; r < table.RowCount; r++)
        {
            bool header = table.HasHeaderRow && r == 0;
            TableRowViewModel row = new(r, header);
            for (int c = 0; c < table.ColumnCount; c++)
            {
                row.Cells.Add(new TableCellViewModel(this, r, c, table.GetCell(r, c), header));
            }

            Rows.Add(row);
        }

        _current = Clamp(_current);
        RefreshNumericColumns();
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(HasHeaderRow));
        OnPropertyChanged(nameof(SizeLabel));
    }

    private void RefreshNumericColumns()
    {
        if (Table.ColumnCount == 0)
        {
            return;
        }

        IReadOnlyList<MarkdownAlignment> alignments =
            MarkdownBlocks.NumericRightAlignments(Table.GetBodyRows(), Table.ColumnCount);
        foreach (TableRowViewModel row in Rows)
        {
            foreach (TableCellViewModel cell in row.Cells)
            {
                cell.IsNumeric = !cell.IsHeader && cell.Column < alignments.Count && alignments[cell.Column] == MarkdownAlignment.Right;
            }
        }
    }

    private void RequestFocus(TableCellPosition position)
    {
        if (position.Row < Rows.Count && position.Column < Rows[position.Row].Cells.Count)
        {
            Rows[position.Row].Cells[position.Column].RequestFocus();
        }
    }

    private TableCellPosition Clamp(TableCellPosition position) => new(
        Math.Clamp(position.Row, 0, Math.Max(0, Table.RowCount - 1)),
        Math.Clamp(position.Column, 0, Math.Max(0, Table.ColumnCount - 1)));
}

/// <summary>One table row in the body.</summary>
public sealed class TableRowViewModel(int index, bool isHeader)
{
    public int Index { get; } = index;

    public bool IsHeader { get; } = isHeader;

    public ObservableCollection<TableCellViewModel> Cells { get; } = [];
}

/// <summary>One editable cell; typing writes through to the table core.</summary>
public sealed class TableCellViewModel : ObservableObject
{
    private readonly TableElementViewModel _owner;
    private string _text;
    private bool _isNumeric;
    private int _focusToken;

    public TableCellViewModel(TableElementViewModel owner, int row, int column, string text, bool isHeader)
    {
        _owner = owner;
        Row = row;
        Column = column;
        _text = text;
        IsHeader = isHeader;
    }

    public TableElementViewModel Owner => _owner;

    public int Row { get; }

    public int Column { get; }

    public TableCellPosition Position => new(Row, Column);

    public bool IsHeader { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                _owner.OnCellEdited(this);
            }
        }
    }

    /// <summary>True when the cell sits in a numbers-only column (shown right-aligned).</summary>
    public bool IsNumeric
    {
        get => _isNumeric;
        set => SetProperty(ref _isNumeric, value);
    }

    /// <summary>Incremented to ask the cell editor to take keyboard focus.</summary>
    public int FocusToken
    {
        get => _focusToken;
        private set => SetProperty(ref _focusToken, value);
    }

    public string AutomationName => IsHeader ? $"Header {MarkdownBlocks.ColumnLetter(Column)}" : $"Cell {MarkdownBlocks.ColumnLetter(Column)}{Row + 1}";

    public void RequestFocus() => FocusToken++;
}

/// <summary>
/// Keyboard and clipboard behaviour of a table cell editor (no code-behind in templates): Tab/Shift+Tab and
/// Enter/Shift+Enter navigate, multi-cell clipboard text fills the grid, focus follows <see cref="TableCellViewModel.FocusToken"/>.
/// </summary>
public static class TableCellBehaviors
{
    public static readonly DependencyProperty IsCellEditorProperty = DependencyProperty.RegisterAttached(
        "IsCellEditor", typeof(bool), typeof(TableCellBehaviors), new PropertyMetadata(false, OnIsCellEditorChanged));

    public static readonly DependencyProperty FocusTokenProperty = DependencyProperty.RegisterAttached(
        "FocusToken", typeof(int), typeof(TableCellBehaviors), new PropertyMetadata(0, OnFocusTokenChanged));

    public static bool GetIsCellEditor(DependencyObject d) => (bool)d.GetValue(IsCellEditorProperty);

    public static void SetIsCellEditor(DependencyObject d, bool value) => d.SetValue(IsCellEditorProperty, value);

    public static int GetFocusToken(DependencyObject d) => (int)d.GetValue(FocusTokenProperty);

    public static void SetFocusToken(DependencyObject d, int value) => d.SetValue(FocusTokenProperty, value);

    private static void OnIsCellEditorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.PreviewKeyDown -= OnPreviewKeyDown;
        box.GotKeyboardFocus -= OnGotFocus;
        DataObject.RemovePastingHandler(box, OnPasting);
        if (e.NewValue is true)
        {
            box.PreviewKeyDown += OnPreviewKeyDown;
            box.GotKeyboardFocus += OnGotFocus;
            DataObject.AddPastingHandler(box, OnPasting);
        }
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: TableCellViewModel cell })
        {
            cell.Owner.CurrentCell = cell.Position;
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TableCellViewModel cell })
        {
            return;
        }

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        TableNavigation? move = e.Key switch
        {
            Key.Tab => shift ? TableNavigation.Previous : TableNavigation.Next,
            Key.Enter when (Keyboard.Modifiers & ModifierKeys.Alt) == 0 => shift ? TableNavigation.Up : TableNavigation.Down,
            _ => null
        };

        if (move is { } navigation)
        {
            e.Handled = true;
            cell.Owner.Navigate(cell.Position, navigation);
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox { DataContext: TableCellViewModel cell } ||
            !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
        {
            return;
        }

        string? text = e.SourceDataObject.GetData(DataFormats.UnicodeText, true) as string;
        if (TableElementCore.IsMultiCellText(text))
        {
            e.CancelCommand();
            cell.Owner.TryPaste(cell.Position, text);
        }
    }

    private static void OnFocusTokenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBox box && e.NewValue is int token && token > 0)
        {
            box.Dispatcher.BeginInvoke(() =>
            {
                if (box.IsVisible)
                {
                    box.Focus();
                    box.SelectAll();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }
}
