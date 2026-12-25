using System.Text;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.StagedWriting;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ClaudeCode;

/// <summary>The prompt made from cards, and what was left out of it.</summary>
/// <param name="Text">The prompt; empty when no card has text.</param>
/// <param name="Cards">Cards in the prompt.</param>
/// <param name="WithoutText">Cards left out because they hold no text.</param>
/// <param name="Secrets">Secret cards left out.</param>
public sealed record CardPrompt(string Text, int Cards, int WithoutText, int Secrets)
{
    private const string IntroStart = "From my Maswadda pad";

    /// <summary>What was left out, for the user; null when nothing was.</summary>
    public string? LeftOutText
    {
        get
        {
            var parts = new List<string>(2);
            if (Secrets > 0)
            {
                parts.Add(Secrets == 1 ? "1 secret card was left out." : $"{Secrets} secret cards were left out.");
            }

            if (WithoutText > 0)
            {
                parts.Add(WithoutText == 1 ? "1 card without text was left out." : $"{WithoutText} cards without text were left out.");
            }

            return parts.Count == 0 ? null : string.Join(' ', parts);
        }
    }

    /// <summary>
    /// The prompt for <paramref name="cards"/> in reading order: each card's title and plain text, code in fences. A frame
    /// brings its cards, each under the same rules. Variables are filled in, secret ones stay {{name}}. The text holds no control characters.
    /// </summary>
    public static CardPrompt Build(IEnumerable<CanvasItemViewModel> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var sections = new List<string>();
        int withoutText = 0;
        int secrets = 0;
        foreach (CanvasItemViewModel card in Expand(cards))
        {
            if (IsSecret(card))
            {
                secrets++;
            }
            else if (TextOf(card) is { } text)
            {
                sections.Add(Section(card, text));
            }
            else if (card is not FrameElementViewModel frame || frame.GetMembers().Count == 0)
            {
                withoutText++;
            }
        }

        // The first line is ours: Claude Code reads a leading "!", "/" or "#" as a command, and card text can start with one.
        string prompt = sections.Count == 0
            ? string.Empty
            : $"{IntroStart} ({(sections.Count == 1 ? "1 card" : $"{sections.Count} cards")}):\n\n" + string.Join("\n\n", sections);
        return new CardPrompt(ClaudeReviewPrompt.ToPasteText(prompt), sections.Count, withoutText, secrets);
    }

    /// <summary>
    /// The prompt for one task of a task list: the list's title, the task with its done mark, and its sub-tasks. Null when
    /// the task has no text.
    /// </summary>
    public static CardPrompt? BuildForTask(StructuredListElementViewModel list, ListRowViewModel task)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(task);
        string text = string.IsNullOrWhiteSpace(task.Text) ? string.Empty : list.Filled(list.ToPlainText(task));
        return text.Length == 0
            ? null
            : new CardPrompt(ClaudeReviewPrompt.ToPasteText($"{IntroStart} (1 task):\n\n{Section(list, text)}"), Cards: 1, WithoutText: 0, Secrets: 0);
    }

    /// <summary>True when at least one of the cards can go into a prompt.</summary>
    public static bool HasText(IEnumerable<CanvasItemViewModel> cards) =>
        Expand(cards).Any(c => !IsSecret(c) && TextOf(c) is not null);

    /// <summary>The ids of the cards, with those inside frames.</summary>
    public static IReadOnlySet<Guid> IdsOf(IEnumerable<CanvasItemViewModel> cards) => Expand(cards).Select(c => c.Id).ToHashSet();

    /// <summary>False for cards whose plain text only describes the picture or the link to a pad.</summary>
    internal static bool HasOwnText(CanvasItemType type) =>
        type is not (CanvasItemType.Ink or CanvasItemType.BoardPortal or CanvasItemType.Gif or CanvasItemType.Sticker or CanvasItemType.VideoSticker);

    /// <summary>The prompt without its first line, to tell the cards' own writing direction.</summary>
    public static string WithoutIntro(string prompt)
    {
        int end = prompt.StartsWith(IntroStart, StringComparison.Ordinal) ? prompt.IndexOf('\n', StringComparison.Ordinal) : -1;
        return end < 0 ? prompt : prompt[end..];
    }

    // Secret cards opt out through a null AI text, as for every other feature that hands card text on.
    private static bool IsSecret(CanvasItemViewModel card) => card.ItemType == CanvasItemType.Secret || card.AiContextText is null;

    private static string? TextOf(CanvasItemViewModel card)
    {
        string? text = card switch
        {
            FrameElementViewModel frame => frame.Filled(frame.FrameDescription), // its cards are listed on their own
            _ => HasOwnText(card.ItemType) ? card.ToFilledPlainText() : null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string Section(CanvasItemViewModel card, string text) =>
        Section(card.Filled(card.Title), text, card is CodeElementViewModel, (card as CodeElementViewModel)?.EffectiveCodeLanguage, "## ");

    /// <summary>One card in a prompt: its title as a heading, then its text, code in a fence.</summary>
    internal static string Section(string? cardTitle, string text, bool isCode, string? language, string heading)
    {
        var section = new StringBuilder();
        string title = ClaudeReviewPrompt.ToSingleLine(cardTitle ?? string.Empty);
        string body = isCode ? CodeTaskMarkdown.Fence(text, language) : text.Trim('\r', '\n').TrimEnd();
        if (title.Length > 0)
        {
            section.Append(heading).Append(title);
        }

        if (body != title)
        {
            section.Append(title.Length > 0 ? "\n\n" : string.Empty).Append(body);
        }

        return section.ToString();
    }

    private static List<CanvasItemViewModel> Expand(IEnumerable<CanvasItemViewModel> cards)
    {
        var all = new List<CanvasItemViewModel>();
        var seen = new HashSet<Guid>();
        void Add(IEnumerable<CanvasItemViewModel> level)
        {
            foreach (CanvasItemViewModel card in level.OrderBy(c => c.Y).ThenBy(c => c.X))
            {
                if (seen.Add(card.Id))
                {
                    all.Add(card);
                    if (card is FrameElementViewModel frame)
                    {
                        Add(frame.GetMembers());
                    }
                }
            }
        }

        Add(cards);
        return all;
    }
}
