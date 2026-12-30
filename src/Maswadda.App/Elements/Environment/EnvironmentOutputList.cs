using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>
/// The output list. It stays at the end while <see cref="Follow"/> is set; scrolling up lets go, scrolling to the end takes hold again.
/// Dragging with the left button selects the lines from the first to the one under the mouse. While lines are selected it stays where it is.
/// </summary>
public sealed class EnvironmentOutputList : ListBox
{
    public static readonly DependencyProperty FollowProperty = DependencyProperty.Register(nameof(Follow), typeof(bool), typeof(EnvironmentOutputList),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((EnvironmentOutputList)d).ShowEnd()));

    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(nameof(CopyCommand), typeof(ICommand), typeof(EnvironmentOutputList));

    /// <summary>Selecting thousands of lines goes on in steps of this length, and the window answers in between.</summary>
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(15);

    private readonly DispatcherTimer _scrolling;
    private ScrollViewer? _scroller;
    private object? _top;
    private Drag? _drag;

    static EnvironmentOutputList()
    {
        // The window's own shortcuts see a key first: there Ctrl+A selects every card and Ctrl+C copies the card. This comes before them.
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (Keyboard.FocusedElement is DependencyObject focused && VisualTreeQueries.FindAncestor<EnvironmentOutputList>(focused) is { } list && list.TakesKey(e.Key))
            {
                e.Handled = true;
            }
        }));
    }

    public EnvironmentOutputList()
    {
        _scrolling = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        _scrolling.Tick += (_, _) => ScrollWithTheMouse();
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrolled));
        AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnPressed), handledEventsToo: true); // the line has handled it
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => Copy(), (_, e) => e.CanExecute = SelectedItems.Count > 0));
    }

    public bool Follow
    {
        get => (bool)GetValue(FollowProperty);
        set => SetValue(FollowProperty, value);
    }

    /// <summary>Ctrl+C (parameter: the selected lines).</summary>
    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    private bool IsHeld => _drag is not null || SelectedItems.Count > 0;

    private ScrollViewer? Scroller => _scroller ??= Find<ScrollViewer>(this);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _scroller = null;
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        bool hadKeyboard = IsKeyboardFocusWithin;
        base.OnItemsChanged(e);
        if (e.Action != NotifyCollectionChangedAction.Add)
        {
            if (hadKeyboard && !IsKeyboardFocused)
            {
                Focus(); // the line that had it is gone from the screen
            }

            FindDragAgain();
            if (IsHeld && _top is not null)
            {
                // The oldest lines went: what is on the screen stays there.
                Scroller?.ScrollToVerticalOffset(Math.Max(0, Items.IndexOf(_top)));
            }
        }

        ShowEnd();
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        RememberTop();
        ShowEnd();
    }

    /// <summary>Not the base's: its timer selects the one line that it scrolls to.</summary>
    protected override void OnIsMouseCapturedChanged(DependencyPropertyChangedEventArgs e)
    {
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is not { } drag)
        {
            base.OnMouseMove(e);
            return;
        }

        e.Handled = true;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            LetGo();
            return;
        }

        if (Lines() is not { } area)
        {
            return;
        }

        Point at = e.GetPosition(area);
        if (!drag.HasMoved && Math.Abs(at.Y - drag.Start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (!drag.HasMoved && !drag.Before.Contains(drag.FirstItem) && !SelectedItems.Contains(drag.FirstItem))
        {
            SelectedItems.Add(drag.FirstItem); // a click with Ctrl let go of it
        }

        drag.HasMoved = true;
        drag.Outside = at.Y < 0 ? at.Y : Math.Max(0, at.Y - area.ActualHeight);
        _scrolling.IsEnabled = drag.Outside != 0;
        SelectTo(LineAt(area, at));
    }

    /// <summary>The mouse belongs to the list now, and the pad would zoom.</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_drag is { } drag && Scroller is { } scroller)
        {
            drag.HasMoved = true;
            ScrollBy(scroller, drag, e.Delta < 0 ? SystemParameters.WheelScrollLines : -SystemParameters.WheelScrollLines);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is not null)
        {
            LetGo();
            e.Handled = true;
        }

        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!IsMouseCaptured)
        {
            LetGo();
        }
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (IsInScrollBar(e.OriginalSource))
        {
            return;
        }

        bool byKey = e.CursorLeft < 0;
        var menu = new ContextMenu
        {
            PlacementTarget = byKey && Keyboard.FocusedElement is ListBoxItem line ? line : this,
            Placement = byKey ? PlacementMode.Bottom : PlacementMode.MousePoint
        };
        ActionMenuBuilder.Populate(menu,
        [
            new ActionDescriptor("output.copy", "Copy", new RelayCommand(Copy)) { Shortcut = "Ctrl+C", IsEnabled = SelectedItems.Count > 0 },
            new ActionDescriptor("output.selectAll", "Select All", new RelayCommand(SelectAll)) { Shortcut = "Ctrl+A", IsEnabled = Items.Count > 0 }
        ]);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static bool IsInScrollBar(object source) => source is DependencyObject part && VisualTreeQueries.FindAncestor<ScrollBar>(part) is not null;

    private void Copy() => CopyCommand?.Execute(SelectedItems);

    private bool TakesKey(Key key)
    {
        switch (key, Keyboard.Modifiers)
        {
            case (Key.Escape, _) when _drag is not null:
                EndDrag();
                return true;
            case (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift, _):
                return false;
            case (not Key.C, _) when _drag is not null:
                return true; // End, for one, would select the last line only
            case (Key.Escape, ModifierKeys.None) when SelectedItems.Count > 0:
                UnselectAll();
                return true;
            case (Key.C, ModifierKeys.Control) when SelectedItems.Count > 0:
                Copy();
                return true;
            case (Key.A, ModifierKeys.Control):
                SelectAll();
                return true;
            default:
                return false;
        }
    }

    // ---------------------------------------------------------------- dragging

    /// <summary>The line under the mouse has already done what a click does, also with Shift and Ctrl.</summary>
    private void OnPressed(object sender, MouseButtonEventArgs e)
    {
        if (IsInScrollBar(e.OriginalSource))
        {
            return;
        }

        if (ContainerFromElement(this, (DependencyObject)e.OriginalSource) is not ListBoxItem line)
        {
            UnselectAll();
            return;
        }

        // The line has taken the mouse for the list and its lines, and then each line that the mouse enters becomes the only one.
        ReleaseMouseCapture();
        if (Lines() is not { } area || !CaptureMouse())
        {
            return;
        }

        int at = ItemContainerGenerator.IndexFromContainer(line);
        int first = at;
        if (Keyboard.Modifiers == ModifierKeys.Shift && SelectedItems.Count > 1)
        {
            // Shift has selected all from an earlier line to this one: the drag goes on from there.
            int others = SelectedItems.Count - 1;
            first = Math.Clamp(at > 0 && SelectedItems.Contains(Items[at - 1]) ? at - others : at + others, 0, Items.Count - 1);
        }

        HashSet<object> before = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? [.. SelectedItems.Cast<object>()] : [];
        _drag = new Drag(Items[first], before, e.GetPosition(area)) { First = first, Last = at, Goal = at, LastItem = Items[at] };
    }

    /// <summary>The button is up. What the mouse passed is still selected to the end.</summary>
    private void LetGo()
    {
        if (_drag is { } drag && drag.Goal != drag.Last)
        {
            (drag.IsOver, drag.Outside) = (true, 0);
            _scrolling.Stop();
            ReleaseMouseCapture();
            return;
        }

        EndDrag();
    }

    private void EndDrag()
    {
        if (_drag is null)
        {
            return;
        }

        _drag = null;
        _scrolling.Stop();
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        ShowEnd();
    }

    private void ScrollWithTheMouse()
    {
        if (_drag is not { Outside: not 0 } drag || Scroller is not { } scroller)
        {
            _scrolling.Stop();
            return;
        }

        // The further away the mouse is, the faster.
        double step = Math.Sign(drag.Outside) * Math.Min(Math.Max(1, scroller.ViewportHeight), 1 + Math.Floor(Math.Abs(drag.Outside) / 12));
        ScrollBy(scroller, drag, step);
    }

    private void ScrollBy(ScrollViewer scroller, Drag drag, double lines)
    {
        double offset = Math.Clamp(scroller.VerticalOffset + lines, 0, scroller.ScrollableHeight);
        scroller.ScrollToVerticalOffset(offset);
        scroller.UpdateLayout(); // the lines have their rows, see GoOn
        SelectTo(drag.Outside > 0 || (drag.Outside == 0 && lines > 0) ? (int)(offset + scroller.ViewportHeight - 1) : (int)offset);
    }

    /// <summary>The line at this height; above and below the list the first and the last one that is shown.</summary>
    private int LineAt(FrameworkElement area, Point at)
    {
        var inside = new Point(Math.Clamp(at.X, 0, Math.Max(0, area.ActualWidth - 1)), Math.Clamp(at.Y, 0, Math.Max(0, area.ActualHeight - 1)));
        return area.InputHitTest(inside) is DependencyObject hit && ContainerFromElement(this, hit) is { } line ? ItemContainerGenerator.IndexFromContainer(line) : Items.Count - 1;
    }

    private void SelectTo(int line)
    {
        if (_drag is not { IsOver: false } drag || Items.Count == 0)
        {
            return;
        }

        bool isAtWork = drag.Goal != drag.Last;
        drag.Goal = Math.Clamp(line, 0, Items.Count - 1);
        if (!isAtWork)
        {
            GoOn(drag);
        }
    }

    /// <summary>Line by line to where the mouse is: away from the first line selects, back to it lets go.</summary>
    private void GoOn(Drag drag)
    {
        long since = Stopwatch.GetTimestamp();
        while (ReferenceEquals(_drag, drag) && drag.Last != drag.Goal)
        {
            if (Stopwatch.GetElapsedTime(since) > Step)
            {
                Dispatcher.InvokeAsync(() => GoOn(drag), DispatcherPriority.Background);
                return;
            }

            int next = drag.Last + Math.Sign(drag.Goal - drag.Last);
            bool grows = Math.Abs(next - drag.First) > Math.Abs(drag.Last - drag.First);
            int changed = grows ? next : drag.Last;
            object line = Items[changed];
            (drag.Last, drag.LastItem) = (next, Items[next]);
            if (drag.Before.Contains(line))
            {
                continue;
            }

            if (ItemContainerGenerator.ContainerFromIndex(changed) is ListBoxItem shown)
            {
                shown.SetCurrentValue(ListBoxItem.IsSelectedProperty, grows); // the list looks for a line without its row, which takes long in a long list
            }
            else if (grows)
            {
                SelectedItems.Add(line);
            }
            else
            {
                SelectedItems.Remove(line);
            }
        }

        if (drag.IsOver && ReferenceEquals(_drag, drag))
        {
            EndDrag();
        }
    }

    /// <summary>Lines came or went before those of the drag.</summary>
    private void FindDragAgain()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        (int first, int last) = (Items.IndexOf(drag.FirstItem), Items.IndexOf(drag.LastItem));
        if (last < 0)
        {
            EndDrag();
            return;
        }

        int goal = Math.Clamp(drag.Goal + last - drag.Last, 0, Items.Count - 1);
        (drag.First, drag.Last, drag.Goal) = (Math.Max(0, first), last, goal);
        drag.FirstItem = Items[drag.First];
        var selected = SelectedItems.Cast<object>().ToHashSet();
        for (int i = Math.Min(drag.First, last); drag.HasMoved && i <= Math.Max(drag.First, last); i++)
        {
            if (!selected.Contains(Items[i]))
            {
                SelectedItems.Add(Items[i]); // it came in between
            }
        }
    }

    // ---------------------------------------------------------------- scrolling

    /// <summary>What shows the lines, without the scroll bars.</summary>
    private ScrollContentPresenter? Lines() => Find<ScrollContentPresenter>(this);

    private void RememberTop() => _top = IsHeld && Scroller is { } scroller && (int)scroller.VerticalOffset is var top && top < Items.Count ? Items[top] : null;

    private void ShowEnd()
    {
        if (Follow && !IsHeld && Items.Count > 0)
        {
            Scroller?.ScrollToEnd();
        }
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e)
    {
        // Only the user moves it without a change of its content or size.
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.VerticalChange != 0)
        {
            bool isAtEnd = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1;
            if (isAtEnd || !IsHeld) // held lines are not at the end for long, and then it goes on as before
            {
                SetCurrentValue(FollowProperty, isAtEnd);
            }
        }
        else if (e.ExtentHeightChange != 0)
        {
            ShowEnd();
        }

        RememberTop();
    }

    private static T? Find<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } found || (found = Find<T>(child)!) is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <param name="before">What was selected before, with Ctrl: it stays.</param>
    private sealed class Drag(object first, HashSet<object> before, Point start)
    {
        public object FirstItem { get; set; } = first;

        public required object LastItem { get; set; }

        public required int First { get; set; }

        /// <summary>The selection reaches to here, on its way to <see cref="Goal"/>.</summary>
        public required int Last { get; set; }

        public required int Goal { get; set; }

        public HashSet<object> Before { get; } = before;

        public Point Start { get; } = start;

        public bool HasMoved { get; set; }

        public bool IsOver { get; set; }

        /// <summary>How far the mouse is above (less than 0) or below the lines.</summary>
        public double Outside { get; set; }
    }
}
