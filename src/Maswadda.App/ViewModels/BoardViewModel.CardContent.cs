using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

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

    /// <summary>Shows the card in another of its modes. Its id stays, so its lines do too.</summary>
    public async Task SwitchModeAsync(CanvasItemViewModel card, CanvasItemType mode)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (mode == card.ItemType || !card.CanSwitchMode || !card.Definition.Modes.Contains(mode) || card.IsHeld)
        {
            return;
        }

        await card.CommitTypedAsync();
        if (!Items.Contains(card))
        {
            return;
        }

        bool wasPreviewed = _preview.IsOpen && ReferenceEquals(_preview.CurrentItem, card);
        CanvasItem after = card.InMode(mode, _clock.UtcNow);
        await CommitGraphEditAsync(CardGraphEdit.Of($"Show “{card.Title}” as {ElementRegistry.Default.Get(mode).ModeName}", [after]), syncView: true);
        if (wasPreviewed && Items.FirstOrDefault(i => i.Id == after.Id) is { } shown)
        {
            _preview.Open(shown);
        }

        (AppServices?.GetService(typeof(ScheduledAlertService)) as ScheduledAlertService)?.RequestCheck();
    }

    /// <summary>Puts a file, or else the picture of the clipboard, in a card that is still empty, as one undo step.</summary>
    public async Task FillWithFileAsync(CanvasItemViewModel card, string? path, byte[]? png = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        bool useVault = _settings.Current.DefaultDroppedFileStorage == StorageMode.VaultManaged;
        CanvasItem filled = png is null
            ? await _capture.WithFileAsync(CanvasItemFields.Snapshot(card.Model), path!, useVault)
            : await _capture.WithImageAsync(CanvasItemFields.Snapshot(card.Model), png);
        if (await ReplaceEmptyAsync(card, filled))
        {
            await ShrinkLargeImagesAsync([filled]);
        }
    }

    /// <summary>Saves what an empty card became, unless it is gone or was filled meanwhile.</summary>
    internal async Task<bool> ReplaceEmptyAsync(CanvasItemViewModel card, CanvasItem filled)
    {
        if (Items.FirstOrDefault(i => i.Id == filled.Id) is not { AsksForTarget: true } current || !ReferenceEquals(current, card))
        {
            return false;
        }

        return await CommitGraphEditAsync(CardGraphEdit.Of($"Add “{filled.Title}”", [filled]), syncView: true) is not null;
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
