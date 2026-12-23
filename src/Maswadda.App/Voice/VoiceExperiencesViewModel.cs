using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Study;

namespace Maswadda.App.Voice;

/// <summary>
/// Hosts the two voice experiences (agent M2): the narrated tour (S-B7) and the oral flashcard quiz (L4.13), their action
/// descriptors, Quick Open commands, routed-command handling and the voice-phrase entry point for M1.
/// </summary>
public sealed class VoiceExperiencesViewModel : ObservableObject
{
    private readonly BoardViewModel _board;
    private readonly QuickPreviewViewModel? _preview;

    public VoiceExperiencesViewModel(BoardViewModel board, NarratedTourViewModel tour, FlashcardQuizViewModel quiz, QuickPreviewViewModel? preview = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _preview = preview;
        Tour = tour ?? throw new ArgumentNullException(nameof(tour));
        Quiz = quiz ?? throw new ArgumentNullException(nameof(quiz));
        Actions = VoiceExperienceActions.Create(this);
    }

    public NarratedTourViewModel Tour { get; }

    public FlashcardQuizViewModel Quiz { get; }

    /// <summary>Every voice-experience action (the single source for menus, Quick Open and voice commands).</summary>
    public IReadOnlyList<VoiceActionDescriptor> Actions { get; }

    public Guid? PrimarySelectedItemId => _board.PrimarySelectedItem?.Id;

    /// <summary>Quick Open command entries for the actions placed there.</summary>
    // WAVE2-MERGE: B1's Quick Open should read these from F's action registry once the descriptors are mapped there.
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
    // WAVE2-MERGE: M1's voice-command router calls this before falling back to Quick Open / K2's planner.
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
