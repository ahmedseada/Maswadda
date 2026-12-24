using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Voice;

/// <summary>Text the user selected in a card's editor.</summary>
public sealed record CardTextSelection(CanvasItemViewModel Card, string Text);

/// <summary>
/// The text selected in a card's editor now, or just before a menu or the palette took the keyboard (the editor closes
/// then, and its selection with it).
/// </summary>
public static class CardEditorSelection
{
    private static bool _registered;
    private static readonly TimeSpan RememberFor = TimeSpan.FromSeconds(30); // time to pick a menu entry, not to come back later
    private static CardTextSelection? _left;
    private static long _leftAt;

    /// <summary>Remembers the selection of an editor that loses the keyboard. Registered once at startup.</summary>
    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, _) =>
        {
            if (SelectionOf(sender) is { } selection)
            {
                _left = selection;
                _leftAt = Environment.TickCount64;
            }
        }));
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, _) =>
        {
            if (sender is TextBox box && ElementChrome.GetOwner(box) is not null)
            {
                _left = null;
            }
        }));
    }

    /// <summary>The selection, or null. A remembered one is given once, and only while its card is still <paramref name="selected"/>.</summary>
    public static CardTextSelection? Take(CanvasItemViewModel? selected)
    {
        CardTextSelection? left = Environment.TickCount64 - _leftAt <= RememberFor.TotalMilliseconds ? _left : null;
        _left = null;
        return SelectionOf(Keyboard.FocusedElement) ?? (left is not null && ReferenceEquals(left.Card, selected) ? left : null);
    }

    private static CardTextSelection? SelectionOf(object? element) =>
        element is TextBox { SelectionLength: > 0 } box && ElementChrome.GetOwner(box) is { } card && !string.IsNullOrWhiteSpace(box.SelectedText)
            ? new CardTextSelection(card, box.SelectedText)
            : null;
}
