using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maswadda.App.Behaviors;

/// <summary>
/// The one inline-rename behaviour used by pads, folders and card titles (and anything else that renames in place).
/// <para>On the editor <see cref="TextBox"/>: bind <c>IsEditing</c> to the view model's renaming flag and set
/// <c>CommitCommand</c> / <c>CancelCommand</c>. When editing starts the box takes focus and selects all; Enter commits,
/// Escape cancels, and losing focus commits.</para>
/// <para>On the element that shows the name: set <c>BeginCommand</c> to start renaming on double-click.</para>
/// Commands receive <c>CommandParameter</c>, or the element's DataContext when it is not set.
/// The window calls <see cref="TryCompleteFocused"/> for Escape, because its own PreviewKeyDown runs before the box sees the key.
/// </summary>
public static class InlineRename
{
    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.RegisterAttached(
        "IsEditing", typeof(bool), typeof(InlineRename), new FrameworkPropertyMetadata(false, OnIsEditingChanged));

    public static readonly DependencyProperty CommitCommandProperty = DependencyProperty.RegisterAttached(
        "CommitCommand", typeof(ICommand), typeof(InlineRename), new PropertyMetadata(null, OnEditorPropertyChanged));

    public static readonly DependencyProperty CancelCommandProperty = DependencyProperty.RegisterAttached(
        "CancelCommand", typeof(ICommand), typeof(InlineRename), new PropertyMetadata(null, OnEditorPropertyChanged));

    public static readonly DependencyProperty BeginCommandProperty = DependencyProperty.RegisterAttached(
        "BeginCommand", typeof(ICommand), typeof(InlineRename), new PropertyMetadata(null, OnBeginCommandChanged));

    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.RegisterAttached(
        "CommandParameter", typeof(object), typeof(InlineRename), new PropertyMetadata(null));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked", typeof(bool), typeof(InlineRename), new PropertyMetadata(false));

    private static readonly DependencyProperty IsCompletingProperty = DependencyProperty.RegisterAttached(
        "IsCompleting", typeof(bool), typeof(InlineRename), new PropertyMetadata(false));

    public static bool GetIsEditing(DependencyObject d) => (bool)d.GetValue(IsEditingProperty);
    public static void SetIsEditing(DependencyObject d, bool value) => d.SetValue(IsEditingProperty, value);
    public static ICommand? GetCommitCommand(DependencyObject d) => (ICommand?)d.GetValue(CommitCommandProperty);
    public static void SetCommitCommand(DependencyObject d, ICommand? value) => d.SetValue(CommitCommandProperty, value);
    public static ICommand? GetCancelCommand(DependencyObject d) => (ICommand?)d.GetValue(CancelCommandProperty);
    public static void SetCancelCommand(DependencyObject d, ICommand? value) => d.SetValue(CancelCommandProperty, value);
    public static ICommand? GetBeginCommand(DependencyObject d) => (ICommand?)d.GetValue(BeginCommandProperty);
    public static void SetBeginCommand(DependencyObject d, ICommand? value) => d.SetValue(BeginCommandProperty, value);
    public static object? GetCommandParameter(DependencyObject d) => d.GetValue(CommandParameterProperty);
    public static void SetCommandParameter(DependencyObject d, object? value) => d.SetValue(CommandParameterProperty, value);

    /// <summary>
    /// Commits or cancels the rename whose editor has keyboard focus. Returns false when no inline rename is focused,
    /// so the caller can fall back to its normal key handling.
    /// </summary>
    public static bool TryCompleteFocused(bool commit) =>
        Keyboard.FocusedElement is TextBox tb && GetIsEditing(tb) && Complete(tb, commit, moveFocus: true);

    private static void OnEditorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBox tb)
        {
            EnsureHooked(tb);
        }
    }

    private static void OnIsEditingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb)
        {
            return;
        }

        EnsureHooked(tb);
        if (e.NewValue is true)
        {
            // Input priority runs after layout, so the box is already visible when it takes focus.
            tb.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (GetIsEditing(tb) && tb.IsVisible)
                {
                    tb.Focus();
                    Keyboard.Focus(tb);
                    tb.SelectAll();
                }
            });
        }
    }

    private static void EnsureHooked(TextBox tb)
    {
        if ((bool)tb.GetValue(IsHookedProperty))
        {
            return;
        }

        tb.SetValue(IsHookedProperty, true);
        tb.PreviewKeyDown += OnEditorPreviewKeyDown;
        tb.LostKeyboardFocus += OnEditorLostKeyboardFocus;
    }

    private static void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || !GetIsEditing(tb))
        {
            return;
        }

        if (e.Key is Key.Enter or Key.Return)
        {
            e.Handled = Complete(tb, commit: true, moveFocus: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = Complete(tb, commit: false, moveFocus: true);
        }
    }

    private static void OnEditorLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox tb || !GetIsEditing(tb) || (bool)tb.GetValue(IsCompletingProperty))
        {
            return;
        }

        // The box's own right-click menu (Cut / Copy / Paste) takes focus without ending the rename, and so does "New variable…".
        if (Variables.VariableOffer.IsMakingFor(tb) || (e.NewFocus is DependencyObject next && VisualTreeQueries.FindAncestor<ContextMenu>(next) is not null))
        {
            return;
        }

        Complete(tb, commit: true, moveFocus: false);
    }

    private static bool Complete(TextBox tb, bool commit, bool moveFocus)
    {
        if ((bool)tb.GetValue(IsCompletingProperty))
        {
            return true;
        }

        tb.SetValue(IsCompletingProperty, true);
        try
        {
            if (commit)
            {
                tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            }

            ICommand? command = commit ? GetCommitCommand(tb) : GetCancelCommand(tb);
            object? parameter = GetCommandParameter(tb) ?? tb.DataContext;
            if (command?.CanExecute(parameter) == true)
            {
                command.Execute(parameter);
            }

            if (moveFocus)
            {
                FocusNearestFocusableAncestor(tb);
            }

            return true;
        }
        finally
        {
            tb.SetValue(IsCompletingProperty, false);
        }
    }

    private static void OnBeginCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.MouseLeftButtonDown -= OnBeginMouseLeftButtonDown;
        if (e.NewValue is ICommand)
        {
            element.MouseLeftButtonDown += OnBeginMouseLeftButtonDown;
        }
    }

    private static void OnBeginMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement fe || GetBeginCommand(fe) is not { } command)
        {
            return;
        }

        object? parameter = GetCommandParameter(fe) ?? fe.DataContext;
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
            e.Handled = true;
        }
    }

    /// <summary>Keeps keyboard focus in the same place (pad row, folder header, canvas) after Enter or Escape.</summary>
    private static void FocusNearestFocusableAncestor(DependencyObject from)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(from); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is UIElement { Focusable: true, IsVisible: true, IsEnabled: true } target && d is not ScrollViewer)
            {
                target.Focus();
                return;
            }
        }
    }
}
