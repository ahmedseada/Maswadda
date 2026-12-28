using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using static Maswadda.App.Elements.ElementBehaviors;

namespace Maswadda.App.Elements;

/// <summary>One row of a card of plain rows. It writes what is typed into the core's row at once; the card saves it when the box is left.</summary>
public abstract class TextRowViewModel : ObservableObject, ITypingStart
{
    private TextRow _row;
    private RowNoteViewModel? _note;
    private bool _typingStart;

    protected TextRowViewModel(TextRow row)
    {
        _row = row;
        _note = row.Note is null ? null : new RowNoteViewModel(this);
    }

    /// <summary>The row in the core. Another one is taken when the card was read again.</summary>
    internal TextRow Row
    {
        get => _row;
        set
        {
            TextRow before = _row;
            _row = value;
            if (before.Text != value.Text)
            {
                OnPropertyChanged(nameof(Text));
                OnPropertyChanged(nameof(IsCodeLike));
            }

            if (before.Note == value.Note)
            {
                return;
            }

            if (value.Note is null || _note is null)
            {
                CloseNote();
                _note = value.Note is null ? null : new RowNoteViewModel(this);
                OnPropertyChanged(nameof(Notes));
            }
            else
            {
                _note.NotifyText();
            }
        }
    }

    /// <summary>Something was typed.</summary>
    internal event Action? Typed;

    public string Text
    {
        get => _row.Text;
        set
        {
            if (_row.Text != value)
            {
                _row.Text = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCodeLike));
                Typed?.Invoke();
            }
        }
    }

    internal string? Note
    {
        get => _row.Note;
        set
        {
            _row.Note = value;
            Typed?.Invoke();
        }
    }

    /// <summary>The note as a list of one, or none: its box is only made when there is a note.</summary>
    public IReadOnlyList<RowNoteViewModel> Notes => _note is null ? [] : [_note];

    public bool IsCodeLike => TextDirectionRules.IsCodeLine(Text);

    internal bool IsBlank => _row.IsBlank;

    /// <summary>Shows the note's box with the cursor in it.</summary>
    internal void OpenNote()
    {
        _note = new RowNoteViewModel(this);
        _note.StartTyping();
        OnPropertyChanged(nameof(Notes));
    }

    /// <summary>Hides the box of a note that says nothing.</summary>
    internal void CloseNote()
    {
        if (_note is not null && Note is null)
        {
            _note = null;
            OnPropertyChanged(nameof(Notes));
        }
    }

    internal void StartTyping() => _typingStart = true;

    bool ITypingStart.TakeTypingStart() => Take(ref _typingStart);

    internal static bool Take(ref bool start)
    {
        bool was = start;
        start = false;
        return was;
    }

    /// <summary>Tells the view about a value the card worked out.</summary>
    protected void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null, params string[] also)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            OnPropertyChanged(name);
            foreach (string other in also)
            {
                OnPropertyChanged(other);
            }
        }
    }
}

/// <summary>The second line of a row.</summary>
public sealed class RowNoteViewModel(TextRowViewModel owner) : ObservableObject, ITypingStart
{
    private bool _typingStart;

    internal TextRowViewModel Owner => owner;

    public string Text
    {
        get => owner.Note ?? string.Empty;
        set
        {
            if (Text != value)
            {
                owner.Note = value;
                OnPropertyChanged();
            }
        }
    }

    internal void NotifyText() => OnPropertyChanged(nameof(Text));

    internal void StartTyping() => _typingStart = true;

    bool ITypingStart.TakeTypingStart() => TextRowViewModel.Take(ref _typingStart);
}

/// <summary>
/// What the cards of plain rows share (Assumptions, Steps, Phases): the core's rows as views that stay the same objects while the card is
/// edited and saved, so a box keeps its cursor; the shared row keyboard, drag to reorder, paste of many lines and the row menu.
/// </summary>
public abstract class TextRowsElementViewModel<TCore, TData, TRow> : CoreElementViewModel<TCore>, IRowKeys
    where TCore : TextRowsCore<TData, TRow>
    where TData : class
    where TRow : TextRow, new()
{
    protected TextRowsElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddRowCommand = RowCommand("Add Row", _ => AddRow());
        RemoveRowCommand = RowCommand<TextRowViewModel>("Remove Row", row => Remove(row));
        MoveRowCommand = new AsyncRelayCommand<DropRequest>(
            request => request is not null && Drop(request) ? SaveRowsAsync() : Task.CompletedTask,
            request => request is not null && CanDrop(request),
            ex => Notifications.ReportCrash("Move Row", ex));
        AddNoteCommand = new RelayCommand<TextRowViewModel>(OpenNote);
        PropertyChanged += OnOwnPropertyChanged;
    }

    public ObservableCollection<TextRowViewModel> Rows { get; } = [];

    /// <summary>The row the view scrolls to when it changes.</summary>
    public TextRowViewModel? RowToShow
    {
        get;
        protected set => SetProperty(ref field, value);
    }

    /// <summary>"+ Add" at the bottom.</summary>
    public ICommand AddRowCommand { get; }

    /// <summary>The row's "×".</summary>
    public ICommand RemoveRowCommand { get; }

    /// <summary>Drop target of <see cref="DragReorder"/>.</summary>
    public ICommand MoveRowCommand { get; }

    /// <summary>Opens the second line of a row.</summary>
    public ICommand AddNoteCommand { get; }

    /// <summary>What one row is called ("+ Add step").</summary>
    public abstract string RowNoun { get; }

    /// <summary>The faint words in an empty row.</summary>
    public abstract string RowHint { get; }

    /// <summary>What the second line is called: the faint words in an empty one, and its name for a screen reader and the menu.</summary>
    public abstract string NoteHint { get; }

    /// <summary>Stands before a second line; empty when it needs no name.</summary>
    public virtual string NoteLabel => string.Empty;

    protected abstract TextRowViewModel CreateRow(TRow row);

    /// <summary>The rows changed: numbers, counts, marks.</summary>
    protected abstract void OnRowsChanged();

    protected abstract IEnumerable<ActionDescriptor> OwnRowActions(TextRowViewModel row);

    /// <summary>Ctrl+Enter in a row; null leaves the key to the box.</summary>
    protected abstract RowEdit? MainKey(TextRowViewModel row);

    /// <summary>The row whose box gets the cursor was made or chosen by a key.</summary>
    protected virtual void OnFocusRow(TextRowViewModel row)
    {
    }

    protected TRow RowOf(TextRowViewModel row) => (TRow)row.Row;

    protected override string ContentName => Counted(ElementCore.Filled.Count, RowNoun, RowNoun + "s");

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false; // each code row is left-to-right on its own

    // The saved text is JSON, whose escaped letters say nothing about the language.
    protected override FlowDirection DetectInitialDirection(string? title, string? content) =>
        SupportsDirection && ReadsRightToLeft(title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (SupportsDirection && !IsRtl && !HasChosenDirection && ReadsRightToLeft(Title))
        {
            SetDirection(FlowDirection.RightToLeft, persist: false);
        }
    }

    public override void StartTyping() => Rows.FirstOrDefault()?.StartTyping();

    // ------------------------------------------------------------------ keyboard

    RowEdit? IRowKeys.Edit(RowKeyAction action, object row, int caret) => EditRow(action, row, caret);

    RowEdit? IRowKeys.Paste(object row, int start, int length, string text) => PasteInto(row, start, length, text);

    protected virtual RowEdit? EditRow(RowKeyAction action, object row, int caret) =>
        row is RowNoteViewModel note ? EditNote(action, note.Owner) : EditRowOf(ElementCore, Rows, action, row, caret, MovesWithArrows);

    protected virtual RowEdit? PasteInto(object row, int start, int length, string text) => PasteIntoRowOf(ElementCore, Rows, row, start, length, text);

    /// <summary>The shared keys in a list of rows: the card's own one, or the tasks of a phase.</summary>
    protected RowEdit? EditRowOf<TList, TOne>(TextRowsCore<TList, TOne> core, ObservableCollection<TextRowViewModel> views, RowKeyAction action, object row, int caret, bool arrows)
        where TList : class
        where TOne : TextRow, new()
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(views);
        if (row is not TextRowViewModel at || views.IndexOf(at) is not (>= 0 and var index))
        {
            return null;
        }

        var its = (TOne)at.Row;
        switch (action)
        {
            case RowKeyAction.InsertRow:
                return Focus(views, core.Split(its, caret), 0);
            case RowKeyAction.RemoveEmptyRow when at.IsBlank && views.Count > 1:
                return core.Remove(its) is { } next ? Focus(views, next, int.MaxValue) : null;
            case RowKeyAction.MoveUp or RowKeyAction.MoveDown:
                return core.Move(its, index + (action == RowKeyAction.MoveUp ? -1 : 1)) ? Focus(views, its, caret) : new RowEdit(null, 0, Task.CompletedTask);
            case RowKeyAction.FocusAbove when index > 0 && arrows:
                return new RowEdit(views[index - 1], caret, Task.CompletedTask);
            case RowKeyAction.FocusBelow when index < views.Count - 1 && arrows:
                return new RowEdit(views[index + 1], caret, Task.CompletedTask);
            case RowKeyAction.ToggleChecked:
                return MainKey(at);
            default:
                return null; // Tab goes to the next box
        }
    }

    protected RowEdit? PasteIntoRowOf<TList, TOne>(TextRowsCore<TList, TOne> core, ObservableCollection<TextRowViewModel> views, object row, int start, int length, string text)
        where TList : class
        where TOne : TextRow, new()
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(views);
        return row is TextRowViewModel at && views.Contains(at) && core.Paste((TOne)at.Row, start, length, text) is { } pasted ? Focus(views, pasted.Row, pasted.Caret) : null;
    }

    /// <summary>Up and Down go to the row above and below.</summary>
    protected virtual bool MovesWithArrows => true;

    private RowEdit? EditNote(RowKeyAction action, TextRowViewModel at)
    {
        switch (action)
        {
            case RowKeyAction.InsertRow:
                return Focus(Rows, ElementCore.Split(RowOf(at), int.MaxValue), 0);
            case RowKeyAction.RemoveEmptyRow:
                at.CloseNote();
                return new RowEdit(at, int.MaxValue, SaveRowsAsync());
            default:
                return null;
        }
    }

    private RowEdit Focus(ObservableCollection<TextRowViewModel> views, TextRow row, int caret)
    {
        SyncRows();
        TextRowViewModel view = views.First(r => ReferenceEquals(r.Row, row));
        OnFocusRow(view);
        return new RowEdit(view, caret, SaveRowsAsync());
    }

    // ------------------------------------------------------------------ menu

    IReadOnlyList<ActionDescriptor> IRowKeys.RowActions(object row) => RowMenu(row);

    protected virtual IReadOnlyList<ActionDescriptor> RowMenu(object row)
    {
        if ((row as RowNoteViewModel)?.Owner is not { } at)
        {
            at = (row as TextRowViewModel)!;
        }

        return at is null ? [] :
        [
            .. OwnRowActions(at),
            new ActionDescriptor("row.note", NoteHint + "…", AddNoteCommand, at) { IsEnabled = at.Notes.Count == 0, ToolTip = "Adds a second line under it" },
            new ActionDescriptor("row.remove", $"Remove this {RowNoun}", RemoveRowCommand, at)
        ];
    }

    // ------------------------------------------------------------------ changes

    protected ICommand RowCommand(string operation, Func<object?, bool> change) => RowCommand<object>(operation, change);

    protected ICommand RowCommand<T>(string operation, Func<T?, bool> change)
        where T : class =>
        new AsyncRelayCommand<T>(p => change(p) ? SaveRowsAsync() : Task.CompletedTask, onError: ex => Notifications.ReportCrash(operation, ex), allowReentrancy: true);

    protected Task SaveRowsAsync()
    {
        SyncRows();
        return PersistAsync();
    }

    protected override void OnCoreReloaded() => SyncRows();

    private bool AddRow() => AddRowTo(ElementCore, Rows, CreateRow);

    protected bool AddRowTo<TList, TOne>(TextRowsCore<TList, TOne> core, ObservableCollection<TextRowViewModel> views, Func<TOne, TextRowViewModel> create)
        where TList : class
        where TOne : TextRow, new()
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(create);
        TOne added = core.AddLast();
        SyncRows();
        TextRowViewModel row = views.First(r => ReferenceEquals(r.Row, added));

        // Its box may be there already (an empty row at the end), so it is made again to take the cursor.
        int index = views.IndexOf(row);
        TextRowViewModel fresh = Track(create(added));
        fresh.StartTyping();
        views[index] = fresh;
        RowToShow = fresh;
        OnFocusRow(fresh);
        OnRowsChanged();
        return true;
    }

    protected virtual bool Remove(TextRowViewModel? row) => row is not null && Rows.Contains(row) && ElementCore.Remove(RowOf(row)) is not null;

    protected virtual bool CanDrop(DropRequest request) => CanDropIn(Rows, request);

    protected virtual bool Drop(DropRequest request) => DropIn(ElementCore, Rows, request);

    protected static bool CanDropIn(ObservableCollection<TextRowViewModel> views, DropRequest request) =>
        request is { Payload: TextRowViewModel moving, Target: TextRowViewModel target } && moving != target && views.Contains(moving) && views.Contains(target);

    protected static bool DropIn<TList, TOne>(TextRowsCore<TList, TOne> core, ObservableCollection<TextRowViewModel> views, DropRequest request)
        where TList : class
        where TOne : TextRow, new()
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(request);
        var moving = (TextRowViewModel)request.Payload;
        int from = views.IndexOf(moving);
        int to = views.IndexOf((TextRowViewModel)request.Target!) + (request.Placement == DropPlacement.After ? 1 : 0);
        return core.Move((TOne)moving.Row, to > from ? to - 1 : to);
    }

    private void OpenNote(TextRowViewModel? row)
    {
        if (row is null || row.Notes.Count > 0)
        {
            return;
        }

        CloseEmptyNotes();
        row.OpenNote();
    }

    private void CloseEmptyNotes()
    {
        foreach (TextRowViewModel row in Rows)
        {
            row.CloseNote();
        }
    }

    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsSelected) && !IsSelected)
        {
            CloseEmptyNotes();
        }
    }

    /// <summary>
    /// Makes the views follow the core's rows. A view keeps its row while that is there; when the card was read again (undo, a guest's
    /// change), the views at the same places take the new rows, so only what differs is drawn anew.
    /// </summary>
    private void SyncRows()
    {
        Follow(Rows, ElementCore.Rows, CreateRow);
        OnRowsChanged();
    }

    protected void Follow<TOne>(ObservableCollection<TextRowViewModel> views, IReadOnlyList<TOne> rows, Func<TOne, TextRowViewModel> create)
        where TOne : TextRow
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(create);
        var kept = new HashSet<TextRow>(rows, ReferenceEqualityComparer.Instance);
        if (views.Count > 0 && !views.Any(r => kept.Contains(r.Row)))
        {
            TakeReadAgain(views, rows);
        }

        for (int i = views.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(views[i].Row))
            {
                views.RemoveAt(i);
            }
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (i < views.Count && ReferenceEquals(views[i].Row, rows[i]))
            {
                continue;
            }

            int at = IndexOf(views, rows[i], i + 1);
            if (at >= 0)
            {
                views.Move(at, i);
            }
            else
            {
                views.Insert(i, Track(create(rows[i])));
            }
        }
    }

    /// <summary>Gives the views new rows from both ends as long as the words are the same, and the views between the ones between.</summary>
    private static void TakeReadAgain(ObservableCollection<TextRowViewModel> views, IReadOnlyList<TextRow> rows)
    {
        int shared = Math.Min(views.Count, rows.Count);
        int top = 0;
        while (top < shared && IsSame(views[top].Row, rows[top]))
        {
            views[top].Row = rows[top];
            top++;
        }

        int bottom = 0;
        while (bottom < shared - top && IsSame(views[^(bottom + 1)].Row, rows[^(bottom + 1)]))
        {
            bottom++;
            views[^bottom].Row = rows[^bottom];
        }

        for (int i = top; i < shared - bottom; i++)
        {
            views[i].Row = rows[i];
        }

        static bool IsSame(TextRow a, TextRow b) => a.Text == b.Text && a.Note == b.Note;
    }

    private static int IndexOf(ObservableCollection<TextRowViewModel> views, TextRow row, int from)
    {
        for (int i = from; i < views.Count; i++)
        {
            if (ReferenceEquals(views[i].Row, row))
            {
                return i;
            }
        }

        return -1;
    }

    private TextRowViewModel Track(TextRowViewModel row)
    {
        row.Typed += OnRowsChanged;
        return row;
    }

    /// <summary>Mostly Arabic; code counts for nothing.</summary>
    private bool ReadsRightToLeft(string? title) => TextDirectionRules.DetectRightToLeft(
        title, string.Join('\n', ElementCore.Filled.SelectMany(r => new[] { r.Text, r.Note ?? string.Empty }).Where(t => !TextDirectionRules.IsCodeLine(t))));
}
