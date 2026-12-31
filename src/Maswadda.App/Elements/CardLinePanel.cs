using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Behaviors;

namespace Maswadda.App.Elements;

/// <summary>A line that the user can take off its card.</summary>
public interface ICardLine
{
    ICommand RemoveCommand { get; }

    /// <summary>Null when it can be removed now.</summary>
    string? WhyNotRemoved { get; }

    /// <summary>The Delete key was pressed and it can't be removed: the card says why.</summary>
    void SayWhyNotRemoved();
}

/// <summary>
/// The panel of one line of a card. Delete is for the line that has the keyboard and never for the whole card. After a removal the next
/// line gets the keyboard, so a second Delete doesn't reach the card either.
/// </summary>
public abstract class CardLinePanel : DockPanel
{
    private static Action? _stopFollowing;

    /// <summary>For the card around the lines: a remove button of a line can also be in the setup under it.</summary>
    internal static void Watch(UIElement card) => card.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
    {
        if (e.OriginalSource is Button { DataContext: ICardLine line } button && button.Command == line.RemoveCommand)
        {
            LineOf(button)?.Follow(line);
        }
    }), handledEventsToo: true);

    /// <summary>The menu of the line opens, and "Remove" is in it.</summary>
    protected void MenuOpens()
    {
        if (DataContext is ICardLine line)
        {
            Follow(line);
        }
    }

    /// <summary>A window asks this before its own shortcuts, which would delete or rename the card.</summary>
    public static bool TakesKey(Key key, ModifierKeys modifiers, bool isRepeat)
    {
        if (modifiers != ModifierKeys.None || key is not (Key.Delete or Key.F2) || Keyboard.FocusedElement is not DependencyObject focused
            || VisualTreeQueries.IsTextInput(Keyboard.FocusedElement) || LineOf(focused) is not { } panel)
        {
            return false;
        }

        if (key == Key.F2)
        {
            KeyBinding? own = (focused as UIElement)?.InputBindings.OfType<KeyBinding>().FirstOrDefault(b => b.Key == key && b.Modifiers == modifiers);
            own?.Command?.Execute(own.CommandParameter);
            return own is not null;
        }

        if (!isRepeat && panel.DataContext is ICardLine line) // a held key would empty the card
        {
            if (line.WhyNotRemoved is not null)
            {
                line.SayWhyNotRemoved();
            }
            else
            {
                panel.Follow(line);
                line.RemoveCommand.Execute(null);
            }
        }

        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = e.Handled || (e.Key == Key.Delete && TakesKey(e.Key, Keyboard.Modifiers, e.IsRepeat));
    }

    /// <summary>The line around <paramref name="element"/>, also from the setup that is open under it.</summary>
    private static CardLinePanel? LineOf(DependencyObject element)
    {
        for (DependencyObject? at = element; at is not null and not ElementChrome; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if ((at as CardLinePanel ?? (at as StackPanel)?.Children.OfType<CardLinePanel>().FirstOrDefault()) is { } panel)
            {
                return panel;
            }
        }

        return null;
    }

    private void Follow(ICardLine line)
    {
        _stopFollowing?.Invoke();
        if (TemplatedParent is not { } container || ItemsControl.ItemsControlFromItemContainer(container) is not { } list)
        {
            return;
        }

        int at = list.Items.IndexOf(line);
        var changes = (INotifyCollectionChanged)list.Items;
        changes.CollectionChanged += OnChanged;
        _stopFollowing = () =>
        {
            changes.CollectionChanged -= OnChanged;
            _stopFollowing = null;
        };

        void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => list.Dispatcher.BeginInvoke(() =>
        {
            if (list.Items.Contains(line))
            {
                return;
            }

            changes.CollectionChanged -= OnChanged;
            FocusNear(list, at);
        }, DispatcherPriority.Loaded);
    }

    private static void FocusNear(ItemsControl list, int at)
    {
        // The user went on in another card, or types.
        if (Keyboard.FocusedElement is DependencyObject now && (VisualTreeQueries.IsTextInput(Keyboard.FocusedElement) || (ElementChrome.GetOwner(now) is { } owner && owner != ElementChrome.GetOwner(list))))
        {
            return;
        }

        // The one after it, or else the one before it. A list can have a heading between its lines, which takes no keyboard.
        at = Math.Clamp(at, 0, list.Items.Count);
        _ = Enumerable.Range(at, list.Items.Count - at).Concat(Enumerable.Range(0, at).Reverse()).Any(i => Focus(list, i));
    }

    private static bool Focus(ItemsControl list, int at) =>
        list.ItemContainerGenerator.ContainerFromIndex(at) is { } line && FolderTreePanel.Find<Button>(line, b => AutomationProperties.GetHelpText(b) == "Opens the setup")?.Focus() == true;

    /// <summary>The next new line gets the keyboard: the button that brings it back may go away with it.</summary>
    internal static void FocusNew(ItemsControl list)
    {
        object[] before = [.. list.Items.Cast<object>()];
        var changes = (INotifyCollectionChanged)list.Items;
        _stopFollowing?.Invoke();
        changes.CollectionChanged += OnChanged;
        _stopFollowing = () =>
        {
            changes.CollectionChanged -= OnChanged;
            _stopFollowing = null;
        };

        void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => list.Dispatcher.BeginInvoke(() =>
        {
            if (list.Items.Cast<object>().FirstOrDefault(i => !before.Contains(i)) is { } added)
            {
                changes.CollectionChanged -= OnChanged;
                Focus(list, list.Items.IndexOf(added));
            }
        }, DispatcherPriority.Loaded);
    }
}
