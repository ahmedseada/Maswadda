using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>A card reference: an existing card, or one created earlier in the same plan (by key).</summary>
public readonly record struct BoardCommandItemRef(Guid? ItemId, string? CreatedKey)
{
    public static BoardCommandItemRef Existing(Guid id) => new(id, null);

    public static BoardCommandItemRef Created(string key) => new(null, key);
}

/// <summary>A folder reference: an existing folder, or one created earlier in the same plan (by key).</summary>
public readonly record struct BoardCommandFolderRef(Guid? FolderId, string? CreatedKey);

/// <summary>One concrete change the preview lists and the executor performs, exactly as listed.</summary>
public abstract record BoardCommandOperation(string Description);

/// <summary>New values for an existing card's position, fold, task or colour fields.</summary>
public sealed record UpdateItemOperation(BoardCommandItemState Before, BoardCommandItemState After, string Description)
    : BoardCommandOperation(Description);

/// <summary>A new card.</summary>
public sealed record CreateItemOperation(string Key, CanvasItemType Type, string Title, string? Text, double X, double Y, string Description)
    : BoardCommandOperation(Description);

/// <summary>A new link between two cards.</summary>
public sealed record ConnectItemsOperation(BoardCommandItemRef From, BoardCommandItemRef To, string Description)
    : BoardCommandOperation(Description);

/// <summary>A new sidebar folder.</summary>
public sealed record CreateFolderOperation(string Key, string Name, string Description)
    : BoardCommandOperation(Description);

/// <summary>A pad moved into a folder.</summary>
public sealed record MovePadOperation(Guid PadId, Guid? FromFolderId, BoardCommandFolderRef To, string Description)
    : BoardCommandOperation(Description);

/// <summary>Preview of one plan step: a summary, its concrete changes, or the problem that stops it.</summary>
public sealed record BoardCommandStepPreview(
    BoardCommandStep Step,
    string Summary,
    IReadOnlyList<BoardCommandOperation> Operations,
    string? Problem = null);

/// <summary>The full preview shown before anything changes, with Run / Cancel.</summary>
public sealed record BoardCommandPreview(
    BoardCommandPlan Plan,
    Guid BoardId,
    IReadOnlyList<BoardCommandStepPreview> Steps)
{
    public IReadOnlyList<BoardCommandOperation> Operations => Steps.SelectMany(s => s.Operations).ToList();

    public IReadOnlyList<string> Problems => Steps.Where(s => s.Problem is not null).Select(s => s.Problem!).ToList();

    public int ChangeCount => Steps.Sum(s => s.Operations.Count);

    /// <summary>True when every step resolved and at least one thing would change.</summary>
    public bool CanRun => Problems.Count == 0 && ChangeCount > 0;
}

/// <summary>
/// Resolves a validated plan against the open pad into the exact list of changes (the plan preview diff). Steps run
/// on a simulated copy, so "move the tasks right then colour them red" previews the final state.
/// </summary>
public static partial class BoardCommandPreviewBuilder
{
    private const int MaxTaskItems = 50;
    private const double CreatedCardOffset = 40;

    public static BoardCommandPreview Build(BoardCommandPlan plan, BoardCommandBoardState board)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(board);

        var items = board.Items.ToDictionary(i => i.Id);
        var order = board.Items.Select(i => i.Id).ToList();
        var connections = board.Connections.Select(c => (c.FromItemId, c.ToItemId)).ToHashSet();
        var context = new BuildContext(board, items, order, connections);

        List<BoardCommandStepPreview> previews = [];
        foreach (BoardCommandStep step in plan.Steps)
        {
            previews.Add(step.Action switch
            {
                BoardCommandCatalog.Move => Move(step, context),
                BoardCommandCatalog.Arrange => Arrange(step, context),
                BoardCommandCatalog.Color => Color(step, context),
                BoardCommandCatalog.Fold => Fold(step, context),
                BoardCommandCatalog.Task => TaskState(step, context),
                BoardCommandCatalog.Connect => Connect(step, context),
                BoardCommandCatalog.Create => Create(step, context),
                BoardCommandCatalog.ToTaskList => ToTaskList(step, context),
                BoardCommandCatalog.CreateFolder => CreateFolder(step, context),
                _ => new BoardCommandStepPreview(step, step.Action, [], $"“{step.Action}” is not an allowed action.")
            });
        }

        return new BoardCommandPreview(plan, board.BoardId, previews);
    }

    /// <summary>The cards a target selects, in reading order (top to bottom, then left to right).</summary>
    public static IReadOnlyList<BoardCommandItemState> ResolveTarget(BoardCommandTarget target, IEnumerable<BoardCommandItemState> items)
    {
        IEnumerable<BoardCommandItemState> query = items;
        if (target.Scope == BoardCommandScope.Selected)
        {
            query = query.Where(i => i.IsSelected);
        }

        if (target.ItemType is { } type)
        {
            query = query.Where(i => i.Type == type);
        }

        query = target.TaskFilter switch
        {
            BoardCommandTaskFilter.Tasks => query.Where(i => i.IsTask),
            BoardCommandTaskFilter.OpenTasks => query.Where(i => i.IsTask && !i.IsTaskDone),
            BoardCommandTaskFilter.DoneTasks => query.Where(i => i.IsTask && i.IsTaskDone),
            BoardCommandTaskFilter.NotTasks => query.Where(i => !i.IsTask),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(target.TitleContains))
        {
            query = query.Where(i => i.Title.Contains(target.TitleContains, StringComparison.CurrentCultureIgnoreCase));
        }

        return query.OrderBy(i => Math.Round(i.Y / 20.0)).ThenBy(i => i.X).ToList();
    }

    /// <summary>"the 3 selected cards", "all 2 code cards", "the open tasks titled “risk”".</summary>
    public static string DescribeTarget(BoardCommandTarget target, int count)
    {
        string noun = TargetNoun(target, plural: count != 1);
        return (target.Scope, count) switch
        {
            (BoardCommandScope.Selected, 0) => $"the selected {noun}",
            (BoardCommandScope.Selected, _) => $"the {count} selected {noun}",
            (_, 0) => $"all {noun}",
            (_, 1) => $"the 1 {noun}",
            _ => $"all {count} {noun}"
        };
    }

    /// <summary>"code cards", "open tasks", "notes titled “risk”".</summary>
    public static string TargetNoun(BoardCommandTarget target, bool plural)
    {
        string noun = target.TaskFilter switch
        {
            BoardCommandTaskFilter.Tasks => plural ? "tasks" : "task",
            BoardCommandTaskFilter.OpenTasks => plural ? "open tasks" : "open task",
            BoardCommandTaskFilter.DoneTasks => plural ? "done tasks" : "done task",
            BoardCommandTaskFilter.NotTasks => plural ? "cards that aren't tasks" : "card that isn't a task",
            _ => target.ItemType is { } type ? BoardCommandCatalog.DescribeItemType(type, plural) : plural ? "cards" : "card"
        };

        if (target.ItemType is { } t && target.TaskFilter != BoardCommandTaskFilter.None)
        {
            noun = $"{BoardCommandCatalog.DescribeItemType(t, plural)} that are {noun}";
        }

        return target.TitleContains is null ? noun : $"{noun} titled “{target.TitleContains}”";
    }

    /// <summary>Lines of a note turned into task items: bullets, numbers and checkboxes removed; one sentence per item for a single paragraph.</summary>
    public static IReadOnlyList<string> ExtractTaskItems(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<string> lines = text.Split('\n')
            .Select(l => ListMarkerRegex().Replace(l.Trim(), string.Empty).Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (lines.Count == 1)
        {
            lines = SentenceSplitRegex().Split(lines[0]).Select(s => s.Trim().TrimEnd('.', '!', '؟', '?')).Where(s => s.Length > 0).ToList();
        }

        return lines.Take(MaxTaskItems).ToList();
    }

    private sealed class BuildContext(
        BoardCommandBoardState board,
        Dictionary<Guid, BoardCommandItemState> items,
        List<Guid> order,
        HashSet<(Guid, Guid)> connections)
    {
        private int _createdCount;

        public BoardCommandBoardState Board { get; } = board;

        public Dictionary<Guid, BoardCommandItemState> Items { get; } = items;

        public HashSet<(Guid From, Guid To)> Connections { get; } = connections;

        public IEnumerable<BoardCommandItemState> CurrentItems => order.Select(id => Items[id]);

        public string NextKey() => $"new{++_createdCount}";

        public int CreatedCount => _createdCount;

        public UpdateItemOperation Update(BoardCommandItemState before, BoardCommandItemState after, string description)
        {
            Items[before.Id] = after;
            return new UpdateItemOperation(before, after, description);
        }
    }

    private static (IReadOnlyList<BoardCommandItemState> Targets, string? Problem, string Description) Targets(BoardCommandStep step, BuildContext context)
    {
        BoardCommandTarget target = step.Target ?? BoardCommandTarget.Selection;
        IReadOnlyList<BoardCommandItemState> targets = ResolveTarget(target, context.CurrentItems);
        string description = DescribeTarget(target, targets.Count);
        if (targets.Count > 0)
        {
            return (targets, null, description);
        }

        string problem = target.Scope switch
        {
            BoardCommandScope.Selected when !context.CurrentItems.Any(i => i.IsSelected) =>
                "No cards are selected. Select the cards first, or say “all …”.",
            BoardCommandScope.Selected => $"None of the selected cards are {TargetNoun(target, plural: true)}.",
            _ => $"There are no {TargetNoun(target, plural: true)} on this pad."
        };
        return (targets, problem, description);
    }

    private static BoardCommandStepPreview Move(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        string direction = step.Args.GetString("direction") ?? "right";
        int distance = step.Args.GetInt("distance") ?? BoardCommandCatalog.DefaultMoveDistance;
        string summary = $"Move {description} {distance} px {direction}";
        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        (double dx, double dy) = direction switch
        {
            "left" => ((double)-distance, 0d),
            "up" => (0d, (double)-distance),
            "down" => (0d, (double)distance),
            _ => ((double)distance, 0d)
        };

        List<BoardCommandOperation> ops = [];
        foreach (BoardCommandItemState item in targets)
        {
            BoardCommandItemState after = item with { X = item.X + dx, Y = item.Y + dy };
            ops.Add(context.Update(item, after, $"Move “{Name(item)}” {distance} px {direction}"));
        }

        return new BoardCommandStepPreview(step, summary, ops);
    }

    private static BoardCommandStepPreview Arrange(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        string layout = step.Args.GetString("layout") ?? "row";
        int gap = step.Args.GetInt("gap") ?? 40;
        string summary = $"Arrange {description} in a {layout}";
        if (problem is null && targets.Count < 2)
        {
            problem = "Arranging needs at least two cards.";
        }

        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        double left = targets.Min(t => t.X);
        double top = targets.Min(t => t.Y);
        int columns = layout switch
        {
            "row" => targets.Count,
            "column" => 1,
            _ => (int)Math.Ceiling(Math.Sqrt(targets.Count))
        };

        double cellWidth = targets.Max(t => t.Width) + gap;
        List<BoardCommandOperation> ops = [];
        double x = left;
        double y = top;
        double rowHeight = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            BoardCommandItemState item = targets[i];
            int column = i % columns;
            if (i > 0 && column == 0)
            {
                y += rowHeight + gap;
                rowHeight = 0;
                x = left;
            }

            double nx = layout == "grid" ? left + column * cellWidth : x;
            double ny = y;
            rowHeight = Math.Max(rowHeight, item.EffectiveHeight);
            if (layout == "row")
            {
                x += item.Width + gap;
            }

            if (Math.Abs(nx - item.X) > 0.5 || Math.Abs(ny - item.Y) > 0.5)
            {
                ops.Add(context.Update(item, item with { X = nx, Y = ny }, $"Place “{Name(item)}” at ({Round(nx)}, {Round(ny)})"));
            }
        }

        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? $"Those cards are already in a {layout}." : null);
    }

    private static BoardCommandStepPreview Color(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        string color = step.Args.GetString("color") ?? BoardCommandColors.None;
        string part = step.Args.GetString("part") ?? "background";
        string? hex = BoardCommandColors.ResolveHex(color, part);
        string colorText = BoardCommandColors.Describe(color, hex);
        string summary = color == BoardCommandColors.None
            ? $"Clear the {part} colour of {description}"
            : $"Set the {part} of {description} to {colorText}";
        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        List<BoardCommandOperation> ops = [];
        foreach (BoardCommandItemState item in targets)
        {
            string? current = part switch
            {
                "border" => item.BorderColor,
                "accent" => item.AccentColor,
                "text" => item.TextColor,
                _ => item.BackgroundColor
            };

            if (string.Equals(current, hex, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            BoardCommandItemState after = part switch
            {
                "border" => item with { BorderColor = hex },
                "accent" => item with { AccentColor = hex },
                "text" => item with { TextColor = hex },
                _ => item with { BackgroundColor = hex }
            };

            string line = hex is null
                ? $"Clear the {part} colour of “{Name(item)}”"
                : $"Set the {part} of “{Name(item)}” to {colorText}";
            ops.Add(context.Update(item, after, line));
        }

        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? $"Those cards already have that {part} colour." : null);
    }

    private static BoardCommandStepPreview Fold(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        bool fold = (step.Args.GetString("state") ?? "fold") == "fold";
        string verb = fold ? "Fold" : "Unfold";
        string summary = $"{verb} {description}";
        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        List<BoardCommandOperation> ops = targets
            .Where(i => i.IsCollapsed != fold)
            .Select(i => (BoardCommandOperation)context.Update(i, i with { IsCollapsed = fold }, $"{verb} “{Name(i)}”"))
            .ToList();
        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? $"Those cards are already {(fold ? "folded" : "unfolded")}." : null);
    }

    private static BoardCommandStepPreview TaskState(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        string state = step.Args.GetString("state") ?? "task";
        string summary = state switch
        {
            "done" => $"Mark {description} as done",
            "open" => $"Mark {description} as open tasks",
            "none" => $"Make {description} plain cards (not tasks)",
            _ => $"Mark {description} as tasks"
        };
        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        List<BoardCommandOperation> ops = [];
        foreach (BoardCommandItemState item in targets)
        {
            (bool isTask, bool isDone) = state switch
            {
                "done" => (true, true),
                "open" => (true, false),
                "none" => (false, false),
                _ => (true, item.IsTaskDone)
            };

            if (item.IsTask == isTask && item.IsTaskDone == isDone)
            {
                continue;
            }

            string line = state switch
            {
                "done" => $"Mark “{Name(item)}” as done",
                "open" => $"Mark “{Name(item)}” as an open task",
                "none" => $"Make “{Name(item)}” a plain card",
                _ => $"Mark “{Name(item)}” as a task"
            };
            ops.Add(context.Update(item, item with { IsTask = isTask, IsTaskDone = isDone }, line));
        }

        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? "Those cards already have that task state." : null);
    }

    private static BoardCommandStepPreview Connect(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string description) = Targets(step, context);
        bool hub = step.Args.GetString("mode") == "hub";
        string summary = hub ? $"Link the first of {description} to each of the others" : $"Link {description} in order";
        if (problem is null && targets.Count < 2)
        {
            problem = "Linking needs at least two cards.";
        }

        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem);
        }

        List<BoardCommandOperation> ops = [];
        for (int i = 1; i < targets.Count; i++)
        {
            BoardCommandItemState from = hub ? targets[0] : targets[i - 1];
            BoardCommandItemState to = targets[i];
            if (context.Connections.Contains((from.Id, to.Id)) || context.Connections.Contains((to.Id, from.Id)))
            {
                continue;
            }

            context.Connections.Add((from.Id, to.Id));
            ops.Add(new ConnectItemsOperation(
                BoardCommandItemRef.Existing(from.Id),
                BoardCommandItemRef.Existing(to.Id),
                $"Link “{Name(from)}” → “{Name(to)}”"));
        }

        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? "Those cards are already linked." : null);
    }

    private static BoardCommandStepPreview Create(BoardCommandStep step, BuildContext context)
    {
        CanvasItemType type = BoardCommandCatalog.CreatableType(step.Args.GetString("type"));
        string title = step.Args.GetString("title") ?? "New card";
        string? text = step.Args.GetString("text");
        if (type == CanvasItemType.TaskList && text is not null)
        {
            text = string.Join('\n', ExtractTaskItems(text).Select(t => $"[ ] {t}"));
        }

        double offset = context.CreatedCount * CreatedCardOffset;
        string typeName = BoardCommandCatalog.DescribeItemType(type, plural: false);
        var op = new CreateItemOperation(
            context.NextKey(),
            type,
            title,
            text,
            context.Board.ViewCenterX - 140 + offset,
            context.Board.ViewCenterY - 80 + offset,
            $"Create a {typeName} “{title}” in the middle of the view");
        return new BoardCommandStepPreview(step, $"Create a {typeName} “{title}”", [op]);
    }

    private static BoardCommandStepPreview ToTaskList(BoardCommandStep step, BuildContext context)
    {
        (IReadOnlyList<BoardCommandItemState> targets, string? problem, string _) = Targets(step, context);
        string summary = "Create a task list from the selected note";
        if (problem is not null)
        {
            return new BoardCommandStepPreview(step, summary, [], problem.StartsWith("No cards are selected", StringComparison.Ordinal)
                ? "Select the note to turn into a task list first."
                : problem);
        }

        if (targets.Count > 1)
        {
            return new BoardCommandStepPreview(step, summary, [], $"Select just one note ({targets.Count} cards match).");
        }

        BoardCommandItemState source = targets[0];
        IReadOnlyList<string> tasks = ExtractTaskItems(source.Text);
        if (tasks.Count == 0)
        {
            return new BoardCommandStepPreview(step, summary, [], $"“{Name(source)}” has no text lines to turn into tasks.");
        }

        string title = step.Args.GetString("title") ?? $"{Name(source)} tasks";
        string key = context.NextKey();
        string preview = string.Join(", ", tasks.Take(3).Select(t => $"“{Shorten(t, 32)}”")) + (tasks.Count > 3 ? $" and {tasks.Count - 3} more" : string.Empty);
        List<BoardCommandOperation> ops =
        [
            new CreateItemOperation(
                key,
                CanvasItemType.TaskList,
                title,
                string.Join('\n', tasks.Select(t => $"[ ] {t}")),
                source.X + source.Width + 60,
                source.Y,
                $"Create a task list “{title}” with {tasks.Count} task(s): {preview}"),
            new ConnectItemsOperation(
                BoardCommandItemRef.Existing(source.Id),
                BoardCommandItemRef.Created(key),
                $"Link “{Name(source)}” → “{title}”")
        ];
        return new BoardCommandStepPreview(step, $"Create a task list from “{Name(source)}”", ops);
    }

    private static BoardCommandStepPreview CreateFolder(BoardCommandStep step, BuildContext context)
    {
        string name = step.Args.GetString("name") ?? "New folder";
        IReadOnlyList<string> padNames = step.Args.GetList("pads");
        string summary = padNames.Count == 0 ? $"Create the folder “{name}”" : $"Create the folder “{name}” with {padNames.Count} pad(s)";

        List<BoardCommandPadState> pads = [];
        foreach (string padName in padNames)
        {
            (BoardCommandPadState? pad, string? padProblem) = ResolvePad(padName, context.Board.Pads);
            if (padProblem is not null)
            {
                return new BoardCommandStepPreview(step, summary, [], padProblem);
            }

            if (!pads.Contains(pad!))
            {
                pads.Add(pad!);
            }
        }

        List<BoardCommandOperation> ops = [];
        BoardCommandFolderState? existing = context.Board.Folders.FirstOrDefault(f => string.Equals(f.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase));
        BoardCommandFolderRef folderRef;
        if (existing is not null)
        {
            folderRef = new BoardCommandFolderRef(existing.Id, null);
            summary = $"Add {pads.Count} pad(s) to the existing folder “{existing.Name}”";
        }
        else
        {
            string key = context.NextKey();
            folderRef = new BoardCommandFolderRef(null, key);
            ops.Add(new CreateFolderOperation(key, name, $"Create the folder “{name}” in the sidebar"));
        }

        foreach (BoardCommandPadState pad in pads)
        {
            if (existing is not null && pad.FolderId == existing.Id)
            {
                continue;
            }

            string from = pad.FolderId is { } folderId && context.Board.Folders.FirstOrDefault(f => f.Id == folderId) is { } oldFolder
                ? $" (from “{oldFolder.Name}”)"
                : string.Empty;
            ops.Add(new MovePadOperation(pad.Id, pad.FolderId, folderRef, $"Move the pad “{pad.Title}” into “{existing?.Name ?? name}”{from}"));
        }

        return new BoardCommandStepPreview(step, summary, ops, ops.Count == 0 ? $"Those pads are already in “{existing?.Name ?? name}”." : null);
    }

    private static (BoardCommandPadState? Pad, string? Problem) ResolvePad(string name, IReadOnlyList<BoardCommandPadState> pads)
    {
        string n = name.Trim();
        if (n.Equals("current", StringComparison.OrdinalIgnoreCase) || n.Equals("this", StringComparison.OrdinalIgnoreCase) || n.Equals("this pad", StringComparison.OrdinalIgnoreCase))
        {
            BoardCommandPadState? current = pads.FirstOrDefault(p => p.IsCurrent);
            return current is null ? (null, "No pad is open.") : (current, null);
        }

        List<BoardCommandPadState> exact = pads.Where(p => string.Equals(p.Title.Trim(), n, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (exact.Count == 1)
        {
            return (exact[0], null);
        }

        if (exact.Count > 1)
        {
            return (null, $"More than one pad is called “{n}”. Rename one, or move it by hand.");
        }

        List<BoardCommandPadState> partial = pads.Where(p => p.Title.Contains(n, StringComparison.CurrentCultureIgnoreCase)).ToList();
        return partial.Count switch
        {
            1 => (partial[0], null),
            0 => (null, $"There is no pad called “{n}”."),
            _ => (null, $"“{n}” matches {partial.Count} pads ({string.Join(", ", partial.Take(4).Select(p => p.Title))}). Use the full name.")
        };
    }

    private static string Name(BoardCommandItemState item) =>
        Shorten(string.IsNullOrWhiteSpace(item.Title) ? BoardCommandCatalog.DescribeItemType(item.Type, plural: false) : item.Title.Trim(), 48);

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private static string Round(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?:[-*•·▪◦‣]\s*|\d{1,3}[.)]\s*|\[[ xX]?\]\s*|-\s*\[[ xX]?\]\s*)+")]
    private static partial Regex ListMarkerRegex();

    [GeneratedRegex(@"(?<=[.!?؟])\s+")]
    private static partial Regex SentenceSplitRegex();
}
