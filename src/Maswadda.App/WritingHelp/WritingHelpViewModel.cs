using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;

namespace Maswadda.App.WritingHelp;

/// <summary>
/// "Correct My Writing" (W10) and "Explain More Simply" (L5) of a text card, under ✦ Idrak. Nothing is written before the
/// user accepts it.
/// </summary>
public sealed class WritingHelpViewModel : ICardActionProvider
{
    public const string CorrectId = "ai.correct";
    public const string ExplainId = "ai.explainSimply";
    private const string Explain = "Explain More Simply";
    private const string Correct = "Correct My Writing";

    private readonly BoardViewModel _board;
    private readonly IWritingHelpPort _writing;
    private readonly IDialogService _dialogs;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly IDateTimeProvider _clock;

    public WritingHelpViewModel(BoardViewModel board, IWritingHelpPort writing, IDialogService dialogs, IUiDeliveryBus bus, INotificationCenter notifications, IDateTimeProvider clock)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _writing = writing ?? throw new ArgumentNullException(nameof(writing));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        CorrectCommand = new AsyncRelayCommand(CorrectAsync, onError: ex => _notifications.ReportCrash(Correct, ex));
        ExplainCommand = new AsyncRelayCommand(ExplainAsync, onError: ex => _notifications.ReportCrash(Explain, ex));
        _board.CardActionProviders.Add(this);
    }

    public ICommand CorrectCommand { get; }

    public ICommand ExplainCommand { get; }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element.ItemType != CanvasItemType.Text)
        {
            return;
        }

        Add(CorrectId, Correct, CorrectCommand, 32, "Fix the spelling and grammar in the text's own language. You see every change before it is applied (Idrak)");
        Add(ExplainId, Explain, ExplainCommand, 42, "Explain the text in simpler words with an example, as a linked card (Idrak)");

        void Add(string id, string label, ICommand command, int order, string toolTip) =>
            actions.Add(new ActionDescriptor(id, label, command)
            {
                Group = ActionGroups.Ai,
                Order = order,
                Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
                RequiresAi = true,
                ToolTip = toolTip
            });
    }

    public async Task CorrectAsync()
    {
        if (await TextCardAsync(Correct).ConfigureAwait(true) is not { } card)
        {
            return;
        }

        string before = card.TextContent!;
        AiResult<string> result = await _board.AnswerPreviews.RunAsync(Correct, (preview, ct) => _writing.CorrectAsync(before, preview, ct)).ConfigureAwait(false);
        await _bus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                _board.ReportAiFailure(Correct, result);
                return;
            }

            string after = result.Value!.Trim();
            if (TextDiffEngine.Compare(before.Trim(), after).AreEqual)
            {
                Tell($"The model found nothing to correct in “{card.Title}”.");
                return;
            }

            if (!Unchanged() || !await _dialogs.ConfirmTextChangeAsync(
                    $"{Correct}: check the changes",
                    $"“{card.Title}”: red is your text, green is the correction. The model can be wrong.",
                    before.Trim(),
                    after,
                    "Apply",
                    "Discard").ConfigureAwait(true) || !Unchanged())
            {
                return;
            }

            card.Model.UpdateText(before.Contains("\r\n", StringComparison.Ordinal) ? after.ReplaceLineEndings("\r\n") : after, _clock.UtcNow);
            card.RefreshFromModel();
            await _board.SaveCardsAsync($"Correct “{card.Title}”", [card.Model]).ConfigureAwait(true); // one undo step
            _board.RefreshSelectionTokenBudget();
        }).ConfigureAwait(false);

        bool Unchanged()
        {
            if (_board.Items.Contains(card) && card.TextContent == before)
            {
                return true;
            }

            Tell("The card changed or its pad was closed meanwhile, so nothing was corrected.");
            return false;
        }

        void Tell(string message) => _notifications.Publish(Correct, message, ToastSeverity.Info, NotificationCategory.Feature);
    }

    public async Task ExplainAsync()
    {
        if (await TextCardAsync(Explain).ConfigureAwait(true) is not { } card)
        {
            return;
        }

        string text = card.TextContent!;
        AiResult<string> result = await _board.AnswerPreviews.RunAsync(Explain, (preview, ct) => _writing.ExplainSimplyAsync(text, preview, ct)).ConfigureAwait(false);
        await _bus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                _board.ReportAiFailure(Explain, result);
                return;
            }

            string explanation = result.Value!.Trim();
            if (!await _board.ReviewAiResultAsync(Explain, card.Title, explanation).ConfigureAwait(true))
            {
                return;
            }

            if (!_board.Items.Contains(card))
            {
                _notifications.Publish(Explain, "The card is no longer on the open pad, so no card was added.", ToastSeverity.Info, NotificationCategory.Feature);
                return;
            }

            await _board.AddLinkedTextCardAsync(card, $"{(ScriptDriftGuard.IsPrimarilyArabic(text) ? "ببساطة" : "Simply")}: {card.Title}", explanation, $"Explain “{card.Title}”").ConfigureAwait(true);
        }).ConfigureAwait(false);
    }

    /// <summary>The selected text card with its open edits saved, or null after telling the user why there is none.</summary>
    private async Task<CanvasItemViewModel?> TextCardAsync(string feature)
    {
        if (!_board.EnsureAiEnabled() || _board.PrimarySelectedItem is not { ItemType: CanvasItemType.Text } card)
        {
            return null;
        }

        await _board.CommitAllEditsAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(card.TextContent))
        {
            _notifications.Publish(feature, "The card has no text yet.", ToastSeverity.Info, NotificationCategory.Feature);
            return null;
        }

        return card;
    }
}
