using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.UI.ViewManagement.Core;

namespace Maswadda.App.Emoji;

/// <summary>
/// Opens Windows' own emoji list at the caret of a text box: by its API, or else by the keys Win + . (the same list as
/// Win + ;, but that key is elsewhere on an Arabic keyboard). When neither works nothing happens.
/// </summary>
public static class EmojiPanel
{
    /// <summary>The two ways to open the list; tests put others here, so the real one never opens.</summary>
    public static Func<bool> ByApi { get; set; } = ShowPanel;

    public static Action<TextBox> ByKeys { get; set; } = PressKeys;

    public static void OpenFor(TextBox box)
    {
        if (!box.IsKeyboardFocused && !box.Focus())
        {
            return;
        }

        try
        {
            if (!ByApi())
            {
                ByKeys(box);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The emoji list did not open: {ex}");
        }
    }

    private static bool ShowPanel()
    {
        try
        {
            return CoreInputView.GetForCurrentView().TryShow(CoreInputViewKind.Emoji);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Windows' input view is not available: {ex.Message}");
            return false;
        }
    }

    /// <summary>Only while the box's own window has the keyboard, so the keys cannot reach another program.</summary>
    private static void PressKeys(TextBox box)
    {
        if (!box.IsKeyboardFocused || PresentationSource.FromVisual(box) is not HwndSource source || GetForegroundWindow() != source.Handle)
        {
            return;
        }

        const ushort windows = 0x5B, point = 0xBE;
        Input[] keys = [Key(windows), Key(point), Key(point, up: true), Key(windows, up: true)];
        SendInput(keys.Length, keys, Marshal.SizeOf<Input>());
    }

    private static Input Key(ushort key, bool up = false) => new() { Type = 1, Key = key, Flags = up ? 2u : 0u };

    /// <summary>INPUT with a KEYBDINPUT in it, on 64-bit Windows.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)]
        public int Type;

        [FieldOffset(8)]
        public ushort Key;

        [FieldOffset(12)]
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint SendInput(int count, [In] Input[] inputs, int size);
}
