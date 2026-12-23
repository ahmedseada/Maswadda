namespace Maswadda.Application.Ports;

// Voice commands (S-B5) are an INPUT METHOD for the app's existing command systems, not a new palette. The spoken text
// is routed by IVoiceCommandRouter:
//   1. exact/fuzzy match over the app's action descriptors (IVoiceActionSource);
//   2. otherwise the natural-language board command planner (IVoiceCommandPlanner): preview → Run/Cancel → undoable;
//   3. otherwise Quick Open, pre-filled with the words (IVoiceQuickOpenPort), so pads, cards and commands still show.
// WAVE2-MERGE: F defines the single action model (ActionDescriptor: label, icon, shortcut, group, placement, command,
//   visibility): implement IVoiceActionSource over F's registry (label + keywords + Arabic label → Phrases,
//   descriptor.CanExecute → CanExecute) and delete App/Services/Voice/QuickOpenVoiceActionSource.cs.
// WAVE2-MERGE: B1 owns Quick Open: implement IVoiceQuickOpenPort with B1's "open with query" (grouped Pads / Cards /
//   Commands / Settings results) and drop the MainViewModel.OpenQuickOpenWithQuery stop-gap.
// WAVE2-MERGE: K2 owns the natural-language board command planner (S-D2, a Quick Open mode): register an
//   IVoiceCommandPlanner that returns K2's schema-validated plan preview; VoiceCommandPlan.RunAsync applies it as ONE
//   undoable step and Cancel discards it. Until then IsAvailable is false and step 3 runs.

/// <summary>An action the user can run by voice (built from an action descriptor).</summary>
/// <param name="Id">Stable id of the action.</param>
/// <param name="Label">The label shown in menus and Quick Open.</param>
/// <param name="Phrases">Other ways to say it (English synonyms and Arabic), matched besides the label.</param>
/// <param name="Execute">Runs the action (on the UI thread).</param>
/// <param name="CanExecute">Whether it can run now, or null for always.</param>
/// <param name="Group">Its menu group, for messages.</param>
public sealed record VoiceActionCandidate(
    string Id,
    string Label,
    IReadOnlyList<string> Phrases,
    Action Execute,
    Func<bool>? CanExecute = null,
    string? Group = null);

/// <summary>Supplies the actions voice commands can run.</summary>
public interface IVoiceActionSource
{
    IReadOnlyList<VoiceActionCandidate> GetActions();
}

/// <summary>A planned natural-language board command awaiting Run or Cancel (K2's preview).</summary>
/// <param name="Summary">One line: what will happen.</param>
/// <param name="Steps">The planned steps, for the preview.</param>
/// <param name="RunAsync">Applies the plan as one undoable step; returns a short result message.</param>
/// <param name="Cancel">Discards the plan, or null.</param>
public sealed record VoiceCommandPlan(
    string Summary,
    IReadOnlyList<string> Steps,
    Func<CancellationToken, Task<string?>> RunAsync,
    Action? Cancel = null);

/// <summary>Plans a free-form request as a board command (K2's natural-language command planner).</summary>
public interface IVoiceCommandPlanner
{
    /// <summary>False when no planner is installed or AI is off; voice commands then fall back to Quick Open.</summary>
    bool IsAvailable { get; }

    Task<AiResult<VoiceCommandPlan>> PlanAsync(string request, CancellationToken ct = default);
}

/// <summary>Opens Quick Open with a query (B1's search over pads, cards, commands and settings).</summary>
public interface IVoiceQuickOpenPort
{
    void OpenWithQuery(string query);
}

public enum VoiceCommandOutcomeKind
{
    /// <summary>An action matched and ran.</summary>
    Executed = 0,

    /// <summary>A plan, or a close-but-unsure action match, waits for "yes/run" or "no/cancel".</summary>
    NeedsConfirmation = 1,

    /// <summary>Nothing matched; Quick Open opened with the words.</summary>
    OpenedQuickOpen = 2,

    /// <summary>Nothing matched and there is nowhere to send it.</summary>
    NotUnderstood = 3,

    /// <summary>The action or plan failed, or the request was cancelled.</summary>
    Failed = 4,

    /// <summary>The user said no.</summary>
    Cancelled = 5
}

/// <summary>What a voice command did, or what it waits for.</summary>
public sealed record VoiceCommandOutcome(
    VoiceCommandOutcomeKind Kind,
    string Message,
    string Utterance,
    VoiceActionCandidate? Action = null,
    VoiceCommandPlan? Plan = null)
{
    public bool NeedsConfirmation => Kind == VoiceCommandOutcomeKind.NeedsConfirmation;
}

/// <summary>Routes spoken commands into the app's actions, the command planner, or Quick Open.</summary>
public interface IVoiceCommandRouter
{
    Task<VoiceCommandOutcome> RouteAsync(string utterance, CancellationToken ct = default);

    /// <summary>Runs (<paramref name="run"/> true) or cancels a <see cref="VoiceCommandOutcomeKind.NeedsConfirmation"/> outcome.</summary>
    Task<VoiceCommandOutcome> ConfirmAsync(VoiceCommandOutcome pending, bool run, CancellationToken ct = default);
}
