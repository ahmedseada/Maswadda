using System.Text.RegularExpressions;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Cleans model output before it touches a card: reasoning blocks, chat-template tokens, Markdown fences and, for
/// fill-in-the-middle, everything after the model's end-of-middle tokens.
/// </summary>
public static partial class ModelOutputCleaner
{
    private static readonly string[] FimEndTokens =
    [
        "<|endoftext|>", "<|fim_pad|>", "<|file_sep|>", "<|fim_prefix|>", "<|fim_suffix|>", "<|fim_middle|>", "<|repo_name|>",
        "<|im_end|>", "<|im_start|>", "<fim_prefix>", "<fim_suffix>", "<fim_middle>", "<|EOT|>", "</s>", "<EOT>", "<|end_of_text|>"
    ];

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
    /// The code a fill-in-the-middle reply inserts: cut at the first end token, reasoning removed, and when the reply is a
    /// chat-style answer with a fenced block, only the first block's code (never the prose around it). Leading and
    /// trailing blank lines are removed; indentation inside is kept.
    /// </summary>
    public static string CleanFim(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string text = raw;
        int cut = text.Length;
        foreach (string token in FimEndTokens)
        {
            int at = text.IndexOf(token, StringComparison.Ordinal);
            if (at >= 0 && at < cut)
            {
                cut = at;
            }
        }

        text = text[..cut];
        text = StripThinkingKeepIndent(text);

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

    /// <summary>
    /// Whether a reply is degenerate: the same line repeated (three or more lines with at most one distinct, or more than
    /// half of four or more lines duplicates), which tiny models sometimes produce when sampling goes into a loop.
    /// </summary>
    public static bool IsDegenerate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        List<string> lines = [.. text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        if (lines.Count < 3)
        {
            return false;
        }

        int distinct = lines.Distinct(StringComparer.Ordinal).Count();
        return distinct <= 1 || (lines.Count >= 4 && distinct * 2 <= lines.Count);
    }

    /// <summary>Removes a Markdown fence around a whole reply, keeping its content.</summary>
    public static string StripFences(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        Match fence = FenceRegex().Match(text);
        return fence.Success && text.Trim().StartsWith("```", StringComparison.Ordinal) ? TrimBlankLines(fence.Groups["code"].Value) : text.Trim();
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
