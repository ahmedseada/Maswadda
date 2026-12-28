using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Maswadda.App.Elements;

/// <summary>
/// A list whose new rows come a few at a time, behind input: a large card shows dozens of text boxes at once, and the window answers
/// between them. Rows that go, or change their place, do so at once.
/// </summary>
public sealed class GradualList : ItemsControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(IEnumerable), typeof(GradualList), new PropertyMetadata(null, (d, e) => ((GradualList)d).OnSourceChanged(e)));

    private const int RowsAtOnce = 2;

    /// <summary>Behind this many rows none is in sight, so they cost nothing to add.</summary>
    private const int MostInSight = 80;

    private readonly ObservableCollection<object> _shown = [];
    private DispatcherOperation? _waiting;

    public GradualList()
    {
        ItemsSource = _shown;
        Loaded += (_, _) => Listen(on: true);
        Unloaded += (_, _) => Listen(on: false);
    }

    public IEnumerable? Source
    {
        get => (IEnumerable?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Adds the rows that still wait when <paramref name="row"/> is one of them, so that it can be scrolled to.</summary>
    internal void FillUpTo(object row)
    {
        if (IsWaiting(row))
        {
            Fill(int.MaxValue);
        }
    }

    internal bool IsWaiting(object row) => !_shown.Contains(row) && Source?.Cast<object>().Contains(row) == true;

    private void OnSourceChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyCollectionChanged before)
        {
            before.CollectionChanged -= OnRowsChanged;
        }

        if (IsLoaded)
        {
            Listen(on: true);
        }

        Fill(RowsAtOnce);
    }

    private void Listen(bool on)
    {
        if (Source is INotifyCollectionChanged rows)
        {
            rows.CollectionChanged -= OnRowsChanged;
            if (on)
            {
                rows.CollectionChanged += OnRowsChanged;
                FillLater(DispatcherPriority.Background);
            }
        }
    }

    /// <summary>Many rows can change at once (another phase, a paste), so the list follows once after them, before anything takes the cursor.</summary>
    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => FillLater(DispatcherPriority.DataBind);

    private void FillLater(DispatcherPriority priority)
    {
        if (_waiting is { Status: DispatcherOperationStatus.Pending } waiting)
        {
            waiting.Priority = waiting.Priority < priority ? priority : waiting.Priority;
            return;
        }

        _waiting = Dispatcher.BeginInvoke(priority, () => Fill(RowsAtOnce));
    }

    private void Fill(int room)
    {
        List<object> rows = [.. Source?.Cast<object>() ?? []];
        var kept = new HashSet<object>(rows, ReferenceEqualityComparer.Instance);
        for (int i = _shown.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(_shown[i]))
            {
                _shown.RemoveAt(i);
            }
        }

        var there = new HashSet<object>(_shown, ReferenceEqualityComparer.Instance);
        int at = 0;
        foreach (object row in rows)
        {
            if (at < _shown.Count && ReferenceEquals(_shown[at], row))
            {
                at++;
            }
            else if (there.Contains(row))
            {
                _shown.Move(_shown.IndexOf(row), at++);
            }
            else if (at >= MostInSight || room-- > 0)
            {
                _shown.Insert(at++, row);
            }
            else if (there.Count == 0)
            {
                break; // the rest of a list that is new waits as a whole
            }
        }

        if (_shown.Count < rows.Count)
        {
            FillLater(DispatcherPriority.Background);
        }
    }
}
