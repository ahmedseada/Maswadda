namespace Maswadda.Application.Elements;

/// <summary>
/// UI-free rules for the reading direction of card text: whether text reads right-to-left, whether a line looks like
/// code (code must always be laid out left-to-right, or its braces and parentheses come out reversed), and when an
/// RTL card should switch to LTR because code was just typed into it.
/// </summary>
public static class TextDirectionRules
{
    private static readonly string[] CodeKeywords =
    [
        "if", "else", "for", "foreach", "while", "switch", "return", "function", "def", "class", "struct", "interface",
        "public", "private", "protected", "static", "void", "var", "let", "const", "import", "from", "using", "namespace",
        "new", "async", "await", "fn", "func", "package", "select", "lambda", "print", "console"
    ];

    /// <summary>Counts Arabic-script and Latin letters.</summary>
    public static (int Arabic, int Latin) CountScripts(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (0, 0);
        }

        int arabic = 0;
        int latin = 0;
        foreach (char ch in text)
        {
            if (IsArabicLetter(ch))
            {
                arabic++;
            }
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                latin++;
            }
        }

        return (arabic, latin);
    }

    /// <summary>True for Arabic-script letters (Arabic, Arabic Supplement, Arabic Extended-A, presentation forms).</summary>
    public static bool IsArabicLetter(char ch) =>
        ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF'
            or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF';

    /// <summary>True when the text has Arabic letters and at least as many of them as Latin letters.</summary>
    public static bool IsPrimarilyArabic(string? text)
    {
        (int arabic, int latin) = CountScripts(text);
        return arabic > 0 && arabic >= latin;
    }

    /// <summary>
    /// True when one line looks like source code: no Arabic letters, and code punctuation (<c>()</c>, <c>{</c>,
    /// <c>}</c>, <c>=&gt;</c>, <c>==</c>, <c>;</c> at the end, <c>&lt;/</c>) or a code keyword followed by a space,
    /// a parenthesis or a brace. Arabic prose that mentions "(مرجع)" is not code.
    /// </summary>
    public static bool IsCodeLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmed = line.Trim();
        foreach (char ch in trimmed)
        {
            if (IsArabicLetter(ch))
            {
                return false;
            }
        }

        if (trimmed.Contains("()", StringComparison.Ordinal) ||
            trimmed.Contains("=>", StringComparison.Ordinal) ||
            trimmed.Contains("==", StringComparison.Ordinal) ||
            trimmed.Contains("</", StringComparison.Ordinal) ||
            trimmed.Contains("->", StringComparison.Ordinal) ||
            trimmed.Contains("::", StringComparison.Ordinal) ||
            trimmed.Contains('{') ||
            trimmed.Contains('}') ||
            trimmed.EndsWith(';') ||
            trimmed.StartsWith("#include", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string keyword in CodeKeywords)
        {
            if (StartsWithKeyword(trimmed, keyword))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when any line of <paramref name="text"/> looks like code (see <see cref="IsCodeLine"/>).</summary>
    public static bool ContainsCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (string line in text.Split('\n'))
        {
            if (IsCodeLine(line))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The LTR guard: an RTL card switches to LTR when code appears in its text that was not there before (typing,
    /// pasting, an AI rewrite). It fires once, on the change that brought the code in, so a user who switches the card
    /// back to RTL afterwards keeps RTL.
    /// </summary>
    public static bool ShouldSwitchToLeftToRight(bool isRightToLeft, string? before, string? after) =>
        isRightToLeft && ContainsCode(after) && !ContainsCode(before);

    /// <summary>
    /// The direction a card starts in when the user never chose one: RTL for Arabic content without code (or, with no
    /// content, an Arabic title); LTR for code and everything else.
    /// </summary>
    public static bool DetectRightToLeft(string? title, string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            (int arabicTitle, int latinTitle) = CountScripts(title);
            return arabicTitle > 0 && arabicTitle > latinTitle;
        }

        return !ContainsCode(content) && IsPrimarilyArabic(content);
    }

    private static bool StartsWithKeyword(string trimmed, string keyword)
    {
        if (!trimmed.StartsWith(keyword, StringComparison.Ordinal) || trimmed.Length <= keyword.Length)
        {
            return false;
        }

        char next = trimmed[keyword.Length];
        return next is '(' or '{' or '.' || (next == ' ' && trimmed.Length > keyword.Length + 1 && HasCodePunctuation(trimmed));
    }

    private static bool HasCodePunctuation(string text) =>
        text.IndexOfAny(['(', ')', '=', ';', '{', '}', '[', ']', '<', '>', ':']) >= 0;
}
