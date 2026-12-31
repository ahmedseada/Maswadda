using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Behaviors;

namespace Maswadda.App.Elements;

/// <summary>An app on the map: a click shows it among the apps, and it can be dragged onto a website or pool.</summary>
public sealed class DeployMapTile : Button
{
    private Point? _pressed;

    public DeployMapTile() => SetResourceReference(StyleProperty, "DeployMapTileStyle");

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressed = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not { } start || DataContext is not DeployMapApp app)
        {
            return;
        }

        Vector moved = e.GetPosition(this) - start;
        if ((Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) || !app.Map.Start(app))
        {
            return;
        }

        _pressed = null;
        ReleaseMouseCapture(); // otherwise letting it go would be a click
        DragDropEffects done = DragDropEffects.None;
        try
        {
            done = DragDrop.DoDragDrop(this, new DataObject(DeployMapView.Format, app), DragDropEffects.Move);
        }
        finally
        {
            app.Map.End(isMoved: done == DragDropEffects.Move);
        }
    }

    protected override void OnClick()
    {
        DeployPanel? card = VisualTreeQueries.FindAncestor<DeployPanel>(this);
        base.OnClick();
        if (card is not null && DataContext is DeployMapApp app)
        {
            // The list is not drawn before. There the app gets the keyboard.
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (FolderTreePanel.Find<DeployAppPanel>(card, p => p.DataContext == app.Row && p.IsVisible) is { } there)
                {
                    there.BringIntoView();
                    FolderTreePanel.Find<Button>(there, b => AutomationProperties.GetHelpText(b) == "Opens the setup")?.Focus();
                }
            }, DispatcherPriority.Background);
        }
    }
}

/// <summary>Around the map: it finds what an app is held over.</summary>
public sealed class DeployMapView : Decorator
{
    internal const string Format = "Maswadda.DeployMapApp";

    private const double Edge = 24;

    public DeployMapView() => AllowDrop = true;

    private DeployMap? Map => DataContext as DeployMap;

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (AppOf(e) is null)
        {
            return;
        }

        (DeployMapSite? site, DeployMapPool? pool) = At(e.OriginalSource as DependencyObject);
        e.Effects = Map!.Over(site, pool) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (Child is ScrollViewer viewer)
        {
            double y = e.GetPosition(viewer).Y;
            if (y < Edge)
            {
                viewer.LineUp();
            }
            else if (y > viewer.ActualHeight - Edge)
            {
                viewer.LineDown();
            }
        }
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        if (AppOf(e) is not null && !new Rect(RenderSize).Contains(e.GetPosition(this)))
        {
            Map!.Over(null, null);
        }
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (AppOf(e) is not { } app)
        {
            return;
        }

        (DeployMapSite? site, DeployMapPool? pool) = At(e.OriginalSource as DependencyObject);
        bool can = Map!.Over(site, pool);
        e.Effects = can ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (can)
        {
            // The mouse is let go first: a question comes.
            _ = Dispatcher.InvokeAsync(() => app.Map.Card.MoveOnMapAsync(app, site!.Name, pool?.Name), DispatcherPriority.Background);
        }
    }

    /// <summary>An app of this map; one of another card stays there.</summary>
    private DeployMapApp? AppOf(DragEventArgs e) => e.Data.GetDataPresent(Format) && e.Data.GetData(Format) is DeployMapApp app && app.Map == Map ? app : null;

    /// <summary>The website and the pool around what is under the mouse.</summary>
    internal static (DeployMapSite? Site, DeployMapPool? Pool) At(DependencyObject? under)
    {
        DeployMapPool? pool = null;
        for (DependencyObject? at = under; at is not null and not DeployMapView; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            object? here = (at as FrameworkElement)?.DataContext;
            pool ??= here as DeployMapPool;
            if (here is DeployMapSite site)
            {
                return (site, pool);
            }
        }

        return (null, null);
    }
}
