using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;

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

    /// <summary>There is place for the buttons of an app beside its name. Otherwise they are in its menu.</summary>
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
public class DeployRowPanel : CardLinePanel
{
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (DataContext is not IDeployMenu row || row.BuildMenu() is not { Count: > 0 } actions)
        {
            return;
        }

        MenuOpens();
        DeployMenuButton.Show(actions, this, PlacementMode.MousePoint);
        e.Handled = true;
    }
}

/// <summary>
/// One app of the list. A click with Ctrl or Shift chooses it, a click beside its buttons opens or closes it, and it can be dragged by
/// every place that is no button.
/// </summary>
public sealed class DeployAppPanel : DeployRowPanel
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(DeployAppPanel));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(DeployAppPanel));

    private bool _isPressed;
    private DeployPlaceInLine _openStop;
    private bool _isNameClicked;
    private bool _hadKeyboard;

    public DeployAppPanel()
    {
        Background = Brushes.Transparent;
        MouseEnter += (_, _) => Look();
        MouseLeave += (_, _) =>
        {
            _isPressed = false;
            Look();
        };
        IsKeyboardFocusWithinChanged += (_, _) => Look();
        DataContextChanged += (_, _) => Look();
        Unloaded += (_, _) => Look();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            _isNameClicked = e.OriginalSource is Button button && IsName(button);
            if (_isNameClicked)
            {
                _ = Dispatcher.InvokeAsync(ToggleOpen, DispatcherPriority.Background);
            }
        }));
    }

    private static bool IsName(Button button) => AutomationProperties.GetHelpText(button) == "Opens the setup";

    /// <summary>The mouse is over it or the keyboard is in it, so its buttons show.</summary>
    public bool IsActive => (bool)GetValue(IsActiveProperty);

    /// <summary>The whole pipeline shows, not only a line.</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (e.ClickCount == 2 && _isNameClicked && DataContext is DeployRow named)
        {
            _isNameClicked = false;
            named.RenameCommand.Execute(null); // the first click changed what is under the mouse, so the name's button never gets the second
            e.Handled = true;
        }
        else if (Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Shift && DataContext is DeployRow row && VisualTreeQueries.FindAncestor<DeployAppList>(this) is not null)
        {
            row.Choose(isRange: Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
    }

    /// <summary>The pad would drag the card.</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _isPressed = !e.Handled;
        if (!e.Handled && ElementChrome.GetOwner(this) is { IsSelected: false, Host: { } host } card)
        {
            host.SelectElement(card);
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isPressed && !e.Handled && DataContext is DeployRow row && VisualTreeQueries.FindAncestor<DeployAppList>(this) is not null)
        {
            row.ClickBeside();
        }

        _isPressed = false;
        e.Handled = true;
    }

    private void ToggleOpen()
    {
        if (!_isNameClicked || DataContext is not DeployRow { IsRenaming: false } row)
        {
            return; // it was the first of two clicks
        }

        bool hadKeyboard = IsKeyboardFocusWithin;
        row.ToggleOpenCommand.Execute(null);
        if (hadKeyboard)
        {
            // The name is another button in the open app than in the line, and the keyboard would be lost with the old one.
            _ = Dispatcher.InvokeAsync(() => row.IsRenaming ? false : FolderTreePanel.Find<Button>(this, IsName)?.Focus(), DispatcherPriority.Loaded);
        }
    }

    /// <summary>What a click opens under the last app would be below the edge of the card.</summary>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (DataContext is DeployRow row && row.OpenStop != _openStop)
        {
            _openStop = row.OpenStop;
            if (_openStop != DeployPlaceInLine.None && sizeInfo.HeightChanged)
            {
                BringIntoView();
            }
        }
    }

    private void Look()
    {
        SetValue(IsActiveProperty, IsLoaded && (IsMouseOver || IsKeyboardFocusWithin));
        if (DataContext is DeployRow row)
        {
            bool hasKeyboard = IsLoaded && IsKeyboardFocusWithin;
            if (hasKeyboard || _hadKeyboard)
            {
                (row.HasKeyboard, _hadKeyboard) = (hasKeyboard, hasKeyboard); // one that goes says nothing about the one that shows the app now
            }

            VisualTreeQueries.FindAncestor<DeployAppList>(this)?.Look();
        }
    }
}

/// <summary>The apps. While somebody points at one or has a menu of one open, none changes its place.</summary>
public sealed class DeployAppList : ItemsControl
{
    /// <summary>From one app to the next the mouse is shortly beside both.</summary>
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(400);

    private readonly DispatcherTimer _leaving = new(DispatcherPriority.Background) { Interval = After };
    private int _menus;

    static DeployAppList()
    {
        // The window's own shortcuts see a key first: there Ctrl+A selects every card. This comes before them.
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (Keyboard.FocusedElement is DependencyObject focused && !VisualTreeQueries.IsTextInput(Keyboard.FocusedElement) && VisualTreeQueries.FindAncestor<DeployAppList>(focused)?.Apps is { } apps
                && TakesKey(apps, e.Key, Keyboard.Modifiers))
            {
                e.Handled = true;
            }
        }));
    }

    public DeployAppList()
    {
        Focusable = false;
        MouseEnter += (_, _) => Look();
        MouseLeave += (_, _) => Look();
        IsKeyboardFocusWithinChanged += (_, _) => Look();
        Unloaded += (_, _) => Leave();
        _leaving.Tick += (_, _) =>
        {
            // Never in the middle of a click or a drag.
            if (!IsMouseOver && _menus == 0 && Mouse.LeftButton == MouseButtonState.Released)
            {
                Leave();
            }
        };
    }

    private DeployApps? Apps => DataContext as DeployApps;

    internal static bool TakesKey(DeployApps apps, Key key, ModifierKeys modifiers)
    {
        switch (key, modifiers)
        {
            case (Key.A, ModifierKeys.Control):
                apps.ChooseAll();
                return true;
            case (Key.Escape, ModifierKeys.None):
                return apps.ChooseNone();
            default:
                return false;
        }
    }

    internal void Look()
    {
        if (IsMouseOver || _menus > 0)
        {
            _leaving.Stop();
            if (Apps is { } apps)
            {
                apps.IsHeld = true;
            }
        }
        else
        {
            _leaving.Start();
        }
    }

    /// <summary>The mouse is over the menu then, and not over the app that it is about.</summary>
    internal void HoldWhile(ContextMenu menu)
    {
        _menus++;
        Look();
        menu.Closed += (_, _) =>
        {
            _menus--;
            Look();
        };
    }

    private void Leave()
    {
        _leaving.Stop();
        if (Apps is { } apps)
        {
            apps.IsHeld = false;
            apps.Arrange(); // the keyboard can have left an app
        }
    }
}

/// <summary>
/// The box with an app's name, in place of the name while it is changed. The card draws its apps again while something runs, so what is
/// typed stays until it is taken: with Enter or when the box is left. Escape keeps the old name.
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

    /// <summary>The user wants to type here; it goes back to false when that is done.</summary>
    public bool IsAsked
    {
        get => (bool)GetValue(IsAskedProperty);
        set => SetValue(IsAskedProperty, value);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key is Key.Enter or Key.Escape)
        {
            if (e.Key == Key.Escape)
            {
                Text = Value;
            }

            Commit();
            IsAsked = false;
            e.Handled = true;
            _ = Dispatcher.InvokeAsync(() => (Parent as Panel)?.Children.OfType<Button>().FirstOrDefault()?.Focus(), DispatcherPriority.Input); // otherwise the next key would be for the whole card
        }
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Commit();
        IsAsked = false;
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
                }
            }, DispatcherPriority.Input);
        }
    }
}
