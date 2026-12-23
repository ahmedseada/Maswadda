using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Conversion;

/// <summary>
/// Attach to a card's context menu (<c>conv:ConvertMenuBehavior.IsEnabled="True"</c>) to add "Convert to ▸",
/// "Split into cards ▸" / "Combine N cards into ▸" and "Undo conversion" each time it opens. Also gives note and code
/// editors a context menu with "Selected text to new card ▸".
/// </summary>
// WAVE2-MERGE: B1 — the card popover should offer the same entries via F's action descriptors; M1 — voice phrases go
// through ConversionCommands.TryParse → BoardViewModel.RunConversionCommandAsync.
public static class ConvertMenuBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(ConvertMenuBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    private static bool _editorHookRegistered;

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        RegisterEditorHook();
        if (d is not ContextMenu menu)
        {
            return;
        }

        menu.Opened -= OnCardMenuOpened;
        if (e.NewValue is true)
        {
            menu.Opened += OnCardMenuOpened;
        }
    }

    private static void OnCardMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        RemoveInjected(menu);
        if (menu.DataContext is not CanvasItemViewModel item || FindBoard(menu.PlacementTarget) is not BoardViewModel board)
        {
            return;
        }

        IReadOnlyList<Control> entries = ConvertMenuBuilder.BuildCardEntries(board, item);
        int insertAt = LastSeparatorIndex(menu);
        foreach (Control entry in entries)
        {
            menu.Items.Insert(insertAt++, entry);
        }
    }

    /// <summary>
    /// Card editors (note and code text boxes bound to <c>TextContent</c>) get a context menu with the usual editing
    /// commands plus "Selected text to new card ▸".
    /// </summary>
    // WAVE2-MERGE: C/F — if the card body editors move into element templates with their own context menu, add
    // ConvertMenuBuilder.BuildSelectionEntries there and drop this class handler.
    private static void RegisterEditorHook()
    {
        if (_editorHookRegistered)
        {
            return;
        }

        _editorHookRegistered = true;
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnEditorGotFocus));
    }

    private static void OnEditorGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox editor || editor.ContextMenu is { Tag: ConvertMenuBuilder.InjectedTag } ||
            editor.DataContext is not CanvasItemViewModel item ||
            item.ItemType is not (CanvasItemType.Text or CanvasItemType.Code) ||
            BindingOperations.GetBinding(editor, TextBox.TextProperty)?.Path?.Path != nameof(CanvasItemViewModel.TextContent))
        {
            return;
        }

        var menu = new ContextMenu { Tag = ConvertMenuBuilder.InjectedTag };
        menu.Opened += (_, _) => RebuildEditorMenu(menu, editor);
        editor.ContextMenu = menu;
    }

    private static void RebuildEditorMenu(ContextMenu menu, TextBox editor)
    {
        menu.Items.Clear();
        foreach (RoutedUICommand command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.SelectAll })
        {
            menu.Items.Add(new MenuItem { Command = command, CommandTarget = editor });
        }

        if (editor.DataContext is CanvasItemViewModel item && FindBoard(editor) is BoardViewModel board)
        {
            foreach (Control entry in ConvertMenuBuilder.BuildSelectionEntries(board, item, editor))
            {
                menu.Items.Add(entry);
            }
        }
    }

    private static void RemoveInjected(ContextMenu menu)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is FrameworkElement { Tag: ConvertMenuBuilder.InjectedTag })
            {
                menu.Items.RemoveAt(i);
            }
        }
    }

    /// <summary>Before the last separator (the one above "Delete Card"), or at the end.</summary>
    private static int LastSeparatorIndex(ContextMenu menu)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is Separator)
            {
                return i;
            }
        }

        return menu.Items.Count;
    }

    private static BoardViewModel? FindBoard(DependencyObject? start)
    {
        DependencyObject? current = start;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: BoardViewModel board })
            {
                return board;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
