using System.Runtime.CompilerServices;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Search;

/// <summary>A card Quick Open can find: its title, ALL its searchable text, where it lives and when it last changed.</summary>
/// <param name="Id">The card.</param>
/// <param name="BoardId">Its pad.</param>
/// <param name="BoardTitle">Its pad's name (shown next to the hit).</param>
/// <param name="Title">The card title.</param>
/// <param name="Body">Everything else Quick Open matches: text, code, list/task/tree rows, link titles and URLs, file names, captions.</param>
/// <param name="TypeLabel">The badge shown on the hit ("NOTE", "CODE").</param>
/// <param name="ItemType">The element type.</param>
/// <param name="UpdatedAt">Last change (recent cards, ranking ties).</param>
/// <param name="IsOnOpenPad">On the pad that is open now (ranked a little higher).</param>
public sealed record SearchableCard(
    Guid Id,
    Guid BoardId,
    string BoardTitle,
    string Title,
    string Body,
    string TypeLabel,
    CanvasItemType ItemType,
    DateTimeOffset UpdatedAt,
    bool IsOnOpenPad);

/// <summary>A card that matched: lower <see cref="Score"/> is better; the hits point into the title and body for highlighting.</summary>
public sealed record CardSearchHit(SearchableCard Card, int Score, TextSearchHit? TitleHit, TextSearchHit? BodyHit)
{
    /// <summary>Where in the card the match is ("page 3" of a PDF), or null.</summary>
    public string? Place { get; init; } =
        BodyHit is not null && Card.ItemType == CanvasItemType.Pdf ? PdfCardText.LabelAt(Card.Body, BodyHit.Start) : null;
}

/// <summary>
/// Finds cards for Quick Open. The default is <see cref="KeywordCardSearchProvider"/> (Arabic-aware, typo-tolerant
/// keyword matching); <see cref="HybridCardSearchProvider"/> adds E1's search by meaning on top of it when it can run.
/// </summary>
public interface ICardSearchProvider
{
    /// <param name="early">Gets the keyword hits when more may follow; the result starts with the same hits.</param>
    Task<IReadOnlyList<CardSearchHit>> SearchAsync(string query, IReadOnlyList<SearchableCard> cards, int limit, CancellationToken ct = default,
        IProgress<IReadOnlyList<CardSearchHit>>? early = null);
}

/// <summary>A text split around one highlighted match ("Before" + "Match" + "After").</summary>
public sealed record TextHighlight(string Before, string Match, string After)
{
    public static TextHighlight Plain(string? text) => new(text ?? string.Empty, string.Empty, string.Empty);

    public bool HasMatch => Match.Length > 0;

    public override string ToString() => Before + Match + After;

    /// <summary>The text with the match marked by <paramref name="hit"/> (no change when there is none).</summary>
    public static TextHighlight Of(string? text, TextSearchHit? hit)
    {
        string value = text ?? string.Empty;
        if (hit is null || hit.Start < 0 || hit.Start >= value.Length)
        {
            return Plain(value);
        }

        int length = Math.Min(hit.Length, value.Length - hit.Start);
        return new TextHighlight(value[..hit.Start], value.Substring(hit.Start, length), value[(hit.Start + length)..]);
    }

    /// <summary>A one-line excerpt of <paramref name="text"/> around the hit, with "…" where it was cut.</summary>
    public static TextHighlight Snippet(string? text, TextSearchHit? hit, int context = 46)
    {
        string value = text ?? string.Empty;
        if (hit is null || hit.Start < 0 || hit.Start >= value.Length)
        {
            return Plain(OneLine(value.Length > context * 2 ? value[..(context * 2)] + "…" : value));
        }

        int length = Math.Min(hit.Length, value.Length - hit.Start);
        int from = Math.Max(0, hit.Start - context);
        int to = Math.Min(value.Length, hit.Start + length + context);
        string before = (from > 0 ? "…" : string.Empty) + value[from..hit.Start];
        string after = value[(hit.Start + length)..to] + (to < value.Length ? "…" : string.Empty);
        return new TextHighlight(OneLine(before), OneLine(value.Substring(hit.Start, length)), OneLine(after));
    }

    private static string OneLine(string text) => text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
}

/// <summary>
/// Scores a query against a text with <see cref="ITextSearchMatcherPort"/> (exact, Arabic-folded, romanized, typo-tolerant):
/// the whole query first, otherwise every word must match. Lower scores are better.
/// </summary>
public sealed class QuickOpenMatcher
{
    /// <summary>Texts longer than this are matched without typo tolerance (fuzzy matching is O(query × text)).</summary>
    public const int FuzzyBodyLimit = 6000;

    /// <summary>Shorter queries match exactly (Arabic-folded or romanized) only: one typo in three letters is another word.</summary>
    public const int MinTypoQueryLength = 4;

    private readonly ITextSearchMatcherPort _matcher;

    public QuickOpenMatcher(ITextSearchMatcherPort matcher)
    {
        _matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
    }

    public ITextSearchMatcherPort Port => _matcher;

    /// <summary>The best hit of <paramref name="query"/> in <paramref name="text"/> with its score, or null when it does not match.</summary>
    public (int Score, TextSearchHit Hit)? Match(string query, string? text, bool allowTypos = true) =>
        string.IsNullOrWhiteSpace(query) || string.IsNullOrEmpty(text) ? null : Match(query, _matcher.Prepare(text), allowTypos);

    /// <summary>The same for a text that is searched again and again.</summary>
    public (int Score, TextSearchHit Hit)? Match(string query, PreparedSearchText prepared, bool allowTypos = true)
    {
        string text = prepared.Original;
        if (string.IsNullOrWhiteSpace(query) || text.Length == 0)
        {
            return null;
        }

        string trimmed = query.Trim();
        TextSearchOptions options = allowTypos && text.Length <= FuzzyBodyLimit && trimmed.Length >= MinTypoQueryLength
            ? TextSearchOptions.Default
            : TextSearchOptions.NoTypos;
        if (_matcher.Find(trimmed, prepared, 0, options) is { } phrase)
        {
            return (Score(phrase, text), phrase);
        }

        string[] words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
        {
            return null;
        }

        TextSearchHit? first = null;
        int total = 0;
        foreach (string word in words)
        {
            TextSearchHit? hit = _matcher.Find(word, prepared, 0, word.Length >= MinTypoQueryLength ? options : TextSearchOptions.NoTypos);
            if (hit is null)
            {
                return null;
            }

            first ??= hit;
            total += Score(hit, text);
        }

        return (total + 100, first!);
    }

    /// <summary>Kind first (exact, folded, romanized, typo), then a bonus for matching at the start or at a word start.</summary>
    private static int Score(TextSearchHit hit, string text)
    {
        int score = hit.Rank;
        if (hit.Start == 0)
        {
            score -= 300;
        }
        else if (hit.Start > 0 && hit.Start < text.Length && !char.IsLetterOrDigit(text[hit.Start - 1]))
        {
            score -= 150;
        }

        return score;
    }
}

/// <summary>
/// Quick Open over E1's hybrid search (<see cref="IHybridSearchPort"/>): the keyword hits come first, with their
/// highlights; when search by meaning runs (an embedder is installed and AI is on), cards it finds that no keyword
/// matched follow them, ranked by the hybrid score. Keyword-only mode (or a failure) gives exactly the keyword results.
/// The first search loads the model, so the keyword hits are reported before it.
/// </summary>
public sealed class HybridCardSearchProvider : ICardSearchProvider
{
    /// <summary>Meaning-only hits rank after every keyword hit.</summary>
    public const int MeaningOnlyBaseScore = 100_000;

    private readonly IHybridSearchPort _hybrid;
    private readonly ICardSearchProvider _keyword;

    public HybridCardSearchProvider(IHybridSearchPort hybrid, ICardSearchProvider keyword)
    {
        _hybrid = hybrid ?? throw new ArgumentNullException(nameof(hybrid));
        _keyword = keyword ?? throw new ArgumentNullException(nameof(keyword));
    }

    public async Task<IReadOnlyList<CardSearchHit>> SearchAsync(string query, IReadOnlyList<SearchableCard> cards, int limit, CancellationToken ct = default,
        IProgress<IReadOnlyList<CardSearchHit>>? early = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        IReadOnlyList<CardSearchHit> keyword = await _keyword.SearchAsync(query, cards, limit, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(query) || keyword.Count >= limit)
        {
            return keyword;
        }

        early?.Report(keyword);
        HybridSearchResult result;
        try
        {
            result = await _hybrid.SearchAsync(query, Math.Max(limit, 20), null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return keyword;
        }

        var byId = cards.ToDictionary(c => c.Id);
        var seen = keyword.Select(h => h.Card.Id).ToHashSet();
        var merged = new List<CardSearchHit>(keyword);
        int rank = 0;
        foreach (HybridSearchHit hit in result.Hits)
        {
            rank++;
            if (merged.Count >= limit)
            {
                break;
            }

            // Only cards Quick Open can show (a Secret is never in the index), and only what the keywords missed.
            if (hit.VectorRank is null || !byId.TryGetValue(hit.ItemId, out SearchableCard? card) || !seen.Add(card.Id))
            {
                continue;
            }

            merged.Add(new CardSearchHit(card, MeaningOnlyBaseScore + rank, null, null) { Place = hit.Place });
        }

        return merged;
    }
}

/// <summary>
/// Default card search: a title hit beats a body hit, cards on the open pad come first among equals, then the most
/// recently changed. Every word of a multi-word query must appear in the title or the body.
/// </summary>
public sealed class KeywordCardSearchProvider : ICardSearchProvider
{
    private const int BodyPenalty = 600;
    private const int OpenPadBonus = 60;

    private readonly QuickOpenMatcher _matcher;

    // The cards as they were searched last, for the next letters; they go with the cards. Long texts are too large to keep.
    private readonly ConditionalWeakTable<SearchableCard, Texts> _texts = [];

    private sealed record Texts(PreparedSearchText Title, PreparedSearchText? Body);

    public KeywordCardSearchProvider(ITextSearchMatcherPort matcher)
    {
        _matcher = new QuickOpenMatcher(matcher);
    }

    public Task<IReadOnlyList<CardSearchHit>> SearchAsync(string query, IReadOnlyList<SearchableCard> cards, int limit, CancellationToken ct = default,
        IProgress<IReadOnlyList<CardSearchHit>>? early = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var hits = new List<CardSearchHit>();
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult<IReadOnlyList<CardSearchHit>>(hits);
        }

        foreach (SearchableCard card in cards)
        {
            ct.ThrowIfCancellationRequested();
            Texts texts = _texts.GetValue(card, c => new Texts(_matcher.Port.Prepare(c.Title),
                c.Body.Length <= QuickOpenMatcher.FuzzyBodyLimit ? _matcher.Port.Prepare(c.Body) : null));
            (int Score, TextSearchHit Hit)? title = _matcher.Match(query, texts.Title);
            (int Score, TextSearchHit Hit)? body = title is null || title.Value.Hit.Kind != TextSearchMatchKind.Exact
                ? texts.Body is { } kept ? _matcher.Match(query, kept) : _matcher.Match(query, card.Body)
                : null;
            if (title is null && body is null)
            {
                continue;
            }

            int score = Math.Min(title?.Score ?? int.MaxValue, (body?.Score ?? (int.MaxValue - BodyPenalty)) + BodyPenalty);
            if (card.IsOnOpenPad)
            {
                score -= OpenPadBonus;
            }

            // A near-miss in the title is not highlighted when the content holds the real match.
            TextSearchHit? titleHit = title?.Hit is { Kind: TextSearchMatchKind.Fuzzy } && body is not null && body.Value.Hit.Kind != TextSearchMatchKind.Fuzzy
                ? null
                : title?.Hit;
            hits.Add(new CardSearchHit(card, score, titleHit, body?.Hit));
        }

        IReadOnlyList<CardSearchHit> ranked = hits
            .OrderBy(h => h.Score)
            .ThenByDescending(h => h.Card.UpdatedAt)
            .Take(Math.Max(1, limit))
            .ToList();
        return Task.FromResult(ranked);
    }
}
