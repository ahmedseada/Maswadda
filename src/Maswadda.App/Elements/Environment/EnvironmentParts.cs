using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;

namespace Maswadda.App.Elements;

/// <summary>
/// The body of the Environment card: takes dropped files, folders and links, and says what fits its width. The columns go
/// in this order: publish, running time, restart, port, state text. What is left out is in the row's menu or setup.
/// </summary>
public sealed class EnvironmentPanel : Border
{
    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(EnvironmentPanel));
    public static readonly DependencyProperty HasRemoveProperty = Flag(nameof(HasRemove));
    public static readonly DependencyProperty HasPublishProperty = Flag(nameof(HasPublish));
    public static readonly DependencyProperty HasTimeProperty = Flag(nameof(HasTime));
    public static readonly DependencyProperty HasRestartProperty = Flag(nameof(HasRestart));
    public static readonly DependencyProperty HasPortProperty = Flag(nameof(HasPort));
    public static readonly DependencyProperty HasStateProperty = Flag(nameof(HasState));

    public EnvironmentPanel()
    {
        AllowDrop = true;
        CardLinePanel.Watch(this);
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button button && DataContext is EnvironmentElementViewModel card && button.Command == card.UndoRemoveCommand
                && FolderTreePanel.Find<ItemsControl>(this, l => ReferenceEquals(l.ItemsSource, card.Rows)) is { } list)
            {
                CardLinePanel.FocusNew(list);
            }
        }), handledEventsToo: true);
    }

    /// <summary>Gets the dropped paths and addresses as an <see cref="IReadOnlyList{T}"/> of text.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    /// <summary>A narrower card has it in the setup and the menu.</summary>
    public bool HasRemove => (bool)GetValue(HasRemoveProperty);

    public bool HasPublish => (bool)GetValue(HasPublishProperty);

    public bool HasTime => (bool)GetValue(HasTimeProperty);

    public bool HasRestart => (bool)GetValue(HasRestartProperty);

    public bool HasPort => (bool)GetValue(HasPortProperty);

    public bool HasState => (bool)GetValue(HasStateProperty);

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width))
        {
            SetValue(HasRemoveProperty, constraint.Width >= 430);
            SetValue(HasPublishProperty, constraint.Width >= 405);
            SetValue(HasTimeProperty, constraint.Width >= 380);
            SetValue(HasRestartProperty, constraint.Width >= 325);
            SetValue(HasPortProperty, constraint.Width >= 295);
            SetValue(HasStateProperty, constraint.Width >= 235);
        }

        return base.MeasureOverride(constraint);
    }

    // The preview events come before those of a row, which knows only the drag of another row, and of the pad.
    protected override void OnPreviewDragEnter(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (IsService(e.Data))
        {
            e.Handled = true;
            DropCommand?.Execute(Read(e.Data));
        }
    }

    internal static bool IsService(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent("UniformResourceLocatorW");

    internal static IReadOnlyList<string> Read(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files;
        }

        return data.GetData("UniformResourceLocatorW") is Stream link
            ? [new StreamReader(link, System.Text.Encoding.Unicode).ReadToEnd().Split('\0')[0]]
            : [];
    }

    private static void Accept(DragEventArgs e)
    {
        if (IsService(e.Data))
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
            e.Handled = true;
        }
    }

    private static DependencyProperty Flag(string name) => DependencyProperty.Register(name, typeof(bool), typeof(EnvironmentPanel), new PropertyMetadata(true));
}

/// <summary>One service: its right-click menu is the row's, not the card's.</summary>
public sealed class EnvironmentRowPanel : CardLinePanel
{
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (DataContext is not EnvironmentServiceRow row)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        MenuOpens();
        ActionMenuBuilder.Populate(menu, row.BuildMenu());
        menu.IsOpen = true;
        e.Handled = true;
    }
}

/// <summary>The output list. It stays at the end while <see cref="Follow"/> is set; scrolling up lets go, scrolling to the end takes hold again.</summary>
public sealed class EnvironmentOutputList : ListBox
{
    public static readonly DependencyProperty FollowProperty = DependencyProperty.Register(nameof(Follow), typeof(bool), typeof(EnvironmentOutputList),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((EnvironmentOutputList)d).ShowEnd()));

    public EnvironmentOutputList()
    {
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrolled));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopyCommand?.Execute(SelectedItems), (_, e) => e.CanExecute = SelectedItems.Count > 0));
    }

    public bool Follow
    {
        get => (bool)GetValue(FollowProperty);
        set => SetValue(FollowProperty, value);
    }

    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(nameof(CopyCommand), typeof(ICommand), typeof(EnvironmentOutputList));

    /// <summary>Ctrl+C (parameter: the selected lines).</summary>
    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        ShowEnd();
    }

    private void ShowEnd()
    {
        if (Follow && Items.Count > 0 && FindScroller(this) is { } scroller)
        {
            scroller.ScrollToEnd();
        }
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e)
    {
        // Only the user moves it without a change of its content or size.
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.VerticalChange != 0)
        {
            SetCurrentValue(FollowProperty, e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1);
        }
        else if (Follow && e.ExtentHeightChange != 0)
        {
            ShowEnd();
        }
    }

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child as ScrollViewer is { } found || (found = FindScroller(child)!) is not null)
            {
                return found;
            }
        }

        return null;
    }
}
