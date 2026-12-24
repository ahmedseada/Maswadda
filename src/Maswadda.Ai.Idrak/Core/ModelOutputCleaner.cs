using System.Text.RegularExpressions;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Cleans model output before it touches a card: reasoning blocks and, for fill-in-the-middle, Markdown fences. End tokens
/// never reach it: Idrak stops at them (<see cref="IdrakFim.Options"/>).
/// </summary>
public static partial class ModelOutputCleaner
{
    /// <summary>Removes &lt;think&gt;…&lt;/think&gt; blocks, an unclosed &lt;think&gt; to the end, and text before a stray &lt;/think&gt;.</summary>
    public static string StripThinking(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = ThinkBlockRegex().Replace(text, string.Empty);
        int strayClose = result.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (strayClose >= 0)
        {
            result = result[(strayClose + "</think>".Length)..];
        }

        int unclosed = result.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (unclosed >= 0)
        {
            result = result[..unclosed];
        }

        return result.Trim();
    }

    /// <summary>
    /// The code a fill-in-the-middle reply inserts: reasoning removed, and when the reply is a
    /// chat-style answer with a fenced block, only the first block's code (never the prose around it). Leading and
    /// trailing blank lines are removed; indentation inside is kept.
    /// </summary>
    public static string CleanFim(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string text = StripThinkingKeepIndent(raw);

        Match fence = FenceRegex().Match(text);
        if (fence.Success)
        {
            text = fence.Groups["code"].Value;
        }
        else if (text.TrimStart().StartsWith("```", StringComparison.Ordinal))
        {
            // An opening fence without a closing one (the reply was cut): drop the fence line.
            int newline = text.IndexOf('\n');
            text = newline >= 0 ? text[(newline + 1)..] : string.Empty;
        }

        return TrimBlankLines(text);
    }

    private static string StripThinkingKeepIndent(string text)
    {
        string result = ThinkBlockRegex().Replace(text, string.Empty);
        int strayClose = result.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (strayClose >= 0)
        {
            result = result[(strayClose + "</think>".Length)..];
        }

        int unclosed = result.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        return unclosed >= 0 ? result[..unclosed] : result;
    }

    private static string TrimBlankLines(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        int start = 0;
        int end = lines.Length - 1;
        while (start <= end && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        while (end >= start && string.IsNullOrWhiteSpace(lines[end]))
        {
            end--;
        }

        return start > end ? string.Empty : string.Join("\n", lines[start..(end + 1)]).TrimEnd();
    }

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"```[^\n`]*\n(?<code>[\s\S]*?)```")]
    private static partial Regex FenceRegex();
}
