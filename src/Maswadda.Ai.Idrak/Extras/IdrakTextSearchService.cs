using System.Text;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Arabic-aware, typo-tolerant text matching (S-C1 + S-C3): exact, folded (<c>UnicodeNormalization</c>), romanized
/// (<c>UromanArabicRomanizer</c> consonant skeletons) and fuzzy (<c>TextMatchers</c> semi-global edit distance) hits,
/// each mapped back to a span of the original text.
/// </summary>
public sealed class IdrakTextSearchService : ITextSearchMatcherPort
{
    /// <summary>Fuzzy matching is skipped for texts longer than this (it is O(query × text)).</summary>
    public const int MaxFuzzyTextLength = 400_000;

    private const int MinSkeletonLength = 3;

    private readonly ILogger<IdrakTextSearchService> _logger;

    public IdrakTextSearchService(ILogger<IdrakTextSearchService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public FoldedText Fold(string text)
    {
        (string folded, int[] indices) = IdrakArabicText.Fold(text ?? string.Empty);
        return new FoldedText(folded, indices);
    }

    /// <inheritdoc />
    public string? Romanize(string text)
    {
        if (string.IsNullOrEmpty(text) || !IdrakArabicText.ContainsArabic(text))
        {
            return null;
        }

        try
        {
            return IdrakArabicText.Romanize(text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Romanization failed.");
            return null;
        }
    }

    /// <inheritdoc />
    public PreparedSearchText Prepare(string text)
    {
        string original = text ?? string.Empty;
        FoldedText folded = Fold(original);
        if (!IdrakArabicText.ContainsArabic(original))
        {
            return new PreparedSearchText(original, folded, null, null, null);
        }

        // One skeleton per Arabic word, space-separated, each character mapped to its word's span in the original.
        var skeletons = new StringBuilder();
        var starts = new List<int>();
        var ends = new List<int>();
        foreach ((int start, int end) in ArabicWords(original))
        {
            string skeleton;
            try
            {
                skeleton = IdrakArabicText.Skeleton(IdrakArabicText.Romanize(original[start..end]));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Romanization of a word failed.");
                continue;
            }

            if (skeleton.Length == 0)
            {
                continue;
            }

            if (skeletons.Length > 0)
            {
                skeletons.Append(' ');
                starts.Add(start);
                ends.Add(end);
            }

            foreach (char c in skeleton)
            {
                skeletons.Append(c);
                starts.Add(start);
                ends.Add(end);
            }
        }

        return skeletons.Length == 0
            ? new PreparedSearchText(original, folded, null, null, null)
            : new PreparedSearchText(original, folded, skeletons.ToString(), starts, ends);
    }

    /// <inheritdoc />
    public TextSearchHit? Find(string query, string text, int from = 0, TextSearchOptions? options = null) =>
        Find(query, Prepare(text), from, options);

    /// <inheritdoc />
    public TextSearchHit? Find(string query, PreparedSearchText text, int from = 0, TextSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        TextSearchOptions settings = options ?? TextSearchOptions.Default;
        if (string.IsNullOrWhiteSpace(query) || text.Original.Length == 0)
        {
            return null;
        }

        string trimmed = query.Trim();
        int start = Math.Clamp(from, 0, text.Original.Length);

        int exact = text.Original.IndexOf(trimmed, start, StringComparison.OrdinalIgnoreCase);
        if (exact >= 0)
        {
            return new TextSearchHit(exact, trimmed.Length, TextSearchMatchKind.Exact);
        }

        string foldedQuery = IdrakArabicText.Fold(trimmed).Text;
        if (foldedQuery.Length == 0)
        {
            return null;
        }

        int foldedFrom = FoldedIndexAtOrAfter(text.Folded, start);
        if (settings.AllowFolded && foldedFrom < text.Folded.Text.Length)
        {
            int folded = text.Folded.Text.IndexOf(foldedQuery, foldedFrom, StringComparison.Ordinal);
            if (folded >= 0)
            {
                (int s, int l) = text.Folded.MapToSource(folded, foldedQuery.Length, text.Original.Length);
                return new TextSearchHit(s, l, TextSearchMatchKind.Folded);
            }
        }

        if (settings.AllowRomanized && text.Romanized is { } romanized && IdrakArabicText.IsLatinQuery(trimmed))
        {
            TextSearchHit? hit = FindRomanized(trimmed, text, romanized, start, settings);
            if (hit is not null)
            {
                return hit;
            }
        }

        if (settings.AllowTypos && foldedFrom < text.Folded.Text.Length && text.Folded.Text.Length <= MaxFuzzyTextLength)
        {
            return FindFuzzy(foldedQuery, text, foldedFrom, settings);
        }

        return null;
    }

    private static TextSearchHit? FindRomanized(string query, PreparedSearchText text, string romanized, int start, TextSearchOptions settings)
    {
        string skeleton = IdrakArabicText.Skeleton(query);
        if (skeleton.Length < MinSkeletonLength)
        {
            return null;
        }

        IReadOnlyList<int> starts = text.RomanizedWordStarts!;
        IReadOnlyList<int> ends = text.RomanizedWordEnds!;
        int at = romanized.IndexOf(skeleton, StringComparison.Ordinal);
        while (at >= 0 && starts[at] < start)
        {
            at = romanized.IndexOf(skeleton, at + 1, StringComparison.Ordinal);
        }

        int distance = 0;
        if (at < 0 && settings.AllowTypos && skeleton.Length >= 4)
        {
            TextMatch? near = TextMatchers.Best(skeleton, romanized, 0, new TextMatchOptions { WordBoundaries = false });
            int allowed = AllowedEdits(skeleton.Length, settings.MaxErrorRate);
            if (near is { } match && match.Distance <= allowed && match.Length > 0 && starts[match.Start] >= start)
            {
                at = match.Start;
                distance = match.Distance;
                skeleton = romanized.Substring(match.Start, match.Length);
            }
        }

        if (at < 0)
        {
            return null;
        }

        int first = starts[at];
        int last = ends[Math.Min(romanized.Length - 1, at + skeleton.Length - 1)];
        return new TextSearchHit(first, Math.Max(1, last - first), TextSearchMatchKind.Romanized, distance);
    }

    private static TextSearchHit? FindFuzzy(string foldedQuery, PreparedSearchText text, int foldedFrom, TextSearchOptions settings)
    {
        int allowed = AllowedEdits(foldedQuery.Length, settings.MaxErrorRate);
        if (settings.MaxErrorRate <= 0 || foldedQuery.Length < 3)
        {
            return null; // too short to tell a typo from a different word
        }

        TextMatch? near = TextMatchers.Best(
            foldedQuery,
            text.Folded.Text,
            foldedFrom,
            new TextMatchOptions { WordBoundaries = settings.WordBoundaries });
        if (near is not { } match || match.Length == 0 || match.Distance > allowed)
        {
            return null;
        }

        (int s, int l) = text.Folded.MapToSource(match.Start, match.Length, text.Original.Length);
        return new TextSearchHit(s, l, TextSearchMatchKind.Fuzzy, match.Distance);
    }

    /// <summary>
    /// The edits a fuzzy hit may need: the error rate times the length, rounded (a swapped pair of letters is two edits,
    /// so "recieve" still finds "receive"), at least one.
    /// </summary>
    private static int AllowedEdits(int length, double maxErrorRate) =>
        Math.Max(1, (int)Math.Round(length * Math.Clamp(maxErrorRate, 0, 0.5), MidpointRounding.AwayFromZero));

    /// <summary>The first folded index whose source index is at or after <paramref name="sourceIndex"/>.</summary>
    private static int FoldedIndexAtOrAfter(FoldedText folded, int sourceIndex)
    {
        if (sourceIndex <= 0)
        {
            return 0;
        }

        IReadOnlyList<int> map = folded.SourceIndices;
        int lo = 0, hi = map.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (map[mid] < sourceIndex)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>The spans of words that contain Arabic letters.</summary>
    private static IEnumerable<(int Start, int End)> ArabicWords(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !IsWordChar(text, i))
            {
                i++;
            }

            int start = i;
            bool arabic = false;
            while (i < text.Length && IsWordChar(text, i))
            {
                arabic |= IdrakArabicText.IsArabic(text[i]);
                i++;
            }

            if (i > start && arabic)
            {
                yield return (start, i);
            }
        }
    }

    private static bool IsWordChar(string text, int index)
    {
        char c = text[index];
        return char.IsLetterOrDigit(c) || char.IsSurrogate(c)
            || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
            || c == '\u0640';
    }
}
