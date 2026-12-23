using System.Windows.Input;
using Maswadda.Application.Study;

namespace Maswadda.App.Voice;

/// <summary>Routed commands of the voice experiences; menus and buttons anywhere in the window raise them, <see cref="VoiceExperiencesHost"/> handles them.</summary>
public static class VoiceCommands
{
    /// <summary>Play a narrated tour of the current pad.</summary>
    public static readonly RoutedUICommand PlayTour = new("Play narrated tour", nameof(PlayTour), typeof(VoiceCommands));

    /// <summary>Play the tour starting at the card given as parameter.</summary>
    public static readonly RoutedUICommand StartTourFromCard = new("Start narrated tour here", nameof(StartTourFromCard), typeof(VoiceCommands));

    /// <summary>Make flashcards from the card given as parameter, or from the selection.</summary>
    public static readonly RoutedUICommand MakeFlashcards = new("Make flashcards", nameof(MakeFlashcards), typeof(VoiceCommands));

    /// <summary>Quiz the card given as parameter (or the selection).</summary>
    public static readonly RoutedUICommand QuizCards = new("Quiz me on this card", nameof(QuizCards), typeof(VoiceCommands));

    /// <summary>Quiz every flashcard of the current pad.</summary>
    public static readonly RoutedUICommand QuizPad = new("Quiz this pad", nameof(QuizPad), typeof(VoiceCommands));

    /// <summary>Quiz the cards due today across every pad.</summary>
    public static readonly RoutedUICommand QuizDue = new("Quiz due cards across pads", nameof(QuizDue), typeof(VoiceCommands));
}

/// <summary>Where an action appears.</summary>
[Flags]
public enum VoiceActionPlacement
{
    None = 0,
    PadMenu = 1,
    CardMenu = 2,
    SelectionMenu = 4,
    Popup = 8,
    QuickOpen = 16,
    TourBar = 32,
    VoiceCommand = 64
}

/// <summary>One voice-experience action: label, where it appears, the phrases that trigger it by voice, and what it runs.</summary>
/// <param name="Id">Stable id ("voice.tour.play").</param>
/// <param name="Label">Menu / Quick Open label.</param>
/// <param name="Description">Tooltip and Quick Open subtitle.</param>
/// <param name="Group">Menu group.</param>
/// <param name="Placement">Where it appears.</param>
/// <param name="VoicePhrases">Spoken triggers (English and Arabic) for M1's voice commands.</param>
/// <param name="Command">The routed command (null for tour-bar transport actions, which run <see cref="Execute"/>).</param>
/// <param name="Execute">What it does when picked from Quick Open or by voice.</param>
/// <param name="CanExecute">Whether it is available now.</param>
public sealed record VoiceActionDescriptor(
    string Id,
    string Label,
    string Description,
    string Group,
    VoiceActionPlacement Placement,
    IReadOnlyList<string> VoicePhrases,
    RoutedUICommand? Command,
    Action Execute,
    Func<bool> CanExecute);

/// <summary>
/// The voice experiences' action descriptors (S-B7 tour, L4.13 quiz). They feed Quick Open now and are the single
/// source for the pad menu, card/selection menus, the popup and M1's voice commands.
/// </summary>
// WAVE2-MERGE: F defines the ONE action descriptor (label, icon, shortcut, group, placement, command, visibility) that
// feeds the popover, context menus, toolbar, command palette and Quick Open. Map these records onto it and register
// them there; until then MainViewModel adds them to Quick Open and the card menu / popup raise VoiceCommands directly.
//   ▸ B2: Tier-2 toolbar "Pad ▾" → "Play narrated tour" (VoiceCommands.PlayTour); "Export ▾" → "Audio tour…"
//     (NarratedTourViewModel.ExportAudioCommand).
//   ▸ B1: card / selection context menu → "Make flashcards", "Quiz me on this card", "Start narrated tour here"
//     (already added to the card menu in SpatialCanvasControl.xaml); keyboard shortcuts if wanted.
//   ▸ C / F: popup (QuickPreviewDrawer) header → "Quiz" (VoiceCommands.QuizCards with the previewed card).
//   ▸ M1: route recognised phrases through VoiceExperiencesViewModel.TryHandleVoicePhrase (see VoicePhrases below).
public static class VoiceExperienceActions
{
    public const string GroupTour = "Narrated tour";
    public const string GroupStudy = "Flashcards";

    public static IReadOnlyList<VoiceActionDescriptor> Create(VoiceExperiencesViewModel voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        NarratedTourViewModel tour = voice.Tour;
        FlashcardQuizViewModel quiz = voice.Quiz;

        return
        [
            new("voice.tour.play", "Play narrated tour", "Read this pad aloud card by card, panning to each card (frames → contents → top-to-bottom)", GroupTour,
                VoiceActionPlacement.PadMenu | VoiceActionPlacement.QuickOpen | VoiceActionPlacement.VoiceCommand,
                ["start tour", "play tour", "narrate this pad", "read the pad", "ابدأ الجولة", "اقرأ اللوحة"],
                VoiceCommands.PlayTour, () => tour.StartForActivePad(null), () => tour.CanStart),
            new("voice.tour.fromCard", "Start narrated tour here", "Play the tour from the selected card onwards", GroupTour,
                VoiceActionPlacement.CardMenu,
                ["start tour here", "ابدأ الجولة من هنا"],
                VoiceCommands.StartTourFromCard, () => tour.StartForActivePad(voice.PrimarySelectedItemId), () => tour.CanStart),
            new("voice.tour.pause", "Pause / resume tour", "Pause or resume the narrated tour", GroupTour,
                VoiceActionPlacement.TourBar | VoiceActionPlacement.VoiceCommand,
                ["pause", "resume", "continue", "توقف", "أكمل"],
                null, () => tour.PlayPauseCommand.Execute(null), () => tour.IsOpen),
            new("voice.tour.next", "Next card", "Skip to the next card of the tour", GroupTour,
                VoiceActionPlacement.TourBar | VoiceActionPlacement.VoiceCommand,
                ["next", "next card", "التالي"],
                null, () => tour.NextCommand.Execute(null), () => tour.IsOpen),
            new("voice.tour.previous", "Previous card", "Go back to the previous card of the tour", GroupTour,
                VoiceActionPlacement.TourBar | VoiceActionPlacement.VoiceCommand,
                ["previous", "back", "go back", "السابق"],
                null, () => tour.PreviousCommand.Execute(null), () => tour.IsOpen),
            new("voice.tour.stop", "Stop tour", "Stop the narrated tour and return to the starting view", GroupTour,
                VoiceActionPlacement.TourBar | VoiceActionPlacement.VoiceCommand,
                ["stop tour", "stop", "أوقف الجولة"],
                null, () => tour.StopCommand.Execute(null), () => tour.IsOpen),
            new("voice.tour.export", "Export narrated tour as audio", "Save the whole tour as one MP3 or WAV with chapters, plus WebVTT chapters and subtitles", GroupTour,
                VoiceActionPlacement.PadMenu | VoiceActionPlacement.QuickOpen,
                ["export tour", "صدّر الجولة"],
                null, () => tour.ExportAudioCommand.Execute(null), () => tour.CanStart),
            new("voice.study.make", "Make flashcards", "Turn the selected cards' Q/A lines, term — definition rows, tables and outlines into flashcards", GroupStudy,
                VoiceActionPlacement.CardMenu | VoiceActionPlacement.SelectionMenu | VoiceActionPlacement.QuickOpen | VoiceActionPlacement.VoiceCommand,
                ["make flashcards", "create flashcards", "اصنع بطاقات"],
                VoiceCommands.MakeFlashcards, () => _ = quiz.MakeFlashcardsFromSelectionAsync(null), () => quiz.HasSelection),
            new("voice.study.quizCards", "Quiz me on the selected cards", "Oral quiz on the selected cards (or the previewed card)", GroupStudy,
                VoiceActionPlacement.CardMenu | VoiceActionPlacement.SelectionMenu | VoiceActionPlacement.Popup | VoiceActionPlacement.QuickOpen,
                ["quiz me on this", "اختبرني في هذه"],
                VoiceCommands.QuizCards, () => _ = quiz.OpenForSelectionAsync(null), () => quiz.HasSelection),
            new("voice.study.quizPad", "Quiz this pad", "Oral flashcard quiz over this pad, due cards first (spaced repetition)", GroupStudy,
                VoiceActionPlacement.PadMenu | VoiceActionPlacement.QuickOpen | VoiceActionPlacement.VoiceCommand,
                ["quiz me", "quiz this pad", "study", "اختبرني", "راجع"],
                VoiceCommands.QuizPad, () => _ = quiz.OpenAsync(StudyScopeKind.Pad), () => quiz.HasActivePad),
            new("voice.study.quizDue", "Quiz due cards across pads", "Review every flashcard due today, from all pads", GroupStudy,
                VoiceActionPlacement.QuickOpen | VoiceActionPlacement.VoiceCommand,
                ["quiz due cards", "review due cards", "راجع المستحق"],
                VoiceCommands.QuizDue, () => _ = quiz.OpenAsync(StudyScopeKind.DueAcrossPads), () => true)
        ];
    }

    /// <summary>The action whose phrase matches <paramref name="spoken"/> (case, punctuation and Arabic letter forms ignored), or null.</summary>
    public static VoiceActionDescriptor? MatchPhrase(IReadOnlyList<VoiceActionDescriptor> actions, string? spoken)
    {
        ArgumentNullException.ThrowIfNull(actions);
        string said = StudyText.Normalize(spoken);
        if (said.Length == 0)
        {
            return null;
        }

        return actions
            .Where(a => a.Placement.HasFlag(VoiceActionPlacement.VoiceCommand))
            .SelectMany(a => a.VoicePhrases.Select(p => (Action: a, Phrase: StudyText.Normalize(p))))
            .Where(x => said == x.Phrase || said.StartsWith(x.Phrase + " ", StringComparison.Ordinal) || said.EndsWith(" " + x.Phrase, StringComparison.Ordinal))
            .OrderByDescending(x => x.Phrase.Length)
            .Select(x => x.Action)
            .FirstOrDefault();
    }
}
