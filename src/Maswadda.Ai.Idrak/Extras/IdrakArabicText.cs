using System.Text;
using Idrak.Abstraction.Text;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.Vits;
using Idrak.Imaging.Shaping;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// The Unicode and Arabic primitives the text tools share (S-C1, S-C2, S-C3, S-C6), one helper per concern: folding
/// with an index map, uroman romanization, consonant skeletons for vowel-free matching, and RTL detection.
/// </summary>
internal static class IdrakArabicText
{
    private static readonly Lazy<ITextRomanizer> Romanizer = new(CreateRomanizer);

    /// <summary>Whether the code point is an Arabic letter (the Arabic blocks and presentation forms).</summary>
    public static bool IsArabic(int codePoint) =>
        codePoint is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x08A0 and <= 0x08FF)
            or (>= 0xFB50 and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF);

    /// <summary>Whether <paramref name="text"/> has a strong right-to-left letter.</summary>
    public static bool ContainsRightToLeft(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Bidi.ClassOf(rune.Value) is BidiClass.R or BidiClass.AL)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="text"/> has an Arabic letter.</summary>
    public static bool ContainsArabic(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsArabic(rune.Value) && Rune.IsLetter(rune))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Folds <paramref name="text"/> for matching (see <c>ITextSearchMatcherPort.Fold</c>), returning each folded
    /// character's original index. Compatibility decomposition plus dropping combining marks unifies hamza forms
    /// (أ إ آ → ا, ؤ → و, ئ → ي), removes harakat and Latin accents, and undoes presentation forms.
    /// </summary>
    public static (string Text, int[] SourceIndices) Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        var indices = new List<int>(text.Length);
        Span<int> decomposed = stackalloc int[Math.Max(18, UnicodeNormalization.MaxDecompositionLength(compatibility: true))];

        int index = 0;
        while (index < text.Length)
        {
            Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed);
            int count = UnicodeNormalization.Decompose(rune.Value, decomposed, compatibility: true);
            if (count <= 0)
            {
                decomposed[0] = rune.Value;
                count = 1;
            }

            for (int k = 0; k < count; k++)
            {
                int folded = FoldCodePoint(decomposed[k]);
                if (folded < 0)
                {
                    continue;
                }

                foreach (char c in Rune.ToLowerInvariant(new Rune(folded)).ToString())
                {
                    builder.Append(c);
                    indices.Add(index);
                }
            }

            index += consumed;
        }

        return (builder.ToString(), indices.ToArray());
    }

    /// <summary>One decomposed code point folded, or −1 to drop it.</summary>
    private static int FoldCodePoint(int codePoint)
    {
        if (codePoint == 0x0640 || UnicodeNormalization.CombiningClass(codePoint) != 0)
        {
            return -1; // tatweel, harakat, hamza/madda marks, accents
        }

        return codePoint switch
        {
            0x0671 => 0x0627, // ٱ alef wasla → ا
            0x0649 => 0x064A, // ى alef maksura → ي
            0x0629 => 0x0647, // ة taa marbuta → ه
            0x06CC => 0x064A, // Persian yeh → ي
            0x06A9 => 0x0643, // keheh → ك
            >= 0x0660 and <= 0x0669 => '0' + (codePoint - 0x0660),
            >= 0x06F0 and <= 0x06F9 => '0' + (codePoint - 0x06F0),
            0x200B or 0x200C or 0x200D or 0x200E or 0x200F or 0x2060 or 0xFEFF or 0x00AD => -1,
            _ => codePoint,
        };
    }

    /// <summary>The uroman romanization of <paramref name="text"/>, lower-cased.</summary>
    public static string Romanize(string text) => Romanizer.Value.Romanize(text).ToLowerInvariant();

    /// <summary>
    /// A consonant skeleton for vowel-free matching of romanized Arabic: Latin letters only, vowels and the
    /// apostrophes uroman writes for hamza and ain dropped, doubled letters collapsed ("mohammed" and "mhmd" → "mhmd").
    /// </summary>
    public static string Skeleton(string latin)
    {
        var builder = new StringBuilder(latin.Length);
        char previous = '\0';
        foreach (char raw in latin)
        {
            char c = char.ToLowerInvariant(raw);
            if (c is < 'a' or > 'z' || c is 'a' or 'e' or 'i' or 'o' or 'u')
            {
                continue;
            }

            if (c != previous)
            {
                builder.Append(c);
            }

            previous = c;
        }

        return builder.ToString();
    }

    /// <summary>Whether <paramref name="text"/> is Latin letters, digits, spaces and light punctuation only (a romanized query).</summary>
    public static bool IsLatinQuery(string text)
    {
        bool letter = false;
        foreach (char c in text)
        {
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))
            {
                letter = true;
            }
            else if (!char.IsWhiteSpace(c) && c is not ('\'' or '-' or '.' or '`'))
            {
                return false;
            }
        }

        return letter;
    }

    private static ITextRomanizer CreateRomanizer()
    {
        try
        {
            return TextRomanizers.Get(VitsPlugin.UromanArabic);
        }
        catch (Exception)
        {
            // The Vits plug-in registers it; without the registry the class works on its own.
            return new UromanArabicRomanizer();
        }
    }
}
