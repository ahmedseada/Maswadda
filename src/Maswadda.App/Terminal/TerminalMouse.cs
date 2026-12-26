using System.Windows.Input;

namespace Maswadda.App.Terminal;

/// <summary>What a program asked to hear about the mouse. Each value includes the ones before it.</summary>
public enum TerminalMouseTracking
{
    None,

    /// <summary>Presses, releases and the wheel (mode 1000).</summary>
    Buttons,

    /// <summary>Also moves with a button held (mode 1002).</summary>
    Drag,

    /// <summary>All moves (mode 1003).</summary>
    Motion
}

/// <summary>How mouse reports are written: the first xterm form or one of its three successors.</summary>
public enum TerminalMouseEncoding
{
    Default,
    Utf8,
    Sgr,
    Urxvt
}

/// <summary>Writes mouse events the way xterm sends them to a program.</summary>
public static class TerminalMouseEncoder
{
    public const int NoButton = 3;
    public const int WheelUp = 64;
    public const int WheelDown = 65;

    /// <summary>
    /// The report for an event on a cell (from 0), or null when the encoding cannot express that cell.
    /// <paramref name="button"/> is 0 left, 1 middle, 2 right, or one of the constants here.
    /// </summary>
    public static string? Encode(TerminalMouseEncoding encoding, int button, bool released, bool moved, int column, int row, ModifierKeys modifiers)
    {
        int code = (released && encoding != TerminalMouseEncoding.Sgr ? NoButton : button)
            + ((modifiers & ModifierKeys.Shift) != 0 ? 4 : 0)
            + ((modifiers & ModifierKeys.Alt) != 0 ? 8 : 0)
            + ((modifiers & ModifierKeys.Control) != 0 ? 16 : 0)
            + (moved ? 32 : 0);
        switch (encoding)
        {
            case TerminalMouseEncoding.Sgr:
                return $"\u001b[<{code};{column + 1};{row + 1}{(released ? 'm' : 'M')}";
            case TerminalMouseEncoding.Urxvt:
                return $"\u001b[{code + 32};{column + 1};{row + 1}M";
            default:
                // One character per number. Input is UTF-8, so past 127 only programs that asked for it can read them.
                int last = encoding == TerminalMouseEncoding.Utf8 ? 2015 : 127;
                return Math.Max(column, row) + 33 > last ? null : $"\u001b[M{(char)(code + 32)}{(char)(column + 33)}{(char)(row + 33)}";
        }
    }
}

/// <summary>Adds up wheel turns: a notch is 120, and smooth wheels and touchpads send less at a time.</summary>
public sealed class TerminalWheel
{
    private int _rest;

    /// <summary>The whole steps reached with this turn (positive is up) when one notch is <paramref name="stepsPerNotch"/> steps.</summary>
    public int Add(int delta, int stepsPerNotch)
    {
        if (Math.Sign(delta) != Math.Sign(_rest))
        {
            _rest = 0;
        }

        _rest += delta * stepsPerNotch;
        int steps = _rest / Mouse.MouseWheelDeltaForOneLine;
        _rest -= steps * Mouse.MouseWheelDeltaForOneLine;
        return steps;
    }
}
