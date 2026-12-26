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

    /// <summary>The text cut at its emoji, or null when it has none. A text that cannot have any costs one scan.</summary>
    public static IReadOnlyList<EmojiPiece>? Split(string? text)
    {
        if (!MayHave(text))
        {
            return null;
        }

        List<EmojiPiece>? pieces = null;
        int from = 0;
        for (int at = 0, length; at < text!.Length; at += length)
        {
            length = StringInfo.GetNextTextElementLength(text.AsSpan(at));
            if (!IsEmoji(text.AsSpan(at, length)))
            {
                continue;
            }

            pieces ??= [];
            if (at > from)
            {
                pieces.Add(new EmojiPiece(text[from..at], false));
            }

            pieces.Add(new EmojiPiece(text.Substring(at, length), true));
            from = at + length;
        }

        if (pieces is not null && from < text.Length)
        {
            pieces.Add(new EmojiPiece(text[from..], false));
        }

        return pieces;
    }

    public static bool HasEmoji(string? text) => Split(text) is not null;

    /// <summary>Whether one whole character (grapheme cluster) is shown as a picture.</summary>
    public static bool IsEmoji(ReadOnlySpan<char> character)
    {
        if (!MayHave(character) || character.Contains(AsText) || Rune.DecodeFromUtf16(character, out Rune first, out _) != OperationStatus.Done)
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

    /// <summary>The quick look: no emoji is without one of these characters.</summary>
    private static bool MayHave(ReadOnlySpan<char> text) =>
        text.IndexOfAnyInRange('\uD83C', '\uD83E') >= 0 || text.IndexOfAnyInRange('\u231A', '\u2B55') >= 0 || text.Contains(AsPicture);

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
