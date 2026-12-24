using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ClaudeCode;

/// <summary>The cards to offer, best first, and why there are none (null when there are some).</summary>
public sealed record RelatedCardOffers(IReadOnlyList<PromptAddition> Cards, string? Message);

/// <summary>
/// The cards of all pads closest in meaning to a prompt (<see cref="IRelatedCardsPort"/>), each with the text it would add.
/// A Secret card is never offered: the search leaves it out, and the stored card is checked again here.
/// </summary>
public sealed class RelatedCardFinder(IRelatedCardsPort related, ICanvasItemRepository items, IBoardRepository boards, ICardPlainTextPort plainText)
{
    public const int MaxResults = 5;

    /// <param name="prompt">The text to compare with.</param>
    /// <param name="sent">Cards the prompt was made from: they are not offered again.</param>
    /// <param name="ct">Stops the search.</param>
    public Task<RelatedCardOffers> FindAsync(string prompt, IReadOnlySet<Guid> sent, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            // The sent cards are the closest of all, so room is made for them.
            RelatedCardsResult result = await related.FindForTextAsync(prompt, MaxResults + sent.Count, ct: ct).ConfigureAwait(false);
            if (result.State == RelatedCardsState.Unavailable)
            {
                return new RelatedCardOffers([], result.Message ?? "Related cards could not be looked up.");
            }

            var offers = new List<PromptAddition>();
            foreach (RelatedCard card in result.Cards.Where(c => !sent.Contains(c.ItemId)).Take(MaxResults))
            {
                if (await items.GetByIdAsync(card.ItemId, ct).ConfigureAwait(false) is { } stored && TextOf(stored) is { } text)
                {
                    Board? pad = await boards.GetByIdAsync(card.BoardId, ct).ConfigureAwait(false);
                    offers.Add(Offer(stored, card, text, pad?.Title));
                }
            }

            return new RelatedCardOffers(offers, offers.Count == 0 ? "No other card is close enough to this text." : null);
        }, ct);

    private static PromptAddition Offer(CanvasItem item, RelatedCard card, string text, string? pad)
    {
        string title = string.IsNullOrWhiteSpace(item.Title) ? card.Snippet : item.Title;
        return new PromptAddition(title, pad, CardPrompt.Section(item.Title, text, item.ItemType == CanvasItemType.Code, item.CodeLanguage, "### "))
        {
            ToolTip = pad is null ? $"{title}\n{card.Snippet}" : $"{title} (pad: {pad})\n{card.Snippet}"
        };
    }

    private string? TextOf(CanvasItem item)
    {
        if (item.ItemType == CanvasItemType.Secret || !CardPrompt.HasOwnText(item.ItemType))
        {
            return null;
        }

        string? text = plainText.PlainTextOf(item) ?? item.TextContent;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
