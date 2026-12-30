using System.Text;
using System.Text.Json;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.CardGraph;

/// <summary>Renders a card as the plain text used for search, AI context, similarity and merges.</summary>
public interface ICardPlainTextProvider
{
    /// <summary>
    /// "Title\nbody" with list markers, task boxes and tree indentation removed and structured data reduced to its
    /// words; null for cards that must never be read (Secret).
    /// </summary>
    string? GetPlainText(CanvasItem item);
}

/// <summary>
/// Default <see cref="ICardPlainTextProvider"/> over main's stored formats. Never returns raw JSON: element data stored
/// as JSON is reduced to its string values.
/// </summary>
public sealed class DefaultCardPlainTextProvider : ICardPlainTextProvider
{
    // WAVE2-MERGE: once F's element registry is merged, implement this port by asking the element's IElementCore for
    // ToPlainText() (Secret returns nothing) so every element type renders its own text in one place.

    public static DefaultCardPlainTextProvider Instance { get; } = new();

    public string? GetPlainText(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.ItemType == CanvasItemType.Secret)
        {
            return null;
        }

        string title = item.Title?.Trim() ?? string.Empty;
        string body = BodyOf(item);
        if (body.Length == 0 || string.Equals(body, title, StringComparison.Ordinal))
        {
            return title;
        }

        return title.Length == 0 ? body : $"{title}\n{body}";
    }

    /// <summary>What a reader outside the app gets of a card's text: rows that are saved as data come as lines.</summary>
    public static string? Readable(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return RowsText(item) ?? item.TextContent;
    }

    private static string? RowsText(CanvasItem item) => item.ItemType switch
    {
        CanvasItemType.Assumptions => AssumptionsElementCore.Load(item.TextContent).ToPlainText(),
        CanvasItemType.Steps => StepsElementCore.Load(item.TextContent).ToPlainText(),
        CanvasItemType.Phases => PhasesElementCore.Load(item.TextContent).ToPlainText(),
        CanvasItemType.Deploy => DeployElementCore.Load(item.TextContent).ToPlainText(), // the names, without folders and accounts
        CanvasItemType.Panel => string.Empty, // how it arranges is nothing to read
        _ => null
    };

    private static string BodyOf(CanvasItem item)
    {
        string content = item.TextContent ?? string.Empty;
        switch (item.ItemType)
        {
            case CanvasItemType.TaskList:
                return string.Join('\n', CardMergeRules.ParseTaskRows(content).Select(r => r.Text));
            case CanvasItemType.BulletList:
            case CanvasItemType.TreeView:
                return string.Join('\n', CardMergeRules.SplitLines(content).Select(l => CardMergeRules.StripListMarker(l.Trim())).Where(l => l.Length > 0));
            case CanvasItemType.BoardPortal:
            case CanvasItemType.Mail:
            case CanvasItemType.Environment:
            case CanvasItemType.Chat:
            case CanvasItemType.ClipboardShelf:
            case CanvasItemType.Command:
            case CanvasItemType.AgenticCode:
            case CanvasItemType.Terminal:
            case CanvasItemType.ScreenGif:
            case CanvasItemType.TestServer:
            case CanvasItemType.Ssh:
            case CanvasItemType.TeamsChat:
            case CanvasItemType.TodoFinder:
            case CanvasItemType.LoadTest:
            case CanvasItemType.RequestChain:
            case CanvasItemType.Panel:
                return string.Empty;
            case CanvasItemType.Ruler:
                return RulerElementCore.Load(content).ToPlainText();
            case CanvasItemType.ExplainError:
                return ExplainErrorElementCore.Load(content).ToPlainText();
            case CanvasItemType.Assumptions:
            case CanvasItemType.Steps:
            case CanvasItemType.Phases:
            case CanvasItemType.Deploy:
                return RowsText(item)!;
            case CanvasItemType.Event:
                return EventElementCore.Load(content).ToPlainText();
            case CanvasItemType.Hook:
                return HookElementCore.Load(content).ToPlainText();
            case CanvasItemType.Database:
                return DatabaseElementCore.Load(content).ToPlainText();
            case CanvasItemType.McpTool:
                return McpToolElementCore.Load(content).ToPlainText();
            case CanvasItemType.ApiRequest:
                return ApiRequestElementCore.Load(content).ToPlainText();
            case CanvasItemType.Image:
            case CanvasItemType.Audio:
            case CanvasItemType.Video:
            case CanvasItemType.Pdf:
            case CanvasItemType.File:
            case CanvasItemType.Gif:
            case CanvasItemType.Sticker:
            case CanvasItemType.VideoSticker:
                return Join(ReduceJson(content), FileNameOf(item));
            case CanvasItemType.FolderShortcut:
            case CanvasItemType.AppShortcut:
                return Join(Path.GetFileName(content.TrimEnd('\\', '/')), content.Trim());
            default:
                return ReduceJson(content);
        }
    }

    private static string FileNameOf(CanvasItem item) =>
        !string.IsNullOrWhiteSpace(item.OriginalFileName)
            ? item.OriginalFileName.Trim()
            : string.IsNullOrWhiteSpace(item.FilePath) ? string.Empty : Path.GetFileName(item.FilePath.Trim());

    private static string Join(string a, string b) =>
        a.Length == 0 ? b : b.Length == 0 || a.Contains(b, StringComparison.OrdinalIgnoreCase) ? a : $"{a}\n{b}";

    /// <summary>Returns <paramref name="content"/> trimmed, or the string values of a JSON document.</summary>
    private static string ReduceJson(string content)
    {
        string trimmed = content.Trim();
        if (trimmed.Length < 2 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return trimmed;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            var sb = new StringBuilder();
            CollectStrings(doc.RootElement, sb, depth: 0);
            return sb.ToString().Trim();
        }
        catch (JsonException)
        {
            return trimmed;
        }
    }

    private static void CollectStrings(JsonElement element, StringBuilder sb, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                string? value = element.GetString();
                if (!string.IsNullOrWhiteSpace(value) && !LooksLikeId(value))
                {
                    sb.Append(value.Trim()).Append('\n');
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement child in element.EnumerateArray())
                {
                    CollectStrings(child, sb, depth + 1);
                }

                break;
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    CollectStrings(property.Value, sb, depth + 1);
                }

                break;
        }
    }

    private static bool LooksLikeId(string value) =>
        Guid.TryParse(value, out _) || (value.Length is 7 or 9 && value[0] == '#');
}
