using System.Text;
using System.Windows;
using Maswadda.App.StagedWriting;
using Maswadda.App.ViewModels;
using Maswadda.Application.Services;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.ClaudeCode;

/// <summary>Something the user can tick to add to the prompt: a project file (its path only) or a related card (its text).</summary>
/// <param name="title">What the list shows: the file's name, or the card's title.</param>
/// <param name="detail">A short hint beside it, or null.</param>
/// <param name="text">What goes into the prompt.</param>
public sealed class PromptAddition(string title, string? detail, string text) : ObservableObject
{
    private bool _isTicked;
    private bool _isLeftOut;

    public string Title { get; } = title;

    public string? Detail { get; } = detail;

    public string Text { get; } = text;

    /// <summary>The row in full.</summary>
    public string ToolTip { get; init; } = title;

    public FlowDirection TitleDirection => DirectionOf(Title);

    /// <summary>Off at first: nothing is sent that the user did not pick.</summary>
    public bool IsTicked { get => _isTicked; set => SetProperty(ref _isTicked, value); }

    /// <summary>Ticked, but the prompt has no room for it.</summary>
    public bool IsLeftOut { get => _isLeftOut; internal set => SetProperty(ref _isLeftOut, value); }

    internal static FlowDirection DirectionOf(string text) =>
        ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>The text added under the user's prompt: the ticked files, then the ticked cards, each whole or not at all.</summary>
public static class PromptAdditions
{
    public const string FilesHeading = "## Files that may matter";
    public const string CardsHeading = "## Related cards from my pads, for context";

    /// <summary>
    /// The additions that fit after <paramref name="prompt"/> within <paramref name="maxBytes"/>, in list order; the ticked
    /// ones that do not fit are marked <see cref="PromptAddition.IsLeftOut"/>. Empty when nothing is added.
    /// </summary>
    public static string Compose(string prompt, IReadOnlyList<PromptAddition> files, IReadOnlyList<PromptAddition> cards, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(cards);
        var addedFiles = new List<string>();
        var addedCards = new List<string>();
        int promptBytes = Encoding.UTF8.GetByteCount(ClaudeReviewPrompt.ToPasteText(prompt));

        void Add(IReadOnlyList<PromptAddition> additions, List<string> added)
        {
            foreach (PromptAddition addition in additions)
            {
                bool leftOut = false;
                if (addition.IsTicked)
                {
                    added.Add(addition.Text);
                    leftOut = promptBytes + Separator.Length + Encoding.UTF8.GetByteCount(Text(addedFiles, addedCards)) > maxBytes;
                    if (leftOut)
                    {
                        added.RemoveAt(added.Count - 1);
                    }
                }

                addition.IsLeftOut = leftOut;
            }
        }

        Add(files, addedFiles);
        Add(cards, addedCards);
        return Text(addedFiles, addedCards);
    }

    /// <summary>The prompt as it is sent.</summary>
    public static string Join(string prompt, string additions) => additions.Length == 0 ? prompt : prompt.TrimEnd() + Separator + additions;

    private const string Separator = "\n\n";

    private static string Text(List<string> files, List<string> cards)
    {
        var blocks = new List<string>(2);
        if (files.Count > 0)
        {
            blocks.Add(FilesHeading + Separator + string.Join('\n', files.Select(f => "- " + f)));
        }

        if (cards.Count > 0)
        {
            blocks.Add(CardsHeading + Separator + string.Join(Separator, cards));
        }

        return ClaudeReviewPrompt.ToPasteText(string.Join(Separator, blocks));
    }
}
