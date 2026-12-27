using System.Text.RegularExpressions;
using Maswadda.Application.CardGraph;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.PadAgent;

/// <summary>The text of a card as a model reads and writes it, and as the app stores it.</summary>
public static partial class AgentText
{
    public const string Note = "note";
    public const string TaskList = "tasklist";
    public const string Bullets = "bullets";
    public const string Code = "code";

    private const int MaxDepth = 8;

    /// <summary>The kinds of card the agent can add, and whose text it can change.</summary>
    public static IReadOnlyList<string> Editable { get; } = [Note, TaskList, Bullets, Code];

    public static string TypeOf(CanvasItemType type) => type switch
    {
        CanvasItemType.Text => Note,
        CanvasItemType.TaskList => TaskList,
        CanvasItemType.BulletList => Bullets,
        _ => type.ToString().ToLowerInvariant()
    };

    public static CanvasItemType ItemTypeOf(string type) => type switch
    {
        Note => CanvasItemType.Text,
        TaskList => CanvasItemType.TaskList,
        Bullets => CanvasItemType.BulletList,
        Code => CanvasItemType.Code,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The agent cannot add such a card.")
    };

    /// <summary>
    /// Whether AI features may read all that the search knows of such a card. On the open pad each card says it for itself; of a
    /// card on another pad only its kind is known.
    /// </summary>
    public static bool IsReadable(CanvasItemType type) =>
        !PrivateCards.Has(type) && type is not (CanvasItemType.Mail or CanvasItemType.Environment or CanvasItemType.Gif or CanvasItemType.Sticker or CanvasItemType.VideoSticker);

    /// <summary>The kind in the app's own words.</summary>
    public static string NameOf(string type) => type switch { TaskList => "task list", Bullets => "bullet list", Code => "code card", _ => type };

    /// <summary>The stored text of a card, as the model gets it.</summary>
    public static string ToModel(string type, string? stored) => type is TaskList or Bullets ? List(type, stored ?? string.Empty) : Plain(stored);

    /// <summary>What a model wrote, in the card's own form: a list has one item per line, without the mark the model put before it.</summary>
    public static string Clean(string type, string written) => type is TaskList or Bullets ? List(type, written) : Plain(written).Trim('\n');

    /// <summary>The text to store: a bullet list keeps its items without a mark.</summary>
    public static string ToStored(string type, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return type == Bullets ? string.Join('\n', text.Split('\n').Select(l => FirstMark().Replace(l, "$1"))) : text;
    }

    /// <summary>The words of a list's line, without indent, bullet and check box.</summary>
    public static string Words(string line) => CheckBox().Replace(Mark().Replace(line, string.Empty), string.Empty).Trim();

    private static string Plain(string? text) => string.Join('\n', (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd()));

    // Nested items stay nested, two spaces for each level, whatever indent the whole list was written with.
    private static string List(string type, string text)
    {
        string[] lines = [.. text.ReplaceLineEndings("\n").Replace("\t", "  ", StringComparison.Ordinal).Split('\n').Where(l => Words(l).Length > 0)];
        int margin = lines.Length == 0 ? 0 : lines.Min(Indent);
        int before = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            before = Math.Min(Math.Min((Indent(line) - margin) / 2, before + 1), MaxDepth);
            bool done = Mark().Replace(line, string.Empty).StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            lines[i] = new string(' ', before * 2) + (type == Bullets ? "- " : done ? "[x] " : "[ ] ") + Words(line);
        }

        return string.Join('\n', lines);
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    [GeneratedRegex(@"^\s*(?:•\s*|[-*◦▪▸✓]\s+)?")]
    private static partial Regex Mark();

    [GeneratedRegex(@"^\[[ xX]\]\s*")]
    private static partial Regex CheckBox();

    [GeneratedRegex(@"^(\s*)- ")]
    private static partial Regex FirstMark();
}
