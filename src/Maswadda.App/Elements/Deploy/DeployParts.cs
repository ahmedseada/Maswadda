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

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(4);

    private const double WideFrom = 360;

    private bool _wasSeen;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = Every };

    public DeployPanel()
    {
        AllowDrop = true;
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

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width))
        {
            SetValue(IsWideProperty, constraint.Width >= WideFrom);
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
public sealed class DeployRowPanel : DockPanel
{
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (DataContext is not IDeployMenu row || row.BuildMenu() is not { Count: > 0 } actions)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        ActionMenuBuilder.Populate(menu, actions);
        menu.IsOpen = true;
        e.Handled = true;
    }
}
