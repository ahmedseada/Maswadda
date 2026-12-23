using System.Text;

namespace Maswadda.Application.Elements;

/// <summary>
/// The text of a code editor's line-number gutter. With wrapping on, one logical line can take several visual rows:
/// the gutter shows the number on the first row of each logical line and leaves wrapped continuation rows blank, so
/// every number stays level with its line (elements-qa D05).
/// </summary>
public static class CodeGutterLayout
{
    /// <summary>One number per logical line (no wrapping), at least "1".</summary>
    public static string Build(string? text)
    {
        int lines = 1;
        foreach (char c in text ?? string.Empty)
        {
            if (c == '\n')
            {
                lines++;
            }
        }

        var builder = new StringBuilder(lines * 3);
        for (int i = 1; i <= lines; i++)
        {
            if (i > 1)
            {
                builder.Append('\n');
            }

            builder.Append(i);
        }

        return builder.ToString();
    }

    /// <summary>
    /// One gutter row per visual row of the editor. <paramref name="visualLineStarts"/> are the character indexes where
    /// the editor's visual rows begin (TextBox.GetCharacterIndexFromLineIndex for each row), in order. A row that starts
    /// a logical line (index 0 or right after '\n') gets that line's number; a wrapped continuation row gets a blank.
    /// </summary>
    public static string Build(string? text, IReadOnlyList<int> visualLineStarts)
    {
        ArgumentNullException.ThrowIfNull(visualLineStarts);
        string content = text ?? string.Empty;
        if (visualLineStarts.Count == 0)
        {
            return Build(content);
        }

        var builder = new StringBuilder(visualLineStarts.Count * 3);
        int logicalLine = 1;
        int scanned = 0;
        for (int row = 0; row < visualLineStarts.Count; row++)
        {
            int start = Math.Clamp(visualLineStarts[row], 0, content.Length);
            for (; scanned < start; scanned++)
            {
                if (content[scanned] == '\n')
                {
                    logicalLine++;
                }
            }

            if (row > 0)
            {
                builder.Append('\n');
            }

            bool startsLogicalLine = start == 0 || content[start - 1] == '\n';
            if (startsLogicalLine)
            {
                builder.Append(logicalLine);
            }
        }

        return builder.ToString();
    }
}
