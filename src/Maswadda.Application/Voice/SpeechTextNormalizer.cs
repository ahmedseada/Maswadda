using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Voice;

/// <summary>
/// Prepares text for the MMS VITS voices, whose vocabularies hold letters but no digits or symbols: numbers become
/// words (English or Arabic), URLs become "link", markup symbols are dropped, and "&amp;" and "%" are spoken.
/// </summary>
public static partial class SpeechTextNormalizer
{
    /// <summary>Numbers longer than this are read digit by digit.</summary>
    public const int MaxSpokenNumberDigits = 6;

    public static string Normalize(string? text, string language)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        bool arabic = SpokenLanguage.IsArabic(language);
        string result = ToAsciiDigits(text);
        result = Url().Replace(result, arabic ? " رابط " : " link ");
        result = result.Replace("&", arabic ? " و " : " and ", StringComparison.Ordinal);
        result = result.Replace("%", arabic ? " بالمئة " : " percent ", StringComparison.Ordinal);
        if (!arabic)
        {
            result = EnglishOrdinal().Replace(result, m => " " + OrdinalWords(m.Groups[1].Value) + " ");
        }

        result = Number().Replace(result, m => " " + SpeakNumber(m.Value, arabic) + " ");
        result = Symbols().Replace(result, " ");
        result = Whitespace().Replace(result, " ").Trim();
        return result;
    }

    /// <summary>A whole number as words; very long numbers digit by digit.</summary>
    public static string SpeakNumber(string digits, bool arabic)
    {
        string clean = digits.Replace(",", string.Empty, StringComparison.Ordinal);
        if (clean.Length == 0 || !clean.All(char.IsAsciiDigit))
        {
            return digits;
        }

        if (clean.Length > MaxSpokenNumberDigits)
        {
            return string.Join(' ', clean.Select(d => arabic ? ArabicWords(d - '0') : EnglishWords(d - '0')));
        }

        int value = int.Parse(clean, System.Globalization.CultureInfo.InvariantCulture);
        return arabic ? ArabicWords(value) : EnglishWords(value);
    }

    /// <summary>English words for 0–999,999.</summary>
    public static string EnglishWords(int value)
    {
        if (value < 0)
        {
            return "minus " + EnglishWords(-value);
        }

        string[] units = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

        if (value < 20)
        {
            return units[value];
        }

        if (value < 100)
        {
            return tens[value / 10] + (value % 10 == 0 ? string.Empty : " " + units[value % 10]);
        }

        if (value < 1000)
        {
            return units[value / 100] + " hundred" + (value % 100 == 0 ? string.Empty : " " + EnglishWords(value % 100));
        }

        return EnglishWords(value / 1000) + " thousand" + (value % 1000 == 0 ? string.Empty : " " + EnglishWords(value % 1000));
    }

    /// <summary>"12" → "twelfth", "21" → "twenty first", "40" → "fortieth".</summary>
    public static string OrdinalWords(string digits)
    {
        string cardinal = SpeakNumber(digits, arabic: false);
        int space = cardinal.LastIndexOf(' ');
        string head = space < 0 ? string.Empty : cardinal[..(space + 1)];
        string last = space < 0 ? cardinal : cardinal[(space + 1)..];
        string ordinal = last switch
        {
            "one" => "first",
            "two" => "second",
            "three" => "third",
            "five" => "fifth",
            "eight" => "eighth",
            "nine" => "ninth",
            "twelve" => "twelfth",
            _ when last.EndsWith('y') => last[..^1] + "ieth",
            _ => last + "th"
        };
        return head + ordinal;
    }

    /// <summary>Arabic words (masculine counting forms) for 0–999,999.</summary>
    public static string ArabicWords(int value)
    {
        if (value < 0)
        {
            return "سالب " + ArabicWords(-value);
        }

        string[] units = ["صفر", "واحد", "اثنان", "ثلاثة", "أربعة", "خمسة", "ستة", "سبعة", "ثمانية", "تسعة", "عشرة"];
        string[] tens = ["", "", "عشرون", "ثلاثون", "أربعون", "خمسون", "ستون", "سبعون", "ثمانون", "تسعون"];
        string[] hundreds = ["", "مائة", "مئتان", "ثلاثمائة", "أربعمائة", "خمسمائة", "ستمائة", "سبعمائة", "ثمانمائة", "تسعمائة"];

        if (value <= 10)
        {
            return units[value];
        }

        if (value == 11)
        {
            return "أحد عشر";
        }

        if (value == 12)
        {
            return "اثنا عشر";
        }

        if (value < 20)
        {
            return units[value % 10] + " عشر";
        }

        if (value < 100)
        {
            return value % 10 == 0 ? tens[value / 10] : units[value % 10] + " و" + tens[value / 10];
        }

        if (value < 1000)
        {
            string head = hundreds[value / 100];
            return value % 100 == 0 ? head : head + " و" + ArabicWords(value % 100);
        }

        int thousands = value / 1000;
        string thousandsWords = thousands switch
        {
            1 => "ألف",
            2 => "ألفان",
            <= 10 => ArabicWords(thousands) + " آلاف",
            _ => ArabicWords(thousands) + " ألف"
        };
        return value % 1000 == 0 ? thousandsWords : thousandsWords + " و" + ArabicWords(value % 1000);
    }

    /// <summary>Arabic-Indic and Persian digits as ASCII digits.</summary>
    public static string ToAsciiDigits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            sb.Append(ch switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => ch
            });
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"\b(?:https?://|www\.)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"\b(\d{1,6})(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnglishOrdinal();

    [GeneratedRegex(@"\d{1,3}(?:,\d{3})+(?!\d)|\d+")]
    private static partial Regex Number();

    [GeneratedRegex(@"[`*_#~^<>{}\[\]|\\=+@$]")]
    private static partial Regex Symbols();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
