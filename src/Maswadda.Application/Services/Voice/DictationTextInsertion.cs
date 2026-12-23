namespace Maswadda.Application.Services.Voice;

/// <summary>How to insert a dictated phrase: replace [<see cref="SelectionStart"/>, +<see cref="SelectionLength"/>) with <see cref="InsertText"/> and put the caret at <see cref="CaretAfter"/>.</summary>
public readonly record struct DictationEdit(string InsertText, int SelectionStart, int SelectionLength, int CaretAfter)
{
    public bool IsEmpty => InsertText.Length == 0 && SelectionLength == 0;

    /// <summary>The text after the edit.</summary>
    public string ApplyTo(string text) =>
        string.Concat(text.AsSpan(0, SelectionStart), InsertText, text.AsSpan(SelectionStart + SelectionLength));
}

/// <summary>
/// Inserts a dictated phrase at the caret of the focused field (replacing the selection), adding a space before or after
/// it only where the neighbouring text needs one, and lower-casing Whisper's sentence capital when the phrase continues a
/// sentence. Works the same for Arabic and English.
/// </summary>
public static class DictationTextInsertion
{
    private const string NoSpaceAfter = "([{\"'«“‘\u00BF\u00A1";
    private const string NoSpaceBefore = ".,;:!?)]}\"'»”’،؛؟…";

    public static DictationEdit Compute(string? text, int caretIndex, int selectionLength, string? phrase)
    {
        text ??= string.Empty;
        int start = Math.Clamp(caretIndex, 0, text.Length);
        int length = Math.Clamp(selectionLength, 0, text.Length - start);
        string spoken = (phrase ?? string.Empty).Trim();
        if (spoken.Length == 0)
        {
            return new DictationEdit(string.Empty, start, 0, start);
        }

        char? before = start > 0 ? text[start - 1] : null;
        char? after = start + length < text.Length ? text[start + length] : null;

        if (ContinuesSentence(text, start) && StartsWithSentenceCapital(spoken))
        {
            spoken = char.ToLowerInvariant(spoken[0]) + spoken[1..];
        }

        bool leadingSpace = before is { } b && !char.IsWhiteSpace(b) && !NoSpaceAfter.Contains(b) && !NoSpaceBefore.Contains(spoken[0]);
        bool trailingSpace = after is { } a && !char.IsWhiteSpace(a) && !NoSpaceBefore.Contains(a);
        string insert = $"{(leadingSpace ? " " : string.Empty)}{spoken}{(trailingSpace ? " " : string.Empty)}";
        int caret = start + insert.Length - (trailingSpace ? 1 : 0);
        return new DictationEdit(insert, start, length, caret);
    }

    // True when the text before the caret is mid-sentence (its last non-space character is a letter, digit or comma).
    private static bool ContinuesSentence(string text, int caret)
    {
        for (int i = caret - 1; i >= 0; i--)
        {
            char c = text[i];
            if (c is '\n' or '\r')
            {
                return false;
            }

            if (!char.IsWhiteSpace(c))
            {
                return char.IsLetterOrDigit(c) || c is ',' or '،' or ';' or '؛';
            }
        }

        return false;
    }

    // "Hello" yes; "I", "I'm", "API", "iPhone" and Arabic no.
    private static bool StartsWithSentenceCapital(string phrase)
    {
        if (phrase.Length < 2 || !char.IsUpper(phrase[0]) || phrase[0] > 'Z')
        {
            return false;
        }

        if (phrase[0] == 'I' && (phrase[1] == ' ' || phrase[1] == '\''))
        {
            return false;
        }

        return char.IsLower(phrase[1]);
    }
}
