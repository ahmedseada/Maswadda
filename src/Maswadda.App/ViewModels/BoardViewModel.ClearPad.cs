using System.Windows.Input;
using Maswadda.App.Services;

namespace Maswadda.App.ViewModels;

/// <summary>Clear pad: takes every card off the pad after a question, as one undo step.</summary>
public sealed partial class BoardViewModel
{
    private AsyncRelayCommand? _clearPadCommand;

    public ICommand ClearPadCommand
    {
        get
        {
            if (_clearPadCommand is null)
            {
                _clearPadCommand = new AsyncRelayCommand(ClearPadAsync, () => Items.Count > 0 && !IsGuestPad, ex => ReportFault("Clear Pad", ex));
                Items.CollectionChanged += (_, _) => _clearPadCommand.NotifyCanExecuteChanged();
            }

            return _clearPadCommand;
        }
    }

    private async Task ClearPadAsync()
    {
        if (ActiveBoard is not { } pad || IsGuestPad || _dialogService is null)
        {
            return;
        }

        await CommitAllEditsAsync();
        List<CanvasItemViewModel> cards = [.. Items];
        string ending = string.Concat(cards.Select(c => c.EndsWhenDeleted).OfType<string>().Select(e => "\n\n" + e));
        string count = cards.Count == 1 ? "The card" : $"All {cards.Count:N0} cards";
        if (cards.Count == 0 || !await _dialogService.ConfirmAsync(
                $"Clear “{pad.Title}”?",
                $"{count} and their lines are removed. The pad stays. Undo (Ctrl+Z) brings them back while Maswadda is open.{ending}",
                "Clear Pad", "Cancel", DialogTone.Danger))
        {
            return;
        }

        // While the question was open, another pad can have been opened and cards can have come or gone: only those it counted go.
        cards.RemoveAll(c => !Items.Contains(c));
        if (ActiveBoard?.Id == pad.Id && cards.Count > 0)
        {
            await DeleteCardsAsync(cards, "Clear the pad");
        }
    }
}
