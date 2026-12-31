using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;

namespace Maswadda.App.Elements;

/// <summary>
/// The body of the Deploy card: takes dropped folders, says what fits its width, and asks for the state again every few seconds, but only
/// while somebody can see the card.
/// </summary>
public sealed class DeployPanel : Border
{
    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(DeployPanel));
    public static readonly DependencyProperty RefreshCommandProperty = DependencyProperty.Register(nameof(RefreshCommand), typeof(ICommand), typeof(DeployPanel));
    public static readonly DependencyProperty WatchCommandProperty = DependencyProperty.Register(nameof(WatchCommand), typeof(ICommand), typeof(DeployPanel));
    public static readonly DependencyProperty IsWideProperty = DependencyProperty.Register(nameof(IsWide), typeof(bool), typeof(DeployPanel), new PropertyMetadata(true));
    public static readonly DependencyProperty IsRoomyProperty = DependencyProperty.Register(nameof(IsRoomy), typeof(bool), typeof(DeployPanel), new PropertyMetadata(true));

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(4);

    private const double WideFrom = 360, RoomyFrom = 420;

    private bool _wasSeen;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = Every };

    public DeployPanel()
    {
        AllowDrop = true;
        CardLinePanel.Watch(this);
        _timer.Tick += (_, _) => Look();
        Loaded += (_, _) => _ = Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded)
            {
                _timer.Start();
                Look();
            }
        }, DispatcherPriority.Background);
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _wasSeen = false;
        };
    }

    /// <summary>Gets the dropped paths as an <see cref="IReadOnlyList{T}"/> of text.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    /// <summary>Asked when the card comes into view.</summary>
    public ICommand? RefreshCommand
    {
        get => (ICommand?)GetValue(RefreshCommandProperty);
        set => SetValue(RefreshCommandProperty, value);
    }

    /// <summary>Asked every few seconds while the card stays in view.</summary>
    public ICommand? WatchCommand
    {
        get => (ICommand?)GetValue(WatchCommandProperty);
        set => SetValue(WatchCommandProperty, value);
    }

    /// <summary>There is place for the addresses.</summary>
    public bool IsWide => (bool)GetValue(IsWideProperty);

    /// <summary>There is place for every button of a row beside the project's name.</summary>
    public bool IsRoomy => (bool)GetValue(IsRoomyProperty);

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width))
        {
            SetValue(IsWideProperty, constraint.Width >= WideFrom);
            SetValue(IsRoomyProperty, constraint.Width >= RoomyFrom);
        }

        return base.MeasureOverride(constraint);
    }

    protected override void OnPreviewDragEnter(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && DropCommand?.CanExecute(null) == true)
        {
            e.Handled = true;
            DropCommand.Execute(e.Data.GetData(DataFormats.FileDrop) as string[]);
        }
    }

    private void Accept(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && DropCommand?.CanExecute(null) == true)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Look()
    {
        bool isSeen = IsVisible && PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root && root is not Window { WindowState: WindowState.Minimized }
            && TransformToAncestor(root).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(root.RenderSize));
        if (isSeen)
        {
            (_wasSeen ? WatchCommand : RefreshCommand)?.Execute(null);
        }

        _wasSeen = isSeen;
    }
}

/// <summary>Something with a menu of its own.</summary>
public interface IDeployMenu
{
    IReadOnlyList<ActionDescriptor> BuildMenu();
}

/// <summary>One line of the card: its right-click menu is the line's, not the card's.</summary>
public sealed class DeployRowPanel : CardLinePanel
{
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (DataContext is not IDeployMenu row || row.BuildMenu() is not { Count: > 0 } actions)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        MenuOpens();
        ActionMenuBuilder.Populate(menu, actions);
        menu.IsOpen = true;
        e.Handled = true;
    }
}

/// <summary>
/// The box with a project's name. The card draws its rows again while something runs, so what is typed stays until it is taken: with Enter
/// or when the box is left. Escape brings the old name back.
/// </summary>
public sealed class DeployNameBox : TextBox
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(DeployNameBox), new PropertyMetadata(string.Empty, (d, _) => ((DeployNameBox)d).Take()));
    public static readonly DependencyProperty CommitCommandProperty = DependencyProperty.Register(nameof(CommitCommand), typeof(ICommand), typeof(DeployNameBox));
    public static readonly DependencyProperty IsAskedProperty = DependencyProperty.Register(nameof(IsAsked), typeof(bool), typeof(DeployNameBox),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((DeployNameBox)d).FocusLater()));

    public DeployNameBox() => Loaded += (_, _) => FocusLater();

    /// <summary>The name now.</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Gets the typed name.</summary>
    public ICommand? CommitCommand
    {
        get => (ICommand?)GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
    }

    /// <summary>The user wants to type here; it goes back to false when the box has the keyboard.</summary>
    public bool IsAsked
    {
        get => (bool)GetValue(IsAskedProperty);
        set => SetValue(IsAskedProperty, value);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter)
        {
            Commit();
            SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Text != Value)
        {
            Text = Value;
            SelectAll();
            e.Handled = true;
        }
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Commit();
        _ = Dispatcher.InvokeAsync(Take, DispatcherPriority.Background); // a name that was refused goes back
    }

    private void Commit()
    {
        if (Text != Value)
        {
            CommitCommand?.Execute(Text);
        }
    }

    private void Take()
    {
        if (!IsKeyboardFocused)
        {
            Text = Value;
        }
    }

    private void FocusLater()
    {
        if (IsAsked)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (IsAsked && IsVisible && Focus())
                {
                    SelectAll();
                    IsAsked = false;
                }
            }, DispatcherPriority.Input);
        }
    }
}
