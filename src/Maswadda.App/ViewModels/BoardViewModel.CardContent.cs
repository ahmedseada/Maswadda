using System.Windows.Input;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>What the header of a card does with its content: Clear, after a question, and Format. Each is one undo step.</summary>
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

    /// <summary>The shortcut's command: formats the card that is typed in or selected.</summary>
    public ICommand FormatSelectedCommand => _formatSelectedCommand ??= new AsyncRelayCommand(
        () => PrimarySelectedItem is { } card ? FormatCardAsync(card) : Task.CompletedTask,
        onError: ex => _notifications.ReportCrash("Format Card", ex));

    private ICommand? _formatSelectedCommand;

    public async Task FormatCardAsync(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!card.CanFormat || card.IsHeld)
        {
            return;
        }

        await card.CommitTypedAsync();
        string before = card.Model.TextContent ?? string.Empty;
        TidyResult result = await card.TryFormatAsync();
        if (result.Text is null)
        {
            _notifications.Publish("Nothing was changed", result.Note ?? "The content could not be read.", ToastSeverity.Warning);
            return;
        }

        if (result.Text == before)
        {
            _notifications.Publish("Nothing to tidy up", result.Note ?? $"“{ShortTitle(card)}” is tidy already.", ToastSeverity.Info);
            return;
        }

        // The card may have gone, or changed, while a long text was laid out.
        if (!Items.Contains(card) || card.IsHeld || (card.Model.TextContent ?? string.Empty) != before)
        {
            return;
        }

        card.ApplyFormat(result.Text, _clock.UtcNow);
        await SaveCardsAsync($"Format “{card.Title}”", [card.Model]);
        if (result.Note is { } note)
        {
            _notifications.Publish("Tidied up", note, ToastSeverity.Info);
        }
    }

    private static string ShortTitle(CanvasItemViewModel card)
    {
        string title = string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Title.Trim();
        return title.Length <= LongestAskedTitle ? title : title[..LongestAskedTitle].TrimEnd() + "…";
    }
}
