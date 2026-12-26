using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Maswadda.App.Emoji;

/// <summary>One piece of a text: a whole emoji, or the text between two of them.</summary>
public readonly record struct EmojiPiece(string Text, bool IsEmoji);

/// <summary>
/// What is an emoji: .NET finds the whole character (joined families, skin tones and keycaps are one), Windows' ICU says
/// what it is. Text-style symbols (© ❤ ✓) are emoji only with variation selector 16, as Unicode has it. Country flags stay
/// text: the Windows font has none and shows their letters.
/// </summary>
public static class EmojiRules
{
    // ICU's UProperty numbers.
    private const int EmojiProperty = 57;
    private const int ShownAsEmojiProperty = 58;

    private const char Joiner = '\u200D';
    private const char Keycap = '\u20E3';
    private const char AsText = '\uFE0E';
    private const char AsPicture = '\uFE0F';

    // No emoji is without one of these characters: the first halves of the emoji planes, the symbols, and "as a picture".
    private static readonly SearchValues<char> Signs = SearchValues.Create(
        [.. Between('\uD83C', '\uD83E'), .. Between('\u231A', '\u24FF'), .. Between('\u25A0', '\u27BF'), .. Between('\u2900', '\u2B55'), AsPicture]);

    /// <summary>The text cut at its first <paramref name="most"/> emoji, or null when it has none. Only the places that can have one are looked at.</summary>
    public static IReadOnlyList<EmojiPiece>? Split(string? text, int most = int.MaxValue)
    {
        List<EmojiPiece>? pieces = null;
        int from = 0;
        for (int at = 0, length, found = 0; found < most && Next(text, at, out at, out length); at += length, found++)
        {
            pieces ??= [];
            if (at > from)
            {
                pieces.Add(new EmojiPiece(text![from..at], false));
            }

            pieces.Add(new EmojiPiece(text!.Substring(at, length), true));
            from = at + length;
        }

        if (pieces is not null && from < text!.Length)
        {
            pieces.Add(new EmojiPiece(text[from..], false));
        }

        return pieces;
    }

    public static bool HasEmoji(string? text) => Next(text, 0, out _, out _);

    private static bool Next(ReadOnlySpan<char> text, int from, out int at, out int length)
    {
        for (at = from, length = 0; at < text.Length; at += length)
        {
            int sign = text[at..].IndexOfAny(Signs);
            if (sign < 0)
            {
                return false;
            }

            // The selector stands behind its character, all the others begin one.
            int back = text[at + sign] != AsPicture ? 0 : sign > 1 && char.IsLowSurrogate(text[at + sign - 1]) ? 2 : Math.Min(sign, 1);
            at += sign - back;
            length = StringInfo.GetNextTextElementLength(text[at..]);
            if (IsEmoji(text.Slice(at, length)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether one whole character (grapheme cluster) is shown as a picture.</summary>
    public static bool IsEmoji(ReadOnlySpan<char> character)
    {
        if (!character.ContainsAny(Signs) || character.Contains(AsText) || Rune.DecodeFromUtf16(character, out Rune first, out _) != OperationStatus.Done)
        {
            return false;
        }

        if (first.IsAscii)
        {
            return character.Contains(AsPicture) && character.Contains(Keycap);
        }

        bool isCountryLetter = first.Value is >= 0x1F1E6 and <= 0x1F1FF;
        return !isCountryLetter && Has(first, EmojiProperty) &&
               (Has(first, ShownAsEmojiProperty) || character.Contains(AsPicture) || character.Contains(Joiner) || HasSkinTone(character));
    }

    private static bool HasSkinTone(ReadOnlySpan<char> character)
    {
        foreach (Rune rune in character.EnumerateRunes())
        {
            if (rune.Value is >= 0x1F3FB and <= 0x1F3FF)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<char> Between(char first, char last) => Enumerable.Range(first, last - first + 1).Select(c => (char)c);

    private static bool Has(Rune rune, int property)
    {
        try
        {
            return HasBinaryProperty(rune.Value, property) != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false; // before Windows 10 1903: emoji stay as WPF draws them
        }
    }

    [DllImport("icu.dll", EntryPoint = "u_hasBinaryProperty", CallingConvention = CallingConvention.Cdecl)]
    private static extern sbyte HasBinaryProperty(int character, int property);
}
