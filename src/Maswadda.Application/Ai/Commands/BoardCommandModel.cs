using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>Which cards a step acts on before the filters apply.</summary>
public enum BoardCommandScope
{
    Selected = 0,
    All = 1
}

/// <summary>Task-state filter of a target.</summary>
public enum BoardCommandTaskFilter
{
    None = 0,
    Tasks = 1,
    OpenTasks = 2,
    DoneTasks = 3,
    NotTasks = 4
}

/// <summary>A validated card selector: scope plus optional type, task and title filters.</summary>
public sealed record BoardCommandTarget(
    BoardCommandScope Scope,
    CanvasItemType? ItemType = null,
    BoardCommandTaskFilter TaskFilter = BoardCommandTaskFilter.None,
    string? TitleContains = null)
{
    public static BoardCommandTarget Selection { get; } = new(BoardCommandScope.Selected);
}

/// <summary>Validated, normalized arguments of a step (every value stored as a list; scalars have one entry).</summary>
public sealed class BoardCommandArgs
{
    private readonly Dictionary<string, IReadOnlyList<string>> _values;

    private BoardCommandArgs(Dictionary<string, IReadOnlyList<string>> values)
    {
        _values = values;
    }

    public static BoardCommandArgs Empty { get; } = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase));

    public IEnumerable<string> Names => _values.Keys;

    public bool Has(string name) => _values.ContainsKey(name);

    public string? GetString(string name) =>
        _values.TryGetValue(name, out IReadOnlyList<string>? list) && list.Count > 0 ? list[0] : null;

    public int? GetInt(string name) =>
        int.TryParse(GetString(name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value)
            ? value
            : null;

    public IReadOnlyList<string> GetList(string name) =>
        _values.TryGetValue(name, out IReadOnlyList<string>? list) ? list : [];

    public BoardCommandArgs With(string name, string value) => WithList(name, [value]);

    public BoardCommandArgs WithList(string name, IReadOnlyList<string> values)
    {
        var copy = new Dictionary<string, IReadOnlyList<string>>(_values, StringComparer.OrdinalIgnoreCase)
        {
            [name] = values
        };
        return new BoardCommandArgs(copy);
    }
}

/// <summary>One validated step of a plan: an action id from <see cref="BoardCommandCatalog"/>, its target and arguments.</summary>
public sealed record BoardCommandStep(string Action, BoardCommandTarget? Target, BoardCommandArgs Args);

/// <summary>Where a plan came from.</summary>
public enum BoardCommandPlanSource
{
    /// <summary>The deterministic built-in grammar (no model).</summary>
    Grammar = 0,

    /// <summary>The tiny chat model via the text-assistant port.</summary>
    Model = 1
}

/// <summary>A validated plan for one natural-language request.</summary>
public sealed record BoardCommandPlan(string Request, IReadOnlyList<BoardCommandStep> Steps, BoardCommandPlanSource Source);

/// <summary>What the planner made of a request.</summary>
public enum BoardCommandOutcomeKind
{
    /// <summary>A valid plan to preview.</summary>
    Plan = 0,

    /// <summary>The request is unclear or unknown: ask the user, never guess.</summary>
    Clarify = 1,

    /// <summary>The request asks for something unsafe or not allowed (e.g. deleting).</summary>
    Rejected = 2
}

/// <summary>The planner's answer: a plan, or a clarifying/refusal message with example phrasings.</summary>
public sealed record BoardCommandOutcome(
    BoardCommandOutcomeKind Kind,
    BoardCommandPlan? Plan,
    string Message,
    IReadOnlyList<string> Suggestions,
    string? Note = null)
{
    public static BoardCommandOutcome ForPlan(BoardCommandPlan plan, string? note = null) =>
        new(BoardCommandOutcomeKind.Plan, plan, string.Empty, [], note);

    public static BoardCommandOutcome Clarify(string message, string? note = null) =>
        new(BoardCommandOutcomeKind.Clarify, null, message, BoardCommandCatalog.ExamplePhrasings, note);

    public static BoardCommandOutcome Reject(string message, string? note = null) =>
        new(BoardCommandOutcomeKind.Rejected, null, message, [], note);
}

/// <summary>A card as the command system sees it (a snapshot taken from the pad).</summary>
public sealed record BoardCommandItemState(
    Guid Id,
    CanvasItemType Type,
    string Title,
    string? Text,
    double X,
    double Y,
    double Width,
    double Height,
    double EffectiveHeight,
    bool IsSelected,
    bool IsCollapsed,
    bool IsTask,
    bool IsTaskDone,
    string? AccentColor,
    string? BackgroundColor,
    string? BorderColor,
    string? TextColor);

/// <summary>A pad in the sidebar.</summary>
public sealed record BoardCommandPadState(Guid Id, string Title, Guid? FolderId, bool IsCurrent);

/// <summary>A sidebar folder.</summary>
public sealed record BoardCommandFolderState(Guid Id, string Name);

/// <summary>A link between two cards.</summary>
public sealed record BoardCommandConnectionState(Guid Id, Guid FromItemId, Guid ToItemId);

/// <summary>Everything the planner, preview and executor need to know about the open pad.</summary>
public sealed record BoardCommandBoardState(
    Guid BoardId,
    string BoardTitle,
    IReadOnlyList<BoardCommandItemState> Items,
    IReadOnlyList<BoardCommandConnectionState> Connections,
    IReadOnlyList<BoardCommandPadState> Pads,
    IReadOnlyList<BoardCommandFolderState> Folders,
    double ViewCenterX,
    double ViewCenterY);
