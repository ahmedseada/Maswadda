using System.Text;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp;

/// <summary>
/// Serializes a board as Markdown in topological order (roots of the connection graph first, children after their
/// parent, then unconnected cards by position; the cards of a panel come after it), or gathers it into an agent-ready coding spec (pad-to-spec) without a
/// model: the MCP client writes the actual plan from it.
/// </summary>
public static class BoardMarkdownExporter
{
    /// <summary>
    /// The cards in reading order: graph roots by position, depth-first children, then the rest by position. The cards of a panel
    /// are read inside it.
    /// </summary>
    public static IReadOnlyList<(CanvasItem Card, int Depth)> Order(BoardSnapshot snapshot)
    {
        Dictionary<Guid, CanvasItem> byId = snapshot.Items.ToDictionary(i => i.Id);
        ILookup<Guid, Guid> children = snapshot.Connections
            .Where(c => byId.ContainsKey(c.SourceItemId) && byId.ContainsKey(c.TargetItemId))
            .ToLookup(c => c.SourceItemId, c => c.TargetItemId);
        HashSet<Guid> hasParent = [.. snapshot.Connections.Select(c => c.TargetItemId)];
        var ordered = new List<(CanvasItem, int)>();
        var seen = new HashSet<Guid>();

        Dictionary<Guid, Guid> panels = snapshot.Items.Select(i => (i.Id, Panel: PanelRules.PanelOf(i)))
            .Where(i => i.Panel is { } panel && byId.GetValueOrDefault(panel)?.ItemType == CanvasItemType.Panel).ToDictionary(i => i.Id, i => i.Panel!.Value);

        void Visit(CanvasItem card, int depth, Guid? inside = null)
        {
            if ((panels.TryGetValue(card.Id, out Guid panel) && panel != inside) || !seen.Add(card.Id))
            {
                return;
            }

            ordered.Add((card, depth));
            foreach (CanvasItem held in PanelRules.CardsIn(snapshot.Items, card.Id).Where(c => panels.ContainsKey(c.Id)))
            {
                Visit(held, depth + 1, card.Id);
            }

            foreach (CanvasItem child in children[card.Id].Select(id => byId[id]).OrderBy(c => c.Bounds.Y).ThenBy(c => c.Bounds.X))
            {
                Visit(child, depth + 1, inside);
            }
        }

        IEnumerable<CanvasItem> byPosition = snapshot.Items.OrderBy(i => i.Bounds.Y).ThenBy(i => i.Bounds.X);
        foreach (CanvasItem root in byPosition.Where(i => !hasParent.Contains(i.Id) && children[i.Id].Any()))
        {
            Visit(root, 0);
        }

        foreach (CanvasItem rest in byPosition)
        {
            Visit(rest, 0);
        }

        return ordered;
    }

    /// <summary>The board as Markdown. <paramref name="mediaText"/> holds OCR/transcript text by card id, when gathered.</summary>
    public static string ToMarkdown(BoardSnapshot snapshot, IReadOnlyDictionary<Guid, string>? mediaText = null)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(snapshot.Board.Title);
        if (!string.IsNullOrWhiteSpace(snapshot.Board.Description))
        {
            sb.AppendLine().AppendLine(snapshot.Board.Description);
        }

        foreach ((CanvasItem card, int depth) in Order(snapshot))
        {
            sb.AppendLine();
            AppendCard(sb, card, Math.Min(depth, 3) + 2, mediaText);
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>The board gathered into a coding spec: goal, requirements (tasks), notes, code, media text, links, acceptance criteria.</summary>
    public static string ToCodingSpec(BoardSnapshot snapshot, IReadOnlyDictionary<Guid, string>? mediaText = null)
    {
        IReadOnlyList<CanvasItem> cards = [.. Order(snapshot).Select(o => o.Card)];
        var sb = new StringBuilder();
        sb.Append("# Coding spec: ").AppendLine(snapshot.Board.Title);
        sb.AppendLine();
        sb.AppendLine("> Gathered by Maswadda from the board's cards (no model involved). Write the implementation plan from it.");

        sb.AppendLine().AppendLine("## Goal");
        sb.AppendLine(string.IsNullOrWhiteSpace(snapshot.Board.Description) ? snapshot.Board.Title : snapshot.Board.Description);

        List<string> requirements = [];
        foreach (CanvasItem card in cards)
        {
            if (card.IsTask)
            {
                requirements.Add($"- [{(card.IsTaskDone ? "x" : " ")}] {card.Title}");
            }

            if (card.ItemType == CanvasItemType.TaskList)
            {
                requirements.AddRange(TaskLines(card.TextContent));
            }
        }

        AppendSection(sb, "Requirements", requirements);
        AppendSection(sb, "Notes", cards
            .Where(c => c.ItemType is CanvasItemType.Text or CanvasItemType.BulletList or CanvasItemType.TreeView or CanvasItemType.Markdown or CanvasItemType.Callout)
            .Select(c => CardMarkdown(c, 3, mediaText)));
        AppendSection(sb, "Code", cards.Where(c => c.ItemType == CanvasItemType.Code).Select(c => CardMarkdown(c, 3, mediaText)));
        AppendSection(sb, "From images and voice notes", cards
            .Where(c => mediaText is not null && mediaText.ContainsKey(c.Id))
            .Select(c => $"### {c.Title} ({c.ItemType})\n\n{mediaText![c.Id].Trim()}"));
        AppendSection(sb, "References", cards
            .Where(c => c.ItemType is CanvasItemType.Link or CanvasItemType.FolderShortcut or CanvasItemType.File or CanvasItemType.EmbedBrowser)
            .Select(c => $"- {LinkLine(c)}"));

        List<string> acceptance = [.. requirements.Where(r => r.StartsWith("- [ ]", StringComparison.Ordinal)).Select(r => "- " + r[6..].Trim() + " works and is covered by a test")];
        AppendSection(sb, "Acceptance criteria", acceptance.Count > 0 ? acceptance : ["- The behaviour described above works, builds cleanly and is covered by tests"]);
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    // WAVE2-MERGE: B1 builds the extensible "Copy with format" Markdown formatter (one method per type); switch
    // AppendCard/CardMarkdown to it so board export and Copy with format produce the same Markdown.
    public static string CardMarkdown(CanvasItem card, int headingLevel, IReadOnlyDictionary<Guid, string>? mediaText = null)
    {
        var sb = new StringBuilder();
        AppendCard(sb, card, headingLevel, mediaText);
        return sb.ToString().TrimEnd();
    }

    private static void AppendCard(StringBuilder sb, CanvasItem card, int level, IReadOnlyDictionary<Guid, string>? mediaText)
    {
        string task = card.IsTask ? (card.IsTaskDone ? "[x] " : "[ ] ") : string.Empty;
        sb.Append(new string('#', Math.Clamp(level, 1, 6))).Append(' ').Append(task).AppendLine(card.Title);
        string body = Body(card);
        if (body.Length > 0)
        {
            sb.AppendLine().AppendLine(body);
        }

        if (mediaText is not null && mediaText.TryGetValue(card.Id, out string? extracted) && !string.IsNullOrWhiteSpace(extracted))
        {
            sb.AppendLine().Append("> ").AppendLine(extracted.Trim().Replace("\n", "\n> ", StringComparison.Ordinal));
        }
    }

    private static string Body(CanvasItem card)
    {
        string text = (card.TextContent ?? string.Empty).Trim();
        return card.ItemType switch
        {
            CanvasItemType.Secret => "(secret — hidden)",
            CanvasItemType.Mail => "(mail — read in Outlook, not kept here)",
            CanvasItemType.Environment or CanvasItemType.Account => string.Empty,
            CanvasItemType.Chat => "(chat — private)",
            CanvasItemType.ClipboardShelf => "(clipboard shelf — private)",
            CanvasItemType.Command => "(command — private)",
            CanvasItemType.Terminal => "(terminal — private)",
            CanvasItemType.TestServer => "(test server — private)",
            CanvasItemType.Ssh => "(ssh — private)",
            CanvasItemType.TeamsChat => "(teams chat — private)",
            CanvasItemType.TodoFinder => "(TODO finder — private)",
            CanvasItemType.LoadTest => "(load test — private)",
            CanvasItemType.Deploy => "(deploy — private)",
            CanvasItemType.RequestChain => "(request chain — private)",
            CanvasItemType.Event => EventElementCore.Load(card.TextContent).ToPlainText(),
            CanvasItemType.Hook => HookElementCore.Load(card.TextContent).ToPlainText(),
            CanvasItemType.AgenticCode => "(job of a coding agent — private)",
            CanvasItemType.Repository => Elements.RepositoryElementCore.Load(text).ToPlainText(),
            CanvasItemType.Project => Elements.ProjectElementCore.Load(text).ToPlainText(),
            CanvasItemType.Database => MarkdownBlocks.Fence(DatabaseElementCore.Load(card.TextContent).ToPlainText(), "sql"),
            CanvasItemType.ApiRequest => ApiRequestElementCore.Load(text).ToMarkdown(string.Empty).Trim(),
            CanvasItemType.Ruler => RulerElementCore.Load(text).ToPlainText(),
            CanvasItemType.ScreenGif or CanvasItemType.Panel => string.Empty,
            CanvasItemType.ExplainError => ExplainErrorElementCore.Load(text).ToMarkdown(string.Empty).Trim(),
            CanvasItemType.Assumptions => AssumptionsElementCore.Load(text).ToMarkdown(string.Empty),
            CanvasItemType.Steps => StepsElementCore.Load(text).ToMarkdown(string.Empty),
            CanvasItemType.Phases => PhasesElementCore.Load(text).ToMarkdown(string.Empty),
            CanvasItemType.Calc => MarkdownBlocks.Fence(text),
            CanvasItemType.McpTool => McpToolElementCore.Load(text).Request(), // its answer can be private
            CanvasItemType.Code when string.Equals(card.CodeLanguage, "markdown", StringComparison.OrdinalIgnoreCase) => text,
            CanvasItemType.Code => $"```{card.CodeLanguage ?? string.Empty}\n{text}\n```",
            CanvasItemType.BulletList => string.Join('\n', Lines(text).Select(l => "- " + l.Trim())),
            CanvasItemType.TaskList => string.Join('\n', TaskLines(text)),
            CanvasItemType.TreeView => string.Join('\n', Lines(text).Select(TreeLine)),
            CanvasItemType.Link or CanvasItemType.EmbedBrowser or CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut or CanvasItemType.File
                or CanvasItemType.Pdf or CanvasItemType.Audio or CanvasItemType.Video => LinkLine(card),
            CanvasItemType.Image => $"![{card.Title}]({ToUri(card.FilePath)})",
            _ => text
        };
    }

    private static IEnumerable<string> Lines(string? text) =>
        (text ?? string.Empty).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0);

    private static IEnumerable<string> TaskLines(string? text) =>
        Lines(text).Select(l =>
        {
            string t = l.Trim();
            bool done = t.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            bool open = t.StartsWith("[ ]", StringComparison.Ordinal);
            return $"- [{(done ? "x" : " ")}] {(done || open ? t[3..].Trim() : t)}";
        });

    private static string TreeLine(string line)
    {
        int indent = line.TakeWhile(c => c == ' ' || c == '\t').Sum(c => c == '\t' ? 2 : 1);
        return new string(' ', indent / 2 * 2) + "- " + line.Trim();
    }

    private static string LinkLine(CanvasItem card)
    {
        string target = card.ItemType is CanvasItemType.Link or CanvasItemType.EmbedBrowser
            ? (card.TextContent ?? string.Empty).Trim()
            : ToUri(card.FilePath ?? card.TextContent);
        return target.Length == 0 ? card.Title : $"[{card.Title}]({target})";
    }

    private static string ToUri(string? path) => string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace(" ", "%20", StringComparison.Ordinal);

    private static void AppendSection(StringBuilder sb, string heading, IEnumerable<string> lines)
    {
        List<string> list = [.. lines.Where(l => !string.IsNullOrWhiteSpace(l))];
        if (list.Count == 0)
        {
            return;
        }

        sb.AppendLine().Append("## ").AppendLine(heading);
        bool bullets = list.All(l => l.StartsWith("- ", StringComparison.Ordinal));
        sb.AppendLine(string.Join(bullets ? "\n" : "\n\n", list));
    }
}
