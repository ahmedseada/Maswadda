using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.App.Actions;

/// <summary>
/// "Can this AI action run on this machine?" for action descriptors (rule 5). Maps AI action ids to the feature catalog
/// and, from a readiness snapshot computed OFF the UI thread, disables an action that cannot run and puts the reason and
/// the fix (the missing model and its size) in its tooltip.
/// </summary>
/// <remarks>
/// Nothing is scanned at start-up: the first menu that shows an AI action asks for the snapshot, and later menus use it.
/// It is refreshed when settings, models or the tier change. Until it is ready, actions stay enabled and the AI port
/// itself reports the same message when the action runs.
/// </remarks>
public sealed class AiActionReadiness : IDisposable
{
    private static readonly IReadOnlyDictionary<string, AiFeatureId> FeatureByAction = new Dictionary<string, AiFeatureId>(StringComparer.Ordinal)
    {
        ["ai.translate"] = AiFeatureId.Translate,
        ["ai.autoTitle"] = AiFeatureId.AutoTitle,
        ["ai.rewrite"] = AiFeatureId.Rewrite,
        [WritingHelp.WritingHelpViewModel.CorrectId] = AiFeatureId.CorrectWriting,
        [WritingHelp.WritingHelpViewModel.ExplainId] = AiFeatureId.ExplainSimply,
        ["ai.suggestBullets"] = AiFeatureId.SuggestBullets,
        ["ai.summarize"] = AiFeatureId.Summarize,
        ["ai.speak"] = AiFeatureId.TextToSpeech,
        [ShortcutCatalog.ReadAloud] = AiFeatureId.TextToSpeech,
        ["ai.fim"] = AiFeatureId.CodeCompletion,
        ["ai.branch"] = AiFeatureId.BranchReply,
        ["ai.ocr"] = AiFeatureId.ImageOcr,
        ["audio.transcribe"] = AiFeatureId.Transcribe,
        [AskText.AskTextViewModel.ReadPdfAction] = AiFeatureId.PdfText,
        [AskText.AskTextViewModel.AskPdfAction] = AiFeatureId.AskPdf,
        [AskText.AskTextViewModel.SummarizePageAction] = AiFeatureId.Summarize,
        [AskText.AskTextViewModel.AskPageAction] = AiFeatureId.AskPage,
        [AskText.AskTextViewModel.AskFolderAction] = AiFeatureId.AskFolder,
        ["ai.steps"] = AiFeatureId.TaskSteps,
        ["ai.actionItems"] = AiFeatureId.ActionItems,
        ["ai.suggestCards"] = AiFeatureId.SuggestCards,
        ["ai.meetingPage"] = AiFeatureId.MeetingPage,
        [CodeHelp.TranslateCode.ActionId] = AiFeatureId.TranslateCode,
        [CodeHelp.DiagramFromCode.ActionId] = AiFeatureId.DiagramFromCode,
        [CodeHelp.ImproveCode.ActionId] = AiFeatureId.ImproveCode,
        [CodeHelp.WhatChanged.ActionId] = AiFeatureId.WhatChanged,
        [CodeHelp.WriteDocs.ActionId] = AiFeatureId.WriteDocs,
        [CodeHelp.WriteDocs.FolderActionId] = AiFeatureId.WriteDocs
    };

    private readonly IAiFeatureReadinessPort? _port;
    private volatile IReadOnlyDictionary<AiFeatureId, AiFeatureReadiness>? _snapshot;
    private Task? _refresh;
    private readonly object _gate = new();

    public AiActionReadiness(IAiFeatureReadinessPort? port)
    {
        _port = port;
        if (_port is not null)
        {
            _port.ReadinessChanged += OnReadinessChanged;
        }
    }

    /// <summary>The feature an action runs, or null for actions that are not AI features.</summary>
    public static AiFeatureId? FeatureFor(string actionId)
    {
        ArgumentNullException.ThrowIfNull(actionId);
        return FeatureByAction.TryGetValue(actionId, out AiFeatureId feature) ? feature : null;
    }

    /// <summary>The last known readiness of <paramref name="feature"/>, or null while it is being computed.</summary>
    public AiFeatureReadiness? Peek(AiFeatureId feature)
    {
        IReadOnlyDictionary<AiFeatureId, AiFeatureReadiness>? snapshot = _snapshot;
        if (snapshot is null)
        {
            _ = RefreshAsync();
            return null;
        }

        return snapshot.TryGetValue(feature, out AiFeatureReadiness? readiness) ? readiness : null;
    }

    /// <summary>Returns <paramref name="actions"/> with every AI action that cannot run disabled and explained.</summary>
    public IReadOnlyList<ActionDescriptor> Apply(IReadOnlyList<ActionDescriptor> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (_port is null)
        {
            return actions;
        }

        List<ActionDescriptor>? changed = null;
        for (int i = 0; i < actions.Count; i++)
        {
            ActionDescriptor action = actions[i];
            if (FeatureFor(action.Id) is not { } feature || Peek(feature) is not { CanRun: false } readiness)
            {
                continue;
            }

            changed ??= [.. actions];
            changed[i] = action with { IsEnabled = false, ToolTip = readiness.Message };
        }

        return changed ?? actions;
    }

    /// <summary>Computes the snapshot on a worker thread (one computation at a time).</summary>
    public Task RefreshAsync()
    {
        if (_port is null)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            if (_refresh is { IsCompleted: false } running)
            {
                return running;
            }

            IAiFeatureReadinessPort port = _port;
            _refresh = Task.Run(() =>
            {
                try
                {
                    _snapshot = port.CheckAll().ToDictionary(r => r.Feature);
                }
                catch (Exception)
                {
                    // The check only reads model files and memory; when it fails the actions stay enabled and the AI
                    // port reports the reason when the action runs.
                }
            });
            return _refresh;
        }
    }

    private void OnReadinessChanged()
    {
        if (_snapshot is not null)
        {
            _ = RefreshAsync();
        }
    }

    public void Dispose()
    {
        if (_port is not null)
        {
            _port.ReadinessChanged -= OnReadinessChanged;
        }
    }
}
