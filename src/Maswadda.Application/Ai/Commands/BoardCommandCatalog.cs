using System.Globalization;
using System.Text;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>Kind of an action argument, used for schema validation.</summary>
public enum BoardCommandArgKind
{
    Choice = 0,
    Integer = 1,
    Text = 2,
    Color = 3,
    NameList = 4
}

/// <summary>Schema of one action argument.</summary>
public sealed record BoardCommandArgSpec(
    string Name,
    BoardCommandArgKind Kind,
    string Description,
    bool Required = false,
    string? Default = null,
    IReadOnlyList<string>? Choices = null,
    int Min = 0,
    int Max = 0,
    int MaxLength = 120);

/// <summary>Schema of one allowed action.</summary>
public sealed record BoardCommandActionSpec(
    string Id,
    string Label,
    string Description,
    bool NeedsTarget,
    IReadOnlyList<BoardCommandArgSpec> Args);

// WAVE2-MERGE: agent F defines the single action model (Maswadda.App.Actions.ActionDescriptor) and B1 rewires menus
// and Quick Open onto it. These ids follow F's naming (card.fold, card.task, format.*). When F's registry lands, bind
// each spec to its descriptor id (format.color → F's format.background / format.border by "part") so labels, icons
// and the "AI on" visibility come from F; keep the argument schemas here, since descriptors carry no parameters.

/// <summary>
/// The FIXED set of app actions Ask Maswadda may plan (S-D2). Anything else, and anything destructive, is rejected:
/// the model can only choose from this list, and every plan is validated against these schemas.
/// </summary>
public static class BoardCommandCatalog
{
    public const string Move = "card.move";
    public const string Arrange = "card.arrange";
    public const string Color = "format.color";
    public const string Fold = "card.fold";
    public const string Task = "card.task";
    public const string Connect = "card.connect";
    public const string Create = "card.create";
    public const string ToTaskList = "card.to_tasklist";
    public const string CreateFolder = "pad.folder.create";

    public const int MaxSteps = 8;
    public const int DefaultMoveDistance = 240;

    public static IReadOnlyList<BoardCommandActionSpec> All { get; } =
    [
        new(Move, "Move cards", "move cards", NeedsTarget: true,
        [
            new("direction", BoardCommandArgKind.Choice, "left|right|up|down", Required: true, Choices: ["left", "right", "up", "down"]),
            new("distance", BoardCommandArgKind.Integer, "pixels, default 240", Default: "240", Min: 10, Max: 4000)
        ]),
        new(Arrange, "Arrange cards", "lay cards out in a row, a column or a grid", NeedsTarget: true,
        [
            new("layout", BoardCommandArgKind.Choice, "row|column|grid", Required: true, Choices: ["row", "column", "grid"]),
            new("gap", BoardCommandArgKind.Integer, "pixels between cards, default 40", Default: "40", Min: 0, Max: 400)
        ]),
        new(Color, "Colour cards", "set a card colour", NeedsTarget: true,
        [
            new("color", BoardCommandArgKind.Color, "colour name, #RRGGBB, or none", Required: true),
            new("part", BoardCommandArgKind.Choice, "background|border|accent|text, default background", Default: "background", Choices: ["background", "border", "accent", "text"])
        ]),
        new(Fold, "Fold or unfold cards", "fold (collapse) or unfold (expand) cards", NeedsTarget: true,
        [
            new("state", BoardCommandArgKind.Choice, "fold|unfold, default fold", Default: "fold", Choices: ["fold", "unfold"])
        ]),
        new(Task, "Set task state", "mark cards as tasks, done, open, or not tasks", NeedsTarget: true,
        [
            new("state", BoardCommandArgKind.Choice, "task|done|open|none", Required: true, Choices: ["task", "done", "open", "none"])
        ]),
        new(Connect, "Link cards", "link cards in order (chain) or the first to all others (hub)", NeedsTarget: true,
        [
            new("mode", BoardCommandArgKind.Choice, "chain|hub, default chain", Default: "chain", Choices: ["chain", "hub"])
        ]),
        new(Create, "Create a card", "create a new card", NeedsTarget: false,
        [
            new("type", BoardCommandArgKind.Choice, "note|tasklist|bullets|code, default note", Default: "note", Choices: ["note", "tasklist", "bullets", "code"]),
            new("title", BoardCommandArgKind.Text, "card title", Required: true, MaxLength: 120),
            new("text", BoardCommandArgKind.Text, "card text; one item per line for lists", MaxLength: 4000)
        ]),
        new(ToTaskList, "Task list from a note", "create a task list from the lines of one note", NeedsTarget: true,
        [
            new("title", BoardCommandArgKind.Text, "optional title of the new task list", MaxLength: 120)
        ]),
        new(CreateFolder, "Create a pad folder", "create a sidebar folder and move pads into it", NeedsTarget: false,
        [
            new("name", BoardCommandArgKind.Text, "folder name", Required: true, MaxLength: 80),
            new("pads", BoardCommandArgKind.NameList, "pad names to move in, or \"current\" for this pad")
        ])
    ];

    /// <summary>Phrasings the built-in grammar understands without a model; shown when a request is unclear.</summary>
    public static IReadOnlyList<string> ExamplePhrasings { get; } =
    [
        "move all tasks to the right",
        "colour the selected cards red",
        "fold all code cards",
        "mark the selected cards as done",
        "arrange the selected cards in a grid",
        "link the selected cards",
        "create a task list from this note",
        "make a folder called Research with this pad"
    ];

    private static readonly string[] ForbiddenWords =
    [
        "delete", "remove", "erase", "wipe", "purge", "destroy", "trash", "drop", "clear_all", "clearall",
        "shell", "exec", "execute", "run", "terminal", "command", "script", "process", "launch", "open",
        "download", "upload", "send", "email", "http", "url", "file", "settings", "uninstall", "format_disk"
    ];

    public static BoardCommandActionSpec? Find(string? actionId) =>
        actionId is null ? null : All.FirstOrDefault(a => string.Equals(a.Id, actionId.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>True when an action id names something destructive or outside the app (never allowed).</summary>
    public static bool IsForbiddenAction(string? actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId) || Find(actionId) is not null)
        {
            return false;
        }

        string[] parts = actionId.Trim().ToLowerInvariant().Split(['.', '_', '-', ' ', '/', ':'], StringSplitOptions.RemoveEmptyEntries);
        string joined = string.Join('_', parts);
        return ForbiddenWords.Any(w => parts.Contains(w) || (w.Contains('_') && joined.Contains(w, StringComparison.Ordinal)));
    }

    /// <summary>The action list, argument schemas and target format, written for the planner's system prompt.</summary>
    public static string DescribeForModel()
    {
        var sb = new StringBuilder();
        foreach (BoardCommandActionSpec spec in All)
        {
            sb.Append("- ").Append(spec.Id).Append(": ").Append(spec.Description).Append('.');
            if (spec.Args.Count > 0)
            {
                sb.Append(" args: ");
                sb.Append(string.Join(", ", spec.Args.Select(a => $"{a.Name} ({a.Description}{(a.Required ? ", required" : string.Empty)})")));
                sb.Append('.');
            }

            if (spec.NeedsTarget)
            {
                sb.Append(" needs target.");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Maps a user or model word for a card type ("code", "notes", "checklist") to the item type.</summary>
    public static CanvasItemType? ParseItemType(string? word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return null;
        }

        string w = word.Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty);
        if (w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal))
        {
            w = w[..^1];
        }

        return w switch
        {
            "text" or "note" or "textnote" or "textcard" or "notecard" or "sticky" or "stickynote" => CanvasItemType.Text,
            "code" or "snippet" or "codesnippet" or "codecard" or "codeblock" => CanvasItemType.Code,
            "image" or "picture" or "photo" or "screenshot" or "img" => CanvasItemType.Image,
            "link" or "url" or "weblink" or "bookmark" => CanvasItemType.Link,
            "tasklist" or "checklist" or "todo" or "todolist" or "todos" => CanvasItemType.TaskList,
            "bullet" or "bulletlist" or "bullets" or "list" => CanvasItemType.BulletList,
            "tree" or "treeview" or "outline" => CanvasItemType.TreeView,
            "pdf" or "document" => CanvasItemType.Pdf,
            "audio" or "voice" or "voicenote" or "recording" => CanvasItemType.Audio,
            "video" or "clip" => CanvasItemType.Video,
            "file" or "attachment" => CanvasItemType.File,
            "folder" or "foldershortcut" => CanvasItemType.FolderShortcut,
            "app" or "appshortcut" or "application" => CanvasItemType.AppShortcut,
            "portal" or "padportal" or "boardportal" or "padlink" => CanvasItemType.BoardPortal,
            _ => Enum.TryParse(w, ignoreCase: true, out CanvasItemType parsed) && Enum.IsDefined(parsed) && !int.TryParse(w, out _)
                ? parsed
                : null
        };
    }

    /// <summary>A friendly plural name for a card type ("code cards", "task lists").</summary>
    public static string DescribeItemType(CanvasItemType type, bool plural) => (type, plural) switch
    {
        (CanvasItemType.Text, _) => plural ? "notes" : "note",
        (CanvasItemType.Code, _) => plural ? "code cards" : "code card",
        (CanvasItemType.TaskList, _) => plural ? "task lists" : "task list",
        (CanvasItemType.BulletList, _) => plural ? "bullet lists" : "bullet list",
        (CanvasItemType.TreeView, _) => plural ? "trees" : "tree",
        (CanvasItemType.BoardPortal, _) => plural ? "pad portals" : "pad portal",
        (CanvasItemType.FolderShortcut, _) => plural ? "folder shortcuts" : "folder shortcut",
        (CanvasItemType.AppShortcut, _) => plural ? "app shortcuts" : "app shortcut",
        _ => plural ? $"{type.ToString().ToLowerInvariant()} cards" : $"{type.ToString().ToLowerInvariant()} card"
    };

    /// <summary>Item type created for a <c>card.create</c> "type" choice.</summary>
    public static CanvasItemType CreatableType(string? choice) => choice switch
    {
        "tasklist" => CanvasItemType.TaskList,
        "bullets" => CanvasItemType.BulletList,
        "code" => CanvasItemType.Code,
        _ => CanvasItemType.Text
    };

    internal static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
