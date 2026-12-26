using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// Routes a spoken command (see <see cref="IVoiceCommandRouter"/>): a sure action match runs at once; otherwise the
/// command planner previews a plan; otherwise a close action match is offered as "Did you mean …?"; otherwise Quick Open
/// opens with the words. "Open …" / "افتح …" requests that match no action go straight to Quick Open.
/// </summary>
public sealed class VoiceCommandRouter : IVoiceCommandRouter
{
    private static readonly string[] OpenPrefixes = ["open", "go to", "jump to", "find", "search for", "search", "افتح", "اذهب الي", "روح الي", "ابحث عن", "ابحث"];

    private readonly IVoiceActionSource _actions;
    private readonly IVoiceCommandPlanner? _planner;
    private readonly IVoiceQuickOpenPort? _quickOpen;
    private readonly ILogger<VoiceCommandRouter> _logger;

    public VoiceCommandRouter(
        IVoiceActionSource actions,
        ILogger<VoiceCommandRouter> logger,
        IVoiceCommandPlanner? planner = null,
        IVoiceQuickOpenPort? quickOpen = null)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _planner = planner;
        _quickOpen = quickOpen;
    }

    /// <inheritdoc />
    public async Task<VoiceCommandOutcome> RouteAsync(string utterance, CancellationToken ct = default)
    {
        string spoken = (utterance ?? string.Empty).Trim();
        if (VoiceActionMatcher.Keywords(spoken).Length == 0)
        {
            return new VoiceCommandOutcome(VoiceCommandOutcomeKind.NotUnderstood, "No command was heard.", spoken);
        }

        IReadOnlyList<VoiceActionCandidate> actions = _actions.GetActions()
            .Where(a => a.CanExecute?.Invoke() ?? true)
            .ToList();
        IReadOnlyList<VoiceActionMatch> ranked = VoiceActionMatcher.Rank(spoken, actions);
        VoiceActionMatch? best = ranked.Count > 0 ? ranked[0] : null;
        // An exact phrase beats every fuzzy one; fuzzy matches need a clear lead over the runner-up.
        bool unambiguous = best is not null
            && (ranked.Count < 2 || ranked[1].Score < best.Score - 0.05 || (best.Score >= 1 && ranked[1].Score < 1));

        if (best is { Score: >= VoiceActionMatcher.RunThreshold } && unambiguous)
        {
            return Execute(best.Action, spoken);
        }

        if (_planner is { IsAvailable: true } && !IsOpenRequest(spoken, out _))
        {
            // Goes on where it was called: Quick Open, below, is opened on the UI thread.
            AiResult<VoiceCommandPlan> plan = await _planner.PlanAsync(spoken, ct);
            if (plan.IsSuccess)
            {
                return new VoiceCommandOutcome(
                    VoiceCommandOutcomeKind.NeedsConfirmation,
                    plan.Value!.Summary,
                    spoken,
                    Plan: plan.Value);
            }

            _logger.LogInformation("The command planner could not plan \"{Utterance}\": {Reason}", spoken, plan.Message);
        }

        if (best is { Score: >= VoiceActionMatcher.SuggestThreshold })
        {
            return new VoiceCommandOutcome(
                VoiceCommandOutcomeKind.NeedsConfirmation,
                $"Did you mean \"{best.Action.Label}\"?",
                spoken,
                Action: best.Action);
        }

        if (_quickOpen is not null)
        {
            string query = IsOpenRequest(spoken, out string rest) ? rest : spoken;
            _quickOpen.OpenWithQuery(query);
            return new VoiceCommandOutcome(
                VoiceCommandOutcomeKind.OpenedQuickOpen,
                $"No command matched; Quick Open shows results for \"{query}\".",
                spoken);
        }

        return new VoiceCommandOutcome(VoiceCommandOutcomeKind.NotUnderstood, $"No command matched \"{spoken}\".", spoken);
    }

    /// <inheritdoc />
    public async Task<VoiceCommandOutcome> ConfirmAsync(VoiceCommandOutcome pending, bool run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (!pending.NeedsConfirmation)
        {
            return pending;
        }

        if (!run)
        {
            pending.Plan?.Cancel?.Invoke();
            return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Cancelled, "Cancelled; nothing was changed.", pending.Utterance);
        }

        if (pending.Action is { } action)
        {
            return Execute(action, pending.Utterance);
        }

        if (pending.Plan is { } plan)
        {
            try
            {
                string? result = await plan.RunAsync(ct).ConfigureAwait(false);
                return new VoiceCommandOutcome(
                    VoiceCommandOutcomeKind.Executed,
                    string.IsNullOrWhiteSpace(result) ? $"Done: {plan.Summary} (Ctrl+Z undoes it)." : result,
                    pending.Utterance,
                    Plan: plan);
            }
            catch (OperationCanceledException)
            {
                return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Failed, "The command was cancelled.", pending.Utterance);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Voice command plan failed.");
                return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Failed, $"The command failed: {ex.Message}", pending.Utterance);
            }
        }

        return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Failed, "There is nothing to run.", pending.Utterance);
    }

    private VoiceCommandOutcome Execute(VoiceActionCandidate action, string spoken)
    {
        try
        {
            action.Execute();
            return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Executed, action.Label, spoken, Action: action);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Voice command {Action} failed.", action.Id);
            return new VoiceCommandOutcome(VoiceCommandOutcomeKind.Failed, $"\"{action.Label}\" failed: {ex.Message}", spoken, Action: action);
        }
    }

    /// <summary>True for "open X" / "go to X" / "افتح X"; <paramref name="rest"/> is X.</summary>
    public static bool IsOpenRequest(string spoken, out string rest)
    {
        string normalized = VoiceTextNormalizer.Normalize(spoken);
        foreach (string prefix in OpenPrefixes)
        {
            if (normalized.StartsWith(prefix + " ", StringComparison.Ordinal))
            {
                rest = normalized[(prefix.Length + 1)..].Trim();
                return rest.Length > 0;
            }
        }

        rest = spoken;
        return false;
    }
}
