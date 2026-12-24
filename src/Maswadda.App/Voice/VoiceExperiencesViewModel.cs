using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;

namespace Maswadda.App.Voice;

/// <summary>
/// Hosts the two voice experiences (agent M2): the narrated tour (S-B7) and the oral flashcard quiz (L4.13), their action
/// descriptors, Quick Open commands, routed-command handling and the voice-phrase entry point for M1.
/// </summary>
public sealed class VoiceExperiencesViewModel : ObservableObject, ICardActionProvider
{
    private readonly BoardViewModel _board;
    private readonly QuickPreviewViewModel? _preview;

    public VoiceExperiencesViewModel(BoardViewModel board, NarratedTourViewModel tour, FlashcardQuizViewModel quiz, QuickPreviewViewModel? preview = null, ReadAloudNowViewModel? readAloud = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _preview = preview;
        Tour = tour ?? throw new ArgumentNullException(nameof(tour));
        Quiz = quiz ?? throw new ArgumentNullException(nameof(quiz));
        ReadAloud = readAloud;
        Actions = VoiceExperienceActions.Create(this);
        _board.CardActionProviders.Add(this);
    }

    /// <summary>
    /// Card context menu: "Start narrated tour here", "Make flashcards", "Quiz me on the selected cards" (the card is
    /// selected when its menu opens, so the actions act on it or on the selection).
    /// </summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        int order = 0;
        foreach (VoiceActionDescriptor action in Actions.Where(a => a.Placement.HasFlag(VoiceActionPlacement.CardMenu)))
        {
            VoiceActionDescriptor captured = action;
            actions.Add(new ActionDescriptor(captured.Id, captured.Label, new RelayCommand(() =>
            {
                if (captured.CanExecute())
                {
                    captured.Execute();
                }
            }))
            {
                Group = ActionGroups.Ai,
                Order = 800 + order++,
                Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
                ToolTip = captured.Description
            });
        }
    }

    /// <summary>The actions voice commands can run, with their spoken phrases (M1's router matches them).</summary>
    public IEnumerable<VoiceActionCandidate> VoiceCandidates() =>
        Actions
            .Where(a => a.Placement.HasFlag(VoiceActionPlacement.VoiceCommand))
            .Select(a => new VoiceActionCandidate(a.Id, a.Label, a.VoicePhrases, a.Execute, a.CanExecute, a.Group));

    public NarratedTourViewModel Tour { get; }

    public FlashcardQuizViewModel Quiz { get; }

    /// <summary>"Read aloud" for the selected text or card (V10); null in tests that do not need it.</summary>
    public ReadAloudNowViewModel? ReadAloud { get; }

    /// <summary>Every voice-experience action (the single source for menus, Quick Open and voice commands).</summary>
    public IReadOnlyList<VoiceActionDescriptor> Actions { get; }

    public Guid? PrimarySelectedItemId => _board.PrimarySelectedItem?.Id;

    /// <summary>Quick Open command entries for the actions placed there.</summary>
    // Added to the command palette through MainViewModel.CommandEntryProviders.
    public IEnumerable<QuickOpenEntry> QuickOpenEntries() =>
        Actions
            .Where(a => a.Placement.HasFlag(VoiceActionPlacement.QuickOpen))
            .Select(a => new QuickOpenEntry(
                QuickOpenKind.Command,
                a.Group == VoiceExperienceActions.GroupTour ? "TOUR" : "QUIZ",
                a.Label,
                a.Description,
                null,
                () =>
                {
                    if (a.CanExecute())
                    {
                        a.Execute();
                    }
                }));

    /// <summary>
    /// Runs the action whose voice phrase matches <paramref name="spoken"/> ("start tour", "next", "quiz me", "اختبرني" …).
    /// Returns false when no phrase matches or the action is not available now.
    /// </summary>
    // M1's voice-command router reaches these actions through VoiceCandidates() (QuickOpenVoiceActionSource).
    public bool TryHandleVoicePhrase(string? spoken)
    {
        VoiceActionDescriptor? action = VoiceExperienceActions.MatchPhrase(Actions, spoken);
        if (action is null || !action.CanExecute())
        {
            return false;
        }

        action.Execute();
        return true;
    }

    /// <summary>Command bindings for <see cref="VoiceCommands"/>, added to the main window by <see cref="VoiceExperiencesHost"/>.</summary>
    public IReadOnlyList<CommandBinding> CreateCommandBindings() =>
    [
        new(VoiceCommands.PlayTour, (_, _) => Tour.StartForActivePad(null), (_, e) => e.CanExecute = Tour.CanStart),
        new(VoiceCommands.StartTourFromCard, (_, e) => Tour.StartForActivePad((e.Parameter as CanvasItemViewModel)?.Id ?? PrimarySelectedItemId), (_, e) => e.CanExecute = Tour.CanStart),
        new(VoiceCommands.MakeFlashcards, (_, e) => _ = Quiz.MakeFlashcardsFromSelectionAsync(e.Parameter as CanvasItemViewModel), (_, e) => e.CanExecute = e.Parameter is CanvasItemViewModel || Quiz.HasSelection),
        new(VoiceCommands.QuizCards, (_, e) =>
        {
            ClosePreview();
            _ = Quiz.OpenForSelectionAsync(e.Parameter as CanvasItemViewModel);
        }, (_, e) => e.CanExecute = e.Parameter is CanvasItemViewModel || Quiz.HasSelection),
        new(VoiceCommands.QuizPad, (_, _) => _ = Quiz.OpenAsync(StudyScopeKind.Pad), (_, e) => e.CanExecute = Quiz.HasActivePad),
        new(VoiceCommands.QuizDue, (_, _) => _ = Quiz.OpenAsync(StudyScopeKind.DueAcrossPads), (_, e) => e.CanExecute = true)
    ];

    private void ClosePreview()
    {
        if (_preview is { IsOpen: true } preview && preview.CloseCommand.CanExecute(null))
        {
            preview.CloseCommand.Execute(null);
        }
    }
}
