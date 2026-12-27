using Maswadda.App.Proposals;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.CodeHelp;

/// <summary>What a feature gives the code help window: how to ask the model, how to show the answer, and what accepting does.</summary>
public sealed record CodeHelpRequest
{
    public required string Title { get; init; }

    /// <summary>The card's name.</summary>
    public required string About { get; init; }

    /// <summary>What the user should know before accepting, shown with the answer.</summary>
    public required string Warning { get; init; }

    public required string AcceptLabel { get; init; }

    public required Func<IProgress<string>, CancellationToken, Task<AiResult<CodeHelpAnswer>>> AskAsync { get; init; }

    /// <summary>Uses the answer (with the user's edits); returns null when done, else what is wrong (the window stays open).</summary>
    public required Func<string, Task<string?>> AcceptAsync { get; init; }

    /// <summary>A list to choose from before the model starts (the target language), or null.</summary>
    public CodeHelpChoice? Choice { get; init; }

    public IReadOnlyList<ProposalOption> Options { get; init; } = [];

    /// <summary>The text the answer replaces: the window then shows the difference instead of the answer.</summary>
    public string? Original { get; init; }

    /// <summary>Draws the answer as a picture above its text, or null for no picture.</summary>
    public Func<string, CancellationToken, Task<MermaidRenderResult>>? DrawAsync { get; init; }

    /// <summary>The answer is a page to read, not code: an Arabic one runs from right to left.</summary>
    public bool IsPage { get; init; }

    /// <summary>The label of a button that copies a part of the answer ("Copy commit message"), or null for no button.</summary>
    public string? CopyLabel { get; init; }

    /// <summary>What <see cref="CopyLabel"/> does with the answer.</summary>
    public Action<string>? Copy { get; init; }

    /// <summary>With nothing to choose the model starts at once.</summary>
    public bool StartsAtOnce => Choice is null && Options.Count == 0;
}

/// <summary>One list of the window.</summary>
public sealed class CodeHelpChoice(string label, IReadOnlyList<ChoiceOption> options, ChoiceOption selected) : ObservableObject
{
    private ChoiceOption _selected = selected;

    public string Label { get; } = label;

    public IReadOnlyList<ChoiceOption> Options { get; } = options;

    public ChoiceOption Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value ?? _selected);
    }
}
