using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Conversion;

/// <summary>
/// Gives note and code editors (text boxes bound to a card's <c>TextContent</c>) a context menu with the usual editing
/// commands plus "Selected text to new card ▸" (<see cref="ConversionActions.ForSelection"/>), rendered with the shared
/// <see cref="ActionMenuBuilder"/>. Registered once at startup.
/// </summary>
public static class SelectionToCardMenu
{
    private const string MenuTag = "maswadda-selection-menu";
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnEditorGotFocus));
    }

    private static void OnEditorGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox editor || editor.ContextMenu is { Tag: MenuTag } ||
            editor.DataContext is not CanvasItemViewModel item ||
            item.ItemType is not (CanvasItemType.Text or CanvasItemType.Code) ||
            (BindingOperations.GetBinding(editor, TextBox.TextProperty) ?? BindingOperations.GetBinding(editor, Elements.LongText.TextProperty))?.Path?.Path != nameof(CanvasItemViewModel.TextContent))
        {
            return;
        }

        var menu = new ContextMenu { Tag = MenuTag };
        menu.Opened += (_, _) => Rebuild(menu, editor);
        editor.ContextMenu = menu;
    }

    private static void Rebuild(ContextMenu menu, TextBox editor)
    {
        menu.Items.Clear();
        foreach (RoutedUICommand command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.SelectAll })
        {
            menu.Items.Add(new MenuItem { Command = command, CommandTarget = editor });
        }

        if (editor.DataContext is CanvasItemViewModel item && FindBoard(editor) is BoardViewModel { IsGuestPad: false } board)
        {
            IReadOnlyList<ActionDescriptor> actions = ConversionActions.ForSelection(board, item, editor);
            if (actions.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (object entry in ActionMenuBuilder.BuildItems(actions, editor))
                {
                    menu.Items.Add(entry);
                }
            }
        }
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
