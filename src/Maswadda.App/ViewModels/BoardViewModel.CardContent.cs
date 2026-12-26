using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>What the header of a card does with its content: Clear, after a question and as one undo step.</summary>
public sealed partial class BoardViewModel
{
    private const int LongestAskedTitle = 40;

    public async Task ClearCardAsync(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        await card.CommitTypedAsync();
        if (!card.HasContent || _dialogService is null ||
            !await _dialogService.ConfirmAsync($"Clear “{ShortTitle(card)}”?", card.ClearQuestion, "Clear", "Cancel", DialogTone.Danger))
        {
            return;
        }

        // The card may have gone, or have been taken by somebody else, while the question was open.
        if (!Items.Contains(card) || !card.HasContent)
        {
            return;
        }

        card.ClearContent(_clock.UtcNow);
        await SaveCardsAsync($"Clear “{card.Title}”", [card.Model]);
        NotifyTaskStatsChanged();
        if (card.IsSelected)
        {
            RefreshSelectionTokenBudget();
        }
    }

    private static string ShortTitle(CanvasItemViewModel card)
    {
        string title = string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Title.Trim();
        return title.Length <= LongestAskedTitle ? title : title[..LongestAskedTitle].TrimEnd() + "…";
    }
}
