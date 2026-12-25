using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Voice;

/// <summary>
/// "Read aloud" (V10): speaks the text selected in a card, or the selected card, at once and without making an audio card.
/// The same command stops it. The voice follows the text's language, as in the narrated tour.
/// </summary>
public sealed class ReadAloudNowViewModel : ICardActionProvider
{
    private const string Feature = "Read Aloud";

    private readonly BoardViewModel _board;
    private readonly SpeechPlaybackService _player;
    private readonly IVoiceStudyReadinessPort _readiness;
    private bool _isChecking;
    private readonly INotificationCenter _notifications;
    private readonly NarratedTourViewModel? _tour;

    public ReadAloudNowViewModel(
        BoardViewModel board,
        SpeechPlaybackService player,
        IVoiceStudyReadinessPort readiness,
        INotificationCenter notifications,
        NarratedTourViewModel? tour = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _tour = tour;
        // Reentrant: the command that started the reading also stops it.
        ToggleCommand = new AsyncRelayCommand(ToggleAsync, onError: ex => _notifications.ReportCrash(Feature, ex), allowReentrancy: true);
        _board.CardActionProviders.Add(this);
    }

    public ICommand ToggleCommand { get; }

    /// <summary>Where the selected text comes from (tests replace it).</summary>
    public Func<CanvasItemViewModel?, CardTextSelection?> Selection { get; init; } = CardEditorSelection.Take;

    /// <summary>Text cards offer it under ✦ Idrak; every other card is read with the shortcut or from the palette.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element.ItemType != CanvasItemType.Text)
        {
            return;
        }

        bool reading = _player.IsReading;
        actions.Add(new ActionDescriptor(ShortcutCatalog.ReadAloud, reading ? "Stop Reading" : "Read Aloud", ToggleCommand)
        {
            Group = ActionGroups.Ai,
            Order = 49, // next to "Speak Card", which makes an audio card
            Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
            Shortcut = ShortcutCatalog.KeysOf(ShortcutCatalog.ReadAloud),
            RequiresAi = true,
            ToolTip = reading ? "Stop the voice" : "Hear the selected text now, or the whole card when nothing is selected (Idrak)"
        });
    }

    public async Task ToggleAsync()
    {
        if (_isChecking)
        {
            _isChecking = false; // pressed again before the voice was found: the reading does not start
            return;
        }

        if (_player.IsReading)
        {
            _player.Stop();
            return;
        }

        if (_tour is { IsOpen: true })
        {
            Tell("The narrated tour is open. Stop it first.");
            return;
        }

        CanvasItemViewModel? selected = _board.PrimarySelectedItem;
        CardTextSelection? selection = Selection(selected);
        if ((selection?.Card ?? selected) is not { } card)
        {
            Tell("Select some text or a card first.");
            return;
        }

        if (SpeechOf(card, selection?.Text) is not { } speech)
        {
            Tell(card.ItemType == CanvasItemType.Secret ? "Secret cards are never read aloud." : "There is nothing to read here.");
            return;
        }

        CapabilityReadiness voice;
        _isChecking = true;
        try
        {
            voice = await Task.Run(() => _readiness.Check(SpokenLanguage.IsArabic(speech.Language) ? VoiceStudyCapability.ReadAloudArabic : VoiceStudyCapability.ReadAloudEnglish));
            if (!_isChecking)
            {
                return;
            }
        }
        finally
        {
            _isChecking = false;
        }

        if (!voice.CanRun)
        {
            Tell(voice.Tooltip);
            return;
        }

        Task<AiResult<string>> reading = _player.ReadAloudAsync(speech.Text, speech.Language);
        RefreshMenu(card); // "Read Aloud" becomes "Stop Reading", and back
        AiResult<string> read;
        try
        {
            read = await reading.ConfigureAwait(true);
        }
        finally
        {
            RefreshMenu(card);
        }

        if (!read.IsSuccess)
        {
            Tell(read.Message ?? "The text could not be read aloud.", ToastSeverity.Warning);
        }
    }

    private void RefreshMenu(CanvasItemViewModel card)
    {
        if (ReferenceEquals(_board.PrimarySelectedItem, card))
        {
            _board.RefreshPopoverActions();
        }
    }

    private CardSpeech? SpeechOf(CanvasItemViewModel card, string? selected)
    {
        if (selected is null || card.ItemType == CanvasItemType.Secret)
        {
            return CardSpeechText.Build(VoiceCardSnapshots.From(card, card.BoardId));
        }

        string language = SpokenLanguage.Detect(selected);
        string text = SpeechTextNormalizer.Normalize(selected, language);
        return text.Length == 0 ? null : new CardSpeech(text, language, selected.Length);
    }

    private void Tell(string message, ToastSeverity severity = ToastSeverity.Info) =>
        _notifications.Publish(Feature, message, severity, NotificationCategory.Feature);
}
