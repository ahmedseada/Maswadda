using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.Vits;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// Writes numbers as words in a voice's language, with Windows' own speller (ICU). It is a part for Idrak's text step
/// (<see cref="VitsTokenizer.Phonemizers"/>): the MMS voices have no letters for most digits,
/// and Idrak leaves out what a voice has no letter for.
/// </summary>
public sealed partial class SpokenNumbers : ITextPhonemizer
{
    public const string PartName = "maswadda-numbers";

    // Idrak cuts a text into sentences at every full stop, so a decimal's stop is given as this sign.
    private const char DecimalSign = '\u066B';

    public string Name => PartName;

    /// <summary>Lets <paramref name="voice"/> read its text through this part, unless it reads phonemes or romanised text.</summary>
    public static ISpeechSynthesizer Use(ISpeechSynthesizer voice)
    {
        if (voice is VitsSynthesizer { Tokenizer: { Phonemize: false, IsUroman: false } tokenizer })
        {
            tokenizer.Phonemizers = [new SpokenNumbers()];
            tokenizer.Phonemizer = PartName;
            tokenizer.Phonemize = true;
        }

        return voice;
    }

    /// <summary><paramref name="text"/> with the stop inside "3.5" kept from ending a sentence.</summary>
    public static string KeepDecimals(string text) => DecimalStop().Replace(text, DecimalSign.ToString());

    /// <inheritdoc />
    public string Phonemize(string text, string language)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Number().Replace(text, match => $" {Words(match, language)} ");
    }

    private static string Words(Match match, string language)
    {
        string digits = string.Concat(match.Groups["whole"].Value.Where(char.IsDigit).Select(c => (char)('0' + char.GetNumericValue(c))));
        string part = string.Concat(match.Groups["part"].Value.Select(c => (char)('0' + char.GetNumericValue(c))));
        bool ordinal = match.Groups["ordinal"].Success;

        // Phone numbers and codes: digit by digit.
        if (digits.Length > 12 || (digits.Length > 1 && digits[0] == '0'))
        {
            return string.Join(' ', (digits + part).Select(d => Spell(d - '0', language, false) ?? d.ToString()));
        }

        double value = double.Parse(part.Length > 0 ? $"{digits}.{part}" : digits, CultureInfo.InvariantCulture);
        return Spell(match.Groups["minus"].Success ? -value : value, language, ordinal) ?? match.Value;
    }

    /// <summary>The number in words, or null when Windows cannot spell it in this language.</summary>
    private static string? Spell(double value, string language, bool ordinal)
    {
        const int spellOut = 5, defaultRules = 6;
        try
        {
            nint format = unum_open(spellOut, null, 0, Encoding.ASCII.GetBytes(language + '\0'), 0, out int status);
            if (format == 0 || status > 0)
            {
                return null;
            }

            try
            {
                status = 0;
                if (ordinal)
                {
                    const string rules = "%spellout-ordinal";
                    unum_setTextAttribute(format, defaultRules, rules, rules.Length, ref status);
                }

                var words = new char[512];
                int length = unum_formatDouble(format, value, words, words.Length, 0, ref status);
                string spelled = status > 0 || length > words.Length ? string.Empty : new string(words, 0, length);
                return spelled.Length == 0 || spelled.Any(char.IsDigit) ? null : spelled;
            }
            finally
            {
                unum_close(format);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;                                                        // before Windows 10 1703
        }
    }

    [GeneratedRegex(@"(?<=\d)\.(?=\d)")]
    private static partial Regex DecimalStop();

    // "7", "1,250", "3٫5", "-4" (not the dash of "2-3"), "12th".
    [GeneratedRegex(@"(?<minus>(?<![\w\)])-)?(?<whole>\d{1,3}(?:,\d{3})+(?!\d)|\d+)(?:\u066B(?<part>\d+))?(?<ordinal>(?:st|nd|rd|th)\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex Number();

    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint unum_open(int style, string? pattern, int patternLength, byte[] locale, nint parseError, out int status);

    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern void unum_setTextAttribute(nint format, int tag, string value, int length, ref int status);

    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern int unum_formatDouble(nint format, double number, [Out] char[] result, int length, nint position, ref int status);

    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void unum_close(nint format);
}
