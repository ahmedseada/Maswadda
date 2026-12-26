using System.Windows.Input;

namespace Maswadda.App.Terminal;

/// <summary>What the running program, or the pseudo console, asked for about keys.</summary>
[Flags]
public enum TerminalKeyModes
{
    None = 0,

    /// <summary>Arrows, Home and End start with ESC O (DEC mode 1).</summary>
    ApplicationCursor = 1,

    /// <summary>The Windows pseudo console takes key events of its own form (mode 9001): used where xterm has no sequence.</summary>
    ConsoleRecords = 2,

    /// <summary>xterm's modifyOtherKeys: Enter tells which modifiers were held.</summary>
    ModifyOtherKeys = 4,

    /// <summary>The first level of the kitty keyboard protocol: keys that look the same in xterm are told apart.</summary>
    Disambiguate = 8
}

/// <summary>Maps WPF key presses to the xterm byte sequences a shell expects (arrows, function keys, Ctrl/Alt combos).</summary>
public static class TerminalKeyEncoder
{
    private const string Esc = "\u001b";

    /// <summary>
    /// The sequence for a key press, or null when the key produces ordinary text (delivered by TextInput) or
    /// is not handled by the terminal.
    /// </summary>
    public static string? Encode(Key key, ModifierKeys modifiers, TerminalKeyModes modes = TerminalKeyModes.None)
    {
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        int modifierCode = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        bool applicationCursorKeys = (modes & TerminalKeyModes.ApplicationCursor) != 0;
        if (alt && key is Key.F4 or Key.Space)
        {
            return null; // Windows' own: close the window, and the window's menu
        }

        if (EncodeByMode(key, modes, modifierCode, ctrl, shift, alt) is { } special)
        {
            return special;
        }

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
                Key.OemMinus or Key.Oem2 => "\u001f",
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

    /// <summary>The keys that a newer way of writing them changes; null leaves the key to xterm's sequences.</summary>
    private static string? EncodeByMode(Key key, TerminalKeyModes modes, int modifierCode, bool ctrl, bool shift, bool alt)
    {
        if ((modes & TerminalKeyModes.Disambiguate) != 0)
        {
            if (key == Key.Escape)
            {
                return modifierCode == 1 ? Esc + "[27u" : $"{Esc}[27;{modifierCode}u";
            }

            int code = key switch
            {
                Key.Enter when modifierCode != 1 => 13,
                Key.Tab when modifierCode != 1 => 9,
                Key.Back when modifierCode != 1 => 127,
                _ when ctrl == alt => 0, // plain text, or AltGr
                >= Key.A and <= Key.Z => 'a' + (key - Key.A),
                >= Key.D0 and <= Key.D9 => '0' + (key - Key.D0),
                Key.Space => ' ',
                Key.OemMinus => '-',
                Key.Oem2 => '/',
                Key.OemOpenBrackets => '[',
                Key.Oem5 => '\\',
                Key.OemCloseBrackets => ']',
                _ => 0
            };
            return code == 0 ? null : $"{Esc}[{code};{modifierCode}u";
        }

        if (key == Key.Enter && modifierCode != 1 && (modes & TerminalKeyModes.ModifyOtherKeys) != 0)
        {
            return $"{Esc}[27;{modifierCode};13~";
        }

        if ((modes & TerminalKeyModes.ConsoleRecords) == 0 || alt)
        {
            return null;
        }

        // A lone ESC and the start of the next sequence would be read as one key, and Shift+Enter has no sequence at all.
        return key switch
        {
            Key.Escape => Record(27, 1, 27),
            Key.Enter when ctrl || shift => Record(13, 28, ctrl ? 10 : 13),
            Key.Space when ctrl => Record(32, 57, 32),
            _ => null
        };

        // Virtual key; scan code; character; pressed; modifiers; times. Then the same for the release.
        string Record(int virtualKey, int scanCode, int character)
        {
            int state = (shift ? 0x10 : 0) + (ctrl ? 0x08 : 0);
            return $"{Esc}[{virtualKey};{scanCode};{character};1;{state};1_{Esc}[{virtualKey};{scanCode};{character};0;{state};1_";
        }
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
