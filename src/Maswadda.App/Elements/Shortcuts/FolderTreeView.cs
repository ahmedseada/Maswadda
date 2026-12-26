using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.CanvasLayer;

namespace Maswadda.App.Elements;

/// <summary>
/// The frame of the folder view; its data context is a <see cref="FolderTreeViewModel"/>, which it activates only while it is
/// on the screen. A PNG export of the pad shows an empty area in its place: what a folder holds is not part of the pad.
/// </summary>
public sealed class FolderTreePanel : Border
{
    /// <summary>The format, next to that of files, by which a view knows its own drag.</summary>
    internal const string DragFormat = "Maswadda.FolderRow";

    private FolderTreeViewModel? _active;
    private IDisposable? _snapshot;

    public FolderTreePanel()
    {
        IsVisibleChanged += (_, _) => UpdateLifetime();
        DataContextChanged += (_, _) => UpdateLifetime();
        Loaded += (_, _) => UpdateLifetime();
        Unloaded += (_, _) => UpdateLifetime();
    }

    /// <summary>
    /// Called by the window before its own shortcuts: with the keyboard in a folder view, Ctrl+F finds in it, Escape leaves the
    /// search, and Delete does nothing, as the user would mean the file and not the card.
    /// </summary>
    public static bool TakesKey(Key key, ModifierKeys modifiers)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused || VisualTreeQueries.FindAncestor<FolderTreePanel>(focused) is not { DataContext: FolderTreeViewModel tree } panel)
        {
            return false;
        }

        switch (key, modifiers)
        {
            case (Key.F, ModifierKeys.Control):
                if (tree.IsSearchOpen)
                {
                    Find<FolderSearchBox>(panel)?.Focus();
                }

                tree.IsSearchOpen = true;
                return true;
            case (Key.Escape, ModifierKeys.None) when tree.IsSearchOpen:
                tree.IsSearchOpen = false;
                panel.Dispatcher.BeginInvoke(() => Find<FolderRowList>(panel, l => l.IsVisible)?.FocusRow(), DispatcherPriority.Loaded);
                return true;
            case (Key.Delete, _):
                return focused is not TextBox;
            default:
                return false;
        }
    }

    protected override void OnPreviewDragEnter(DragEventArgs e) => RefuseOwn(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => RefuseOwn(e);

    protected override void OnPreviewDrop(DragEventArgs e) => RefuseOwn(e);

    /// <summary>A file let go in the list it came from is no card.</summary>
    private void RefuseOwn(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DragFormat) && e.Data.GetData(DragFormat) as string == ((DataContext as FolderTreeViewModel)?.Root.Path))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void UpdateLifetime()
    {
        FolderTreeViewModel? wanted = IsLoaded && IsVisible ? DataContext as FolderTreeViewModel : null;
        if (wanted == _active)
        {
            return;
        }

        _active?.Deactivate();
        _snapshot?.Dispose();
        _snapshot = null;
        _active = wanted;
        if (wanted is not null)
        {
            _snapshot = CardSnapshotRegistry.Register(this, _ => Task.FromResult<ImageSource?>(Blank()));
            wanted.Activate();
        }
    }

    internal static T? Find<T>(DependencyObject parent, Func<T, bool>? fits = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if ((child is T match && fits?.Invoke(match) != false ? match : Find(child, fits)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private DrawingImage Blank()
    {
        var picture = new DrawingImage(new GeometryDrawing(TryFindResource("SurfaceBrush") as Brush ?? Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
        picture.Freeze();
        return picture;
    }
}

/// <summary>The rows of a folder view, with Explorer's mouse and keys: a click selects, a double-click or Enter opens.</summary>
public sealed class FolderRowList : ListBox
{
    private FolderRows? _rows;
    private FolderRow? _top;
    private bool _hadFocus;
    private Point? _pressed;

    static FolderRowList()
    {
        ItemsSourceProperty.OverrideMetadata(typeof(FolderRowList), new FrameworkPropertyMetadata((d, e) => ((FolderRowList)d).Follow(e.NewValue as FolderRows)));
    }

    private FolderTreeViewModel? Tree => DataContext as FolderTreeViewModel;

    internal void FocusRow()
    {
        if (SelectedItem is not null)
        {
            ScrollIntoView(SelectedItem);
            UpdateLayout();
        }

        ((ItemContainerGenerator.ContainerFromItem(SelectedItem ?? this) as UIElement) ?? this).Focus();
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (SelectedItem is not null)
        {
            ScrollIntoView(SelectedItem);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Tree is not { } tree || Keyboard.Modifiers != ModifierKeys.None)
        {
            base.OnKeyDown(e);
            return;
        }

        var row = SelectedItem as FolderRow;
        switch (e.Key)
        {
            case Key.Enter when row is not null:
                Run(tree.OpenAsync(row));
                break;
            case Key.Back when !tree.IsFinding:
                tree.Up();
                break;
            case Key.F5:
                Run(tree.RefreshAsync());
                break;
            case Key.Right when row is { IsEntry: true, IsFolder: true } && !tree.IsFinding:
                if (!row.IsOpen)
                {
                    tree.Toggle(row);
                }
                else if (Items.IndexOf(row) + 1 is var next && next < Items.Count && Items[next] is FolderRow { Parent: var parent } && parent == row)
                {
                    Select(next);
                }

                break;
            case Key.Left when row is not null && !tree.IsFinding:
                if (row.IsOpen)
                {
                    tree.Toggle(row);
                }
                else if (row.Parent is { } above && Items.IndexOf(above) is >= 0 and var index)
                {
                    Select(index);
                }

                break;
            default:
                base.OnKeyDown(e);
                e.Handled |= e.Key is Key.Up or Key.Down or Key.Left or Key.Right; // at an end they must not move the card
                return;
        }

        e.Handled = true;
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) is { } row && Tree is { } tree)
        {
            _pressed = null;
            e.Handled = true;
            Run(tree.OpenAsync(row));
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressed = RowAt(e.OriginalSource) is { IsEntry: true } ? e.GetPosition(this) : null;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_pressed is not { } start)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            return;
        }

        Vector moved = e.GetPosition(this) - start;
        if (SelectedItem is FolderRow { IsEntry: true } row &&
            (Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance))
        {
            _pressed = null;
            Mouse.Capture(null);
            DragDrop.DoDragDrop(this, DataOf(row, Tree?.Root.Path ?? string.Empty), DragDropEffects.Copy); // never a move
        }

        e.Handled = true; // a list would select the rows on the way
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        FolderRow? row = e.CursorLeft < 0 ? SelectedItem as FolderRow : RowAt(e.OriginalSource); // the menu key has no place
        if (row is null || Tree?.ActionsFor(row) is not { Count: > 0 } actions)
        {
            return; // the card's own menu
        }

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        ActionMenuBuilder.Populate(menu, actions);
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>What a drag of <paramref name="row"/> carries: the file, as from Explorer.</summary>
    internal static DataObject DataOf(FolderRow row, string root)
    {
        var data = new DataObject(DataFormats.FileDrop, new[] { row.Path });
        data.SetData(FolderTreePanel.DragFormat, root);
        return data;
    }

    private static FolderRow? RowAt(object source)
    {
        for (var at = source as DependencyObject; at is not null and not FolderRowList; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            switch (at)
            {
                case ButtonBase:
                    return null; // the arrow and "more" have their own click
                case ListBoxItem { DataContext: FolderRow row }:
                    return row;
            }
        }

        return null;
    }

    private void Select(int index)
    {
        SelectedIndex = index;
        FocusRow();
    }

    /// <summary>A failure must be seen by the app's own crash report, not lost with the task.</summary>
    private async void Run(Task task) => await task;

    // ---------------------------------------------------------------- the place while rows come and go

    private ScrollViewer? Scroller => FolderTreePanel.Find<ScrollViewer>(this);

    private void Follow(FolderRows? rows)
    {
        if (_rows is not null)
        {
            _rows.Changing -= Remember;
            _rows.Changed -= Restore;
        }

        _rows = rows;
        if (rows is not null)
        {
            rows.Changing += Remember;
            rows.Changed += Restore;
        }
    }

    private void Remember()
    {
        _hadFocus = IsKeyboardFocusWithin;
        // The list scrolls by rows, so its offset is the first one in view.
        _top = Scroller is { VerticalOffset: >= 1 } scroller && (int)scroller.VerticalOffset < Items.Count ? Items[(int)scroller.VerticalOffset] as FolderRow : null;
    }

    private void Restore()
    {
        if (_top is not null && Items.IndexOf(_top) is >= 0 and var index)
        {
            Scroller?.ScrollToVerticalOffset(index);
        }

        if (_hadFocus)
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Rows that went away take the keyboard with them; somebody who left meanwhile keeps it.
                if (!IsKeyboardFocusWithin && (Keyboard.FocusedElement is null or Window))
                {
                    FocusRow();
                }
            }, DispatcherPriority.Loaded);
        }
    }
}

/// <summary>The search box: has the keyboard as soon as it is there, and Down goes to the results.</summary>
public sealed class FolderSearchBox : TextBox
{
    public FolderSearchBox()
    {
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(() => Focus(), DispatcherPriority.Input);
            }
        };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key is Key.Down or Key.Enter && DataContext is FolderTreeViewModel { IsFinding: true, Results.Count: > 0 } tree
            && VisualTreeQueries.FindAncestor<FolderTreePanel>(this) is { } panel && FolderTreePanel.Find<FolderRowList>(panel, l => l.IsVisible) is { } list)
        {
            tree.SelectedResult ??= tree.Results[0];
            list.FocusRow();
            e.Handled = true;
        }
    }
}

/// <summary>
/// The body of the Folder card. It says whether there is room for the folder view, and while the card has no folder it takes
/// one that is dropped on it.
/// </summary>
public sealed class FolderCardPanel : Border
{
    private static readonly DependencyPropertyKey IsSmallKey = DependencyProperty.RegisterReadOnly(nameof(IsSmall), typeof(bool), typeof(FolderCardPanel), new PropertyMetadata(true));

    public static readonly DependencyProperty IsSmallProperty = IsSmallKey.DependencyProperty;

    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(FolderCardPanel));

    public FolderCardPanel()
    {
        AllowDrop = true;
    }

    public bool IsSmall => (bool)GetValue(IsSmallProperty);

    /// <summary>Gets the dropped path; null while the card has a folder, and a drop then makes a card as elsewhere.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        SetValue(IsSmallKey, finalSize.Height < 130 || finalSize.Width < 170);
        return base.ArrangeOverride(finalSize);
    }

    protected override void OnPreviewDragEnter(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (DropCommand is not null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } dropped)
        {
            e.Handled = true;
            DropCommand.Execute(dropped[0]);
        }
    }

    private void Accept(DragEventArgs e)
    {
        if (DropCommand is not null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
            e.Handled = true;
        }
    }
}
