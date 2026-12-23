using System.Windows.Input;

namespace Maswadda.App.Terminal;

/// <summary>Maps WPF key presses to the xterm byte sequences a shell expects (arrows, function keys, Ctrl/Alt combos).</summary>
public static class TerminalKeyEncoder
{
    private const string Esc = "\u001b";

    /// <summary>
    /// The sequence for a key press, or null when the key produces ordinary text (delivered by TextInput) or
    /// is not handled by the terminal.
    /// </summary>
    public static string? Encode(Key key, ModifierKeys modifiers, bool applicationCursorKeys = false)
    {
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        int modifierCode = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);

        switch (key)
        {
            case Key.Enter:
                return alt ? Esc + "\r" : "\r";
            case Key.Back:
                return ctrl ? "\b" : alt ? Esc + "\u007f" : "\u007f";
            case Key.Tab:
                return shift ? Esc + "[Z" : ctrl ? null : "\t";
            case Key.Escape:
                return Esc;
            case Key.Up:
                return Cursor('A', modifierCode, applicationCursorKeys);
            case Key.Down:
                return Cursor('B', modifierCode, applicationCursorKeys);
            case Key.Right:
                return Cursor('C', modifierCode, applicationCursorKeys);
            case Key.Left:
                return Cursor('D', modifierCode, applicationCursorKeys);
            case Key.Home:
                return Cursor('H', modifierCode, applicationCursorKeys);
            case Key.End:
                return Cursor('F', modifierCode, applicationCursorKeys);
            case Key.Insert:
                return Tilde(2, modifierCode);
            case Key.Delete:
                return Tilde(3, modifierCode);
            case Key.PageUp:
                return Tilde(5, modifierCode);
            case Key.PageDown:
                return Tilde(6, modifierCode);
            case >= Key.F1 and <= Key.F4:
                char final = (char)('P' + (key - Key.F1));
                return modifierCode == 1 ? Esc + "O" + final : $"{Esc}[1;{modifierCode}{final}";
            case >= Key.F5 and <= Key.F12:
                int[] codes = [15, 17, 18, 19, 20, 21, 23, 24];
                return Tilde(codes[key - Key.F5], modifierCode);
        }

        if (ctrl && !alt)
        {
            if (key is >= Key.A and <= Key.Z)
            {
                return ((char)(key - Key.A + 1)).ToString();
            }

            return key switch
            {
                Key.Space or Key.D2 => "\0",
                Key.OemOpenBrackets => Esc,
                Key.Oem5 => "\u001c",
                Key.OemCloseBrackets => "\u001d",
                Key.D6 => "\u001e",
                Key.OemMinus => "\u001f",
                _ => null
            };
        }

        if (alt && !ctrl && key is >= Key.A and <= Key.Z)
        {
            char letter = (char)((shift ? 'A' : 'a') + (key - Key.A));
            return Esc + letter;
        }

        return null;
    }

    private static string Cursor(char final, int modifierCode, bool applicationCursorKeys)
    {
        if (modifierCode != 1)
        {
            return $"{Esc}[1;{modifierCode}{final}";
        }

        return (applicationCursorKeys ? Esc + "O" : Esc + "[") + final;
    }

    private static string Tilde(int code, int modifierCode) =>
        modifierCode == 1 ? $"{Esc}[{code}~" : $"{Esc}[{code};{modifierCode}~";
}
