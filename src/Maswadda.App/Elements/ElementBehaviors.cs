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
/// <item><c>ReactPickerOnClick</c>: a button that opens the owner's reaction picker (the "React" action's choices).</item>
/// </list>
/// </summary>
public static class ElementBehaviors
{
    public static readonly DependencyProperty CommitOnLostFocusProperty = DependencyProperty.RegisterAttached(
        "CommitOnLostFocus", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnCommitOnLostFocusChanged));

    public static readonly DependencyProperty FocusWhenVisibleProperty = DependencyProperty.RegisterAttached(
        "FocusWhenVisible", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnFocusWhenVisibleChanged));

    public static readonly DependencyProperty FimShortcutProperty = DependencyProperty.RegisterAttached(
        "FimShortcut", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnFimShortcutChanged));

    public static readonly DependencyProperty LostFocusCommandProperty = DependencyProperty.RegisterAttached(
        "LostFocusCommand", typeof(ICommand), typeof(ElementBehaviors), new PropertyMetadata(null, OnLostFocusCommandChanged));

    public static readonly DependencyProperty ReactPickerOnClickProperty = DependencyProperty.RegisterAttached(
        "ReactPickerOnClick", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnReactPickerOnClickChanged));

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

    private static readonly DataTemplate EmptyTemplate = new();
}
