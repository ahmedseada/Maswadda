using Maswadda.Application.Ports;

namespace Maswadda.Application.Services;

/// <summary>
/// Pure-.NET script-aware token count estimator used when no local BPE/Unigram tokenizer is loaded (L1.06).
/// </summary>
public static class TokenBudgetEstimator
{
    public const int DefaultContextLimit = 4096;

    /// <summary>Estimates the token count for <paramref name="text"/> across Latin, Arabic, CJK, and punctuation.</summary>
    public static int EstimateTextTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        int latinOrDigits = 0;
        int arabicOrComplex = 0;
        int cjkOrSymbols = 0;

        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            if (ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF')
            {
                arabicOrComplex++;
            }
            else if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF')
            {
                cjkOrSymbols++;
            }
            else if (char.IsAsciiLetterOrDigit(ch))
            {
                latinOrDigits++;
            }
            else
            {
                cjkOrSymbols++;
            }
        }

        double raw = (latinOrDigits / 3.8) + (arabicOrComplex / 2.1) + (cjkOrSymbols * 0.65);
        return Math.Max(1, (int)Math.Ceiling(raw));
    }

    /// <summary>Builds a <see cref="TokenBudgetEstimate"/> across multiple card texts.</summary>
    public static TokenBudgetEstimate Estimate(
        IReadOnlyList<string> texts,
        int contextLimit = DefaultContextLimit,
        string? modelName = null)
    {
        if (texts is null || texts.Count == 0)
        {
            return new TokenBudgetEstimate(0, contextLimit, IsExactTokenizer: false, modelName);
        }

        int total = 0;
        foreach (string text in texts)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                total += EstimateTextTokens(text) + 4; // small per-card prompt framing overhead
            }
        }

        return new TokenBudgetEstimate(total, contextLimit, IsExactTokenizer: false, modelName);
    }
}
