using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Maswadda.App.Actions;
using Maswadda.Application.Todos;

namespace Maswadda.App.Elements;

public abstract record TodoRow;

/// <summary>A file, above its lines.</summary>
public sealed record TodoFileRow(string File, int Count) : TodoRow;

/// <summary>One line of a file.</summary>
public sealed record TodoHitRow(string File, TodoHit Hit) : TodoRow
{
    public int Line => Hit.Line;

    public string Text => Hit.Text;

    public string Tip => $"{File}:{Line}\n{Text}";
}

/// <summary>The rows of the list. Many at once are told as one change.</summary>
public sealed class TodoRows : ObservableCollection<TodoRow>
{
    private const int MostSingleChanges = 50;

    public void Append(IReadOnlyList<TodoRow> rows)
    {
        if (rows.Count <= MostSingleChanges)
        {
            foreach (TodoRow row in rows)
            {
                Add(row);
            }
        }
        else
        {
            ((List<TodoRow>)Items).AddRange(rows);
            TellAll();
        }
    }

    public void Replace(IReadOnlyList<TodoRow> rows)
    {
        if (Count > 0 || rows.Count > 0)
        {
            Items.Clear();
            ((List<TodoRow>)Items).AddRange(rows);
            TellAll();
        }
    }

    private void TellAll()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>The list, with a menu for the line under the mouse or the keyboard; elsewhere the card's own menu opens.</summary>
public sealed class TodoList : ListBox
{
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TodoHitRow row || DataContext is not TodoFinderElementViewModel card || card.ActionsFor(row) is not { Count: > 0 } actions)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        ActionMenuBuilder.Populate(menu, actions);
        menu.IsOpen = true;
        e.Handled = true;
    }
}
