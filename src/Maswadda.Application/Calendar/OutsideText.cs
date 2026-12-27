using System.Globalization;
using System.Text;

namespace Maswadda.Application.Calendar;

/// <summary>Makes text from outside (calendar files, Outlook) safe to show and keep: no control characters, no tricks with the writing direction, a limited length.</summary>
public static class OutsideText
{
    /// <summary>
    /// Cleans <paramref name="text"/>. Line breaks stay only with <paramref name="keepLines"/>. The characters that force
    /// a direction go, because they can make a name or an address look like another; ordinary Arabic does not need them.
    /// </summary>
    public static string Clean(string? text, int maxLength, bool keepLines = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = new StringBuilder(Math.Min(text.Length, maxLength));
        for (int i = 0; i < text.Length && result.Length < maxLength; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n' or '\u2028' or '\u2029')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                result.Append(keepLines ? '\n' : ' ');
            }
            else if (c == '\t')
            {
                result.Append(keepLines ? '\t' : ' ');
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                if (result.Length + 2 > maxLength)
                {
                    break;
                }

                result.Append(c).Append(text[++i]);
            }
            else if (!char.IsSurrogate(c) && !char.IsControl(c) && !IsHidden(c))
            {
                result.Append(c);
            }
        }

        return result.ToString().Trim();
    }

    /// <summary>A character that shows nothing, or forces a writing direction.</summary>
    internal static bool IsHidden(char c) =>
        c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\uFEFF' or '\u200B' || char.GetUnicodeCategory(c) == UnicodeCategory.OtherNotAssigned;
}
