using System.Windows.Input;
using Maswadda.App.Terminal;
using Xunit;

namespace Maswadda.Tests.Terminal;

[Trait("Category", "Terminal")]
public sealed class TerminalKeyAndPaletteTests
{
    private const string Esc = "\u001b";

    [Theory]
    [InlineData(Key.Enter, ModifierKeys.None, "\r")]
    [InlineData(Key.Back, ModifierKeys.None, "\u007f")]
    [InlineData(Key.Tab, ModifierKeys.None, "\t")]
    [InlineData(Key.Tab, ModifierKeys.Shift, "\u001b[Z")]
    [InlineData(Key.Escape, ModifierKeys.None, "\u001b")]
    [InlineData(Key.Up, ModifierKeys.None, "\u001b[A")]
    [InlineData(Key.Left, ModifierKeys.Control, "\u001b[1;5D")]
    [InlineData(Key.Delete, ModifierKeys.None, "\u001b[3~")]
    [InlineData(Key.PageDown, ModifierKeys.Shift, "\u001b[6;2~")]
    [InlineData(Key.F1, ModifierKeys.None, "\u001bOP")]
    [InlineData(Key.F5, ModifierKeys.None, "\u001b[15~")]
    [InlineData(Key.F12, ModifierKeys.Control, "\u001b[24;5~")]
    [InlineData(Key.C, ModifierKeys.Control, "\u0003")]
    [InlineData(Key.Z, ModifierKeys.Control, "\u001a")]
    [InlineData(Key.Space, ModifierKeys.Control, "\0")]
    [InlineData(Key.B, ModifierKeys.Alt, "\u001bb")]
    [InlineData(Key.Enter, ModifierKeys.Alt, "\u001b\r")]
    [InlineData(Key.Enter, ModifierKeys.Shift, "\r")]
    [InlineData(Key.Up, ModifierKeys.Shift | ModifierKeys.Alt, "\u001b[1;4A")]
    [InlineData(Key.Home, ModifierKeys.Control, "\u001b[1;5H")]
    [InlineData(Key.End, ModifierKeys.Shift, "\u001b[1;2F")]
    [InlineData(Key.F3, ModifierKeys.Shift, "\u001b[1;2R")]
    [InlineData(Key.B, ModifierKeys.Alt | ModifierKeys.Shift, "\u001bB")]
    [InlineData(Key.J, ModifierKeys.Control, "\n")]
    [InlineData(Key.Oem2, ModifierKeys.Control, "\u001f")]
    public void Encode_MapsKeysToXtermSequences(Key key, ModifierKeys modifiers, string expected) =>
        Assert.Equal(expected, TerminalKeyEncoder.Encode(key, modifiers));

    [Fact]
    public void Encode_ApplicationCursorMode_UsesSs3Arrows()
    {
        Assert.Equal(Esc + "OA", TerminalKeyEncoder.Encode(Key.Up, ModifierKeys.None, TerminalKeyModes.ApplicationCursor));
        Assert.Equal(Esc + "OH", TerminalKeyEncoder.Encode(Key.Home, ModifierKeys.None, TerminalKeyModes.ApplicationCursor));
    }

    /// <summary>What a program or the pseudo console asked for. The last columns: Windows' key records, xterm's modified Enter, the kitty protocol.</summary>
    [Theory]
    [InlineData(Key.Escape, ModifierKeys.None, "\u001b[27;1;27;1;0;1_\u001b[27;1;27;0;0;1_", "\u001b", "\u001b[27u")]
    [InlineData(Key.Enter, ModifierKeys.None, "\r", "\r", "\r")]
    [InlineData(Key.Enter, ModifierKeys.Shift, "\u001b[13;28;13;1;16;1_\u001b[13;28;13;0;16;1_", "\u001b[27;2;13~", "\u001b[13;2u")]
    [InlineData(Key.Enter, ModifierKeys.Control, "\u001b[13;28;10;1;8;1_\u001b[13;28;10;0;8;1_", "\u001b[27;5;13~", "\u001b[13;5u")]
    [InlineData(Key.Tab, ModifierKeys.Shift, "\u001b[Z", "\u001b[Z", "\u001b[9;2u")]
    [InlineData(Key.C, ModifierKeys.Control, "\u0003", "\u0003", "\u001b[99;5u")]
    [InlineData(Key.B, ModifierKeys.Alt, "\u001bb", "\u001bb", "\u001b[98;3u")]
    [InlineData(Key.Up, ModifierKeys.None, "\u001b[A", "\u001b[A", "\u001b[A")]
    [InlineData(Key.F4, ModifierKeys.Alt, null, null, null)]
    [InlineData(Key.Q, ModifierKeys.Alt | ModifierKeys.Control, null, null, null)]
    public void Encode_WritesKeysAsTheProgramAsked(Key key, ModifierKeys modifiers, string? records, string? modified, string? kitty)
    {
        Assert.Equal(records, TerminalKeyEncoder.Encode(key, modifiers, TerminalKeyModes.ConsoleRecords));
        Assert.Equal(modified, TerminalKeyEncoder.Encode(key, modifiers, TerminalKeyModes.ModifyOtherKeys));
        Assert.Equal(kitty, TerminalKeyEncoder.Encode(key, modifiers, TerminalKeyModes.Disambiguate | TerminalKeyModes.ConsoleRecords));
    }

    [Theory]
    [InlineData(Key.A, ModifierKeys.None)]
    [InlineData(Key.D1, ModifierKeys.Shift)]
    [InlineData(Key.Space, ModifierKeys.None)]
    public void Encode_PrintableKeys_AreLeftToTextInput(Key key, ModifierKeys modifiers) =>
        Assert.Null(TerminalKeyEncoder.Encode(key, modifiers));

    [Fact]
    public void Palette_PicksAnsiSetByBackgroundLuminance()
    {
        var dark = new TerminalPalette(0xFFE5E7EB, 0xFF1E1E1E, 0xFF3794FF, 0xFF1B324B);
        var light = new TerminalPalette(0xFF111827, 0xFFF6F8FC, 0xFF007ACC, 0xFFE6F2FB);

        Assert.False(dark.IsLight);
        Assert.True(light.IsLight);
        Assert.NotEqual(dark.Ansi[7], light.Ansi[7]);
    }

    [Fact]
    public void Palette_ResolvesDefaultIndexedRgbBoldAndInverse()
    {
        var palette = new TerminalPalette(0xFFAAAAAA, 0xFF101010, 0xFF00FF00, 0xFF333333);
        var plain = new TerminalCell { Rune = 'x' };
        var red = new TerminalCell { Rune = 'x', Foreground = TerminalColor.Indexed(1) };
        var boldRed = new TerminalCell { Rune = 'x', Foreground = TerminalColor.Indexed(1), Attributes = CellAttributes.Bold };
        var rgb = new TerminalCell { Rune = 'x', Foreground = TerminalColor.Rgb(1, 2, 3) };
        var inverse = new TerminalCell { Rune = 'x', Attributes = CellAttributes.Inverse };

        Assert.Equal(0xFFAAAAAA, palette.ResolveForeground(plain));
        Assert.Equal(0xFF101010, palette.ResolveBackground(plain));
        Assert.Equal(palette.Ansi[1], palette.ResolveForeground(red));
        Assert.Equal(palette.Ansi[9], palette.ResolveForeground(boldRed));
        Assert.Equal(0xFF010203, palette.ResolveForeground(rgb));
        Assert.Equal(0xFF101010, palette.ResolveForeground(inverse));
        Assert.Equal(0xFFAAAAAA, palette.ResolveBackground(inverse));
    }

    [Theory]
    [InlineData(16, 0xFF000000u)]
    [InlineData(196, 0xFFFF0000u)]
    [InlineData(231, 0xFFFFFFFFu)]
    [InlineData(232, 0xFF080808u)]
    [InlineData(255, 0xFFEEEEEEu)]
    public void Xterm256_CubeAndGrayRamp(int index, uint expected) =>
        Assert.Equal(expected, TerminalPalette.Xterm256(index, TerminalPalette.DefaultDark.Ansi));
}
