using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>
/// Reusable attached behaviours for element body templates, so bodies need no code-behind:
/// <list type="bullet">
/// <item><c>CommitOnLostFocus</c>: saves the owning element (rows, text) when the editor loses focus.</item>
/// <item><c>FocusWhenVisible</c>: focuses an editor (caret at the end) when it becomes visible.</item>
/// <item><c>FimShortcut</c>: Ctrl+Space runs fill-in-the-middle at the caret.</item>
/// <item><c>LostFocusCommand</c>: runs a command when the control loses focus.</item>
/// <item><c>GotFocusCommand</c>: runs a command when the control gets the keyboard.</item>
/// <item><c>ReactPickerOnClick</c>: a button that opens the owner's reaction picker (the "React" action's choices).</item>
/// </list>
/// </summary>
public static partial class ElementBehaviors
{
    public static readonly DependencyProperty CommitOnLostFocusProperty = DependencyProperty.RegisterAttached(
        "CommitOnLostFocus", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnCommitOnLostFocusChanged));

    public static readonly DependencyProperty FocusWhenVisibleProperty = DependencyProperty.RegisterAttached(
        "FocusWhenVisible", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnFocusWhenVisibleChanged));

    public static readonly DependencyProperty FimShortcutProperty = DependencyProperty.RegisterAttached(
        "FimShortcut", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnFimShortcutChanged));

    public static readonly DependencyProperty LostFocusCommandProperty = DependencyProperty.RegisterAttached(
        "LostFocusCommand", typeof(ICommand), typeof(ElementBehaviors), new PropertyMetadata(null, OnLostFocusCommandChanged));

    /// <summary>Runs a command with the data context when the control gets the keyboard; when a click gives it, once the button is up.</summary>
    public static readonly DependencyProperty GotFocusCommandProperty = DependencyProperty.RegisterAttached(
        "GotFocusCommand", typeof(ICommand), typeof(ElementBehaviors), new PropertyMetadata(null, OnGotFocusCommandChanged));

    public static readonly DependencyProperty ReactPickerOnClickProperty = DependencyProperty.RegisterAttached(
        "ReactPickerOnClick", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnReactPickerOnClickChanged));

    /// <summary>
    /// Focuses an always-visible editor (code) when its owner starts editing (the Edit action, D24), caret at the end.
    /// </summary>
    public static readonly DependencyProperty FocusWhenEditingProperty = DependencyProperty.RegisterAttached(
        "FocusWhenEditing", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnFocusWhenEditingChanged));

    private static readonly DependencyProperty EditingSubscriptionProperty = DependencyProperty.RegisterAttached(
        "EditingSubscription", typeof(System.ComponentModel.PropertyChangedEventHandler), typeof(ElementBehaviors), new PropertyMetadata(null));

    public static bool GetFocusWhenEditing(DependencyObject d) => (bool)d.GetValue(FocusWhenEditingProperty);

    public static void SetFocusWhenEditing(DependencyObject d, bool value) => d.SetValue(FocusWhenEditingProperty, value);

    private static void OnFocusWhenEditingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnEditingTargetLoaded;
        element.Unloaded -= OnEditingTargetUnloaded;
        if (e.NewValue is true)
        {
            element.Loaded += OnEditingTargetLoaded;
            element.Unloaded += OnEditingTargetUnloaded;
            if (element.IsLoaded)
            {
                OnEditingTargetLoaded(element, new RoutedEventArgs());
            }
        }
    }

    private static void OnEditingTargetLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || ElementChrome.GetOwner(element) is not { } owner ||
            element.GetValue(EditingSubscriptionProperty) is not null)
        {
            return;
        }

        System.ComponentModel.PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(CanvasItemViewModel.IsEditing) && owner.IsEditing && !element.IsKeyboardFocusWithin && !IsWrittenIn(owner))
            {
                element.Dispatcher.BeginInvoke(() =>
                {
                    element.Focus();
                    if (element is TextBox box)
                    {
                        box.CaretIndex = box.Text?.Length ?? 0;
                    }
                });
            }
        };
        owner.PropertyChanged += handler;
        element.SetValue(EditingSubscriptionProperty, handler);
        element.Tag ??= owner;
    }

    /// <summary>Another editor of the card has the keyboard. Two that take it from each other would never stop.</summary>
    private static bool IsWrittenIn(CanvasItemViewModel owner) =>
        Keyboard.FocusedElement is TextBox box && GetFocusWhenEditing(box) && ReferenceEquals(ElementChrome.GetOwner(box), owner);

    private static void OnEditingTargetUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.GetValue(EditingSubscriptionProperty) is System.ComponentModel.PropertyChangedEventHandler handler &&
            element.Tag is CanvasItemViewModel owner)
        {
            owner.PropertyChanged -= handler;
            element.ClearValue(EditingSubscriptionProperty);
            element.Tag = null;
        }
    }

    /// <summary>Enter (without Shift) saves the owning element, like leaving the editor; for single-line editors (URL, path).</summary>
    public static readonly DependencyProperty CommitOnEnterProperty = DependencyProperty.RegisterAttached(
        "CommitOnEnter", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnCommitOnEnterChanged));

    public static bool GetCommitOnEnter(DependencyObject d) => (bool)d.GetValue(CommitOnEnterProperty);

    public static void SetCommitOnEnter(DependencyObject d, bool value) => d.SetValue(CommitOnEnterProperty, value);

    private static void OnCommitOnEnterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.KeyDown -= OnCommitEnterKeyDown;
        if (e.NewValue is true)
        {
            element.KeyDown += OnCommitEnterKeyDown;
        }
    }

    private static async void OnCommitEnterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ||
            sender is not DependencyObject d || ElementChrome.GetOwner(d) is not { } owner)
        {
            return;
        }

        e.Handled = true;
        try
        {
            await owner.CommitEditsAsync();
        }
        catch (Exception)
        {
            // The host reports persistence faults through the notification center.
        }
    }

    public static bool GetReactPickerOnClick(DependencyObject d) => (bool)d.GetValue(ReactPickerOnClickProperty);

    public static void SetReactPickerOnClick(DependencyObject d, bool value) => d.SetValue(ReactPickerOnClickProperty, value);

    public static bool GetCommitOnLostFocus(DependencyObject d) => (bool)d.GetValue(CommitOnLostFocusProperty);

    public static void SetCommitOnLostFocus(DependencyObject d, bool value) => d.SetValue(CommitOnLostFocusProperty, value);

    public static bool GetFocusWhenVisible(DependencyObject d) => (bool)d.GetValue(FocusWhenVisibleProperty);

    public static void SetFocusWhenVisible(DependencyObject d, bool value) => d.SetValue(FocusWhenVisibleProperty, value);

    public static bool GetFimShortcut(DependencyObject d) => (bool)d.GetValue(FimShortcutProperty);

    public static void SetFimShortcut(DependencyObject d, bool value) => d.SetValue(FimShortcutProperty, value);

    public static ICommand? GetLostFocusCommand(DependencyObject d) => (ICommand?)d.GetValue(LostFocusCommandProperty);

    public static void SetLostFocusCommand(DependencyObject d, ICommand? value) => d.SetValue(LostFocusCommandProperty, value);

    private static void OnCommitOnLostFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.LostFocus -= OnCommitLostFocus;
        if (e.NewValue is true)
        {
            element.LostFocus += OnCommitLostFocus;
        }
    }

    private static async void OnCommitLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject d && ElementChrome.GetOwner(d) is { } owner)
        {
            try
            {
                await owner.CommitEditsAsync();
            }
            catch (Exception)
            {
                // The host reports persistence faults through the notification center.
            }
        }
    }

    private static void OnFocusWhenVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.IsVisibleChanged -= OnFocusTargetVisibleChanged;
        if (e.NewValue is true)
        {
            element.IsVisibleChanged += OnFocusTargetVisibleChanged;
        }
    }

    private static void OnFocusTargetVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || sender is not UIElement element)
        {
            return;
        }

        element.Dispatcher.BeginInvoke(() =>
        {
            element.Focus();
            if (element is TextBox tb)
            {
                tb.CaretIndex = tb.Text?.Length ?? 0;
            }
        });
    }

    private static void OnFimShortcutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.PreviewKeyDown -= OnFimPreviewKeyDown;
        if (e.NewValue is true)
        {
            box.PreviewKeyDown += OnFimPreviewKeyDown;
        }
    }

    private static async void OnFimPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || (Keyboard.Modifiers & ModifierKeys.Control) == 0 ||
            sender is not TextBox tb || ElementChrome.GetOwner(tb) is not { Host: { } host } owner)
        {
            return;
        }

        e.Handled = true;
        string text = tb.Text ?? string.Empty;
        int caret = Math.Clamp(tb.CaretIndex, 0, text.Length);
        try
        {
            await host.CompleteFimAsync(owner, text[..caret], text[caret..]);
        }
        catch (Exception)
        {
            // The host reports AI faults through the notification center.
        }
    }

    private static void OnReactPickerOnClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ButtonBase button)
        {
            return;
        }

        button.Click -= OnReactPickerClick;
        if (e.NewValue is true)
        {
            button.Click += OnReactPickerClick;
        }
    }

    private static void OnReactPickerClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button || ElementChrome.GetOwner(button) is not { } owner)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        Actions.ActionMenuBuilder.Populate(menu, owner.BuildReactAction().Children);
        menu.IsOpen = true;
        e.Handled = true;
    }

    public static ICommand? GetGotFocusCommand(DependencyObject d) => (ICommand?)d.GetValue(GotFocusCommandProperty);

    public static void SetGotFocusCommand(DependencyObject d, ICommand? value) => d.SetValue(GotFocusCommandProperty, value);

    private static void OnGotFocusCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.GotKeyboardFocus -= OnCommandGotFocus;
        if (e.NewValue is ICommand)
        {
            element.GotKeyboardFocus += OnCommandGotFocus;
        }
    }

    private static void OnCommandGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            Run();
            return;
        }

        // A list that moves under a pressed button would select text.
        element.LostMouseCapture += OnReleased;

        void OnReleased(object released, MouseEventArgs args)
        {
            element.LostMouseCapture -= OnReleased;
            if (element.IsKeyboardFocusWithin)
            {
                Run();
            }
        }

        void Run() => GetGotFocusCommand(element)?.Execute(element.DataContext);
    }

    private static void OnLostFocusCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.LostFocus -= OnCommandLostFocus;
        if (e.NewValue is ICommand)
        {
            element.LostFocus += OnCommandLostFocus;
        }
    }

    private static void OnCommandLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject d && GetLostFocusCommand(d) is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}

/// <summary>
/// Picks the element's header-extras template: a DataTemplate resource keyed <c>"{ViewModelTypeName}.HeaderExtras"</c>
/// in the element's ResourceDictionary (base view-model types are tried too). Elements without one show nothing.
/// </summary>
public sealed class HeaderExtrasTemplateSelector : DataTemplateSelector
{
    public static HeaderExtrasTemplateSelector Instance { get; } = new();

    public static string KeyFor(Type viewModelType) => $"{viewModelType.Name}.HeaderExtras";

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is not CanvasItemViewModel || container is not FrameworkElement scope)
        {
            return null;
        }

        for (Type? type = item.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            if (scope.TryFindResource(KeyFor(type)) is DataTemplate template)
            {
                return template;
            }
        }

        return EmptyTemplate;
    }

    private static readonly DataTemplate EmptyTemplate = Sealed(new DataTemplate());

    /// <summary>A sealed template belongs to no thread.</summary>
    private static DataTemplate Sealed(DataTemplate template)
    {
        template.Seal();
        return template;
    }
}
