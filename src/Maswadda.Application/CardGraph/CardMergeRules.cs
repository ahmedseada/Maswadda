using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// Pure union rules for combining several cards into one survivor without losing content: list rows are unioned
/// (task rows stay done when done in any copy), free text is appended under a clear separator unless one copy already
/// contains the other, colours fill in where the survivor has none, and the card-level task stays open unless every
/// task copy is done. Shared by the near-duplicate merge and the combine/split ("Convert to") commands.
/// </summary>
public static class CardMergeRules
{
    // WAVE2-MERGE: the list formats below are main's line formats ("[x] row", indented tree lines). When F's element
    // cores own the stored format, parse/serialise rows through the TaskList/BulletList/TreeView cores instead.

    /// <summary>Separator line placed above text appended from another card.</summary>
    public static string Separator(string title) => $"─── merged from “{title}” ───";

    /// <summary>How a card type stores its content, which decides how it can absorb another card.</summary>
    public static MergeContentKind KindOf(CanvasItemType type) => type switch
    {
        CanvasItemType.Text or CanvasItemType.Code or CanvasItemType.Markdown or CanvasItemType.Callout
            or CanvasItemType.SectionHeader => MergeContentKind.FreeText,
        CanvasItemType.TaskList or CanvasItemType.BulletList or CanvasItemType.TreeView => MergeContentKind.List,
        CanvasItemType.Image or CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf
            or CanvasItemType.File or CanvasItemType.Gif or CanvasItemType.Sticker
            or CanvasItemType.VideoSticker => MergeContentKind.FileWithCaption,
        CanvasItemType.Link or CanvasItemType.EmbedBrowser => MergeContentKind.WebLink,
        CanvasItemType.Secret => MergeContentKind.Secret,
        _ => MergeContentKind.Reference
    };

    /// <summary>
    /// Null when <paramref name="others"/> can be merged into <paramref name="survivor"/> without losing anything;
    /// otherwise a short reason to show the user (e.g. two different files, or a secret card).
    /// </summary>
    public static string? CheckMergeable(CanvasItem survivor, IReadOnlyList<CanvasItem> others)
    {
        ArgumentNullException.ThrowIfNull(survivor);
        ArgumentNullException.ThrowIfNull(others);
        if (others.Count == 0)
        {
            return "Pick at least two cards to merge.";
        }

        MergeContentKind target = KindOf(survivor.ItemType);
        if (target == MergeContentKind.Secret || others.Any(o => KindOf(o.ItemType) == MergeContentKind.Secret))
        {
            return "Secret cards are never merged.";
        }

        foreach (CanvasItem other in others)
        {
            if (other.Id == survivor.Id)
            {
                return "A card cannot be merged into itself.";
            }

            MergeContentKind kind = KindOf(other.ItemType);
            bool sameContent = string.Equals(Normalize(other.TextContent), Normalize(survivor.TextContent), StringComparison.Ordinal);
            switch (kind)
            {
                case MergeContentKind.FileWithCaption when !SameFile(survivor, other):
                    return $"“{other.Title}” holds a file of its own. Keep it as the merged card, or merge only cards without different files.";
                case MergeContentKind.WebLink when target is not (MergeContentKind.FreeText or MergeContentKind.List)
                                                   && !(KindOf(survivor.ItemType) == MergeContentKind.WebLink && sameContent):
                    return $"“{other.Title}” links to another address. Merge it into a text or list card instead.";
                case MergeContentKind.Reference when !(other.ItemType == survivor.ItemType && sameContent):
                    return $"“{other.Title}” is a {other.ItemType} card with its own target or data; it can only merge with an identical {other.ItemType} card.";
            }

            if (target is MergeContentKind.WebLink or MergeContentKind.Reference
                && kind is MergeContentKind.FreeText or MergeContentKind.List
                && !string.IsNullOrWhiteSpace(other.TextContent)
                && !Contains(survivor.TextContent, other.TextContent))
            {
                return $"A {survivor.ItemType} card cannot hold the text of “{other.Title}”. Keep the text card as the merged card.";
            }
        }

        return null;
    }

    /// <summary>
    /// The survivor's new state: content union, title, task state, colours and size, at the survivor's position.
    /// Call <see cref="CheckMergeable"/> first. <paramref name="plainText"/> renders a non-list card as text.
    /// </summary>
    public static CanvasItem Merge(
        CanvasItem survivor,
        IReadOnlyList<CanvasItem> others,
        Func<CanvasItem, string?> plainText,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(survivor);
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(plainText);

        List<CanvasItem> all = [survivor, .. others];
        double width = all.Max(i => i.Bounds.Width);
        double height = all.Max(i => i.Bounds.Height);
        CanvasItem merged = CanvasItemCopy.With(
            survivor,
            bounds: CanvasRect.Create(survivor.Bounds.X, survivor.Bounds.Y, width, height),
            updatedAt: now);

        merged.UpdateText(MergeContent(survivor, others, plainText), now);

        string title = PickTitle(all);
        if (!string.Equals(title, merged.Title, StringComparison.Ordinal))
        {
            merged.Rename(title, now);
        }

        (bool isTask, bool isTaskDone) = MergeTaskState(all);
        merged.SetTask(isTask, now);
        merged.SetTaskDone(isTask && isTaskDone, now);

        merged.SetAccentColor(FirstColor(all, i => i.AccentColor), now);
        merged.SetTextColor(FirstColor(all, i => i.TextColor), now);
        merged.SetBackgroundColor(FirstColor(all, i => i.BackgroundColor), now);
        merged.SetBorderColor(FirstColor(all, i => i.BorderColor), now);
        if (string.IsNullOrWhiteSpace(merged.CodeLanguage))
        {
            merged.SetCodeLanguage(all.Select(i => i.CodeLanguage).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)), now);
        }

        merged.SetZIndex(all.Max(i => i.ZIndex), now);
        return merged;
    }

    /// <summary>The survivor's merged content (see the class summary for the rules).</summary>
    public static string? MergeContent(CanvasItem survivor, IReadOnlyList<CanvasItem> others, Func<CanvasItem, string?> plainText)
    {
        ArgumentNullException.ThrowIfNull(survivor);
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(plainText);

        return survivor.ItemType switch
        {
            CanvasItemType.TaskList => MergeTaskRows(survivor, others, plainText),
            CanvasItemType.BulletList => MergeBulletRows(survivor, others, plainText),
            CanvasItemType.TreeView => MergeTreeLines(survivor, others, plainText),
            _ when KindOf(survivor.ItemType) is MergeContentKind.FreeText or MergeContentKind.FileWithCaption
                => MergeFreeText(survivor, others, plainText),
            _ => survivor.TextContent
        };
    }

    /// <summary>
    /// Card-level task flag of a merge: a task when any card is one; done only when every task card is done
    /// (an open copy wins a conflict, so nothing is marked finished by accident).
    /// </summary>
    public static (bool IsTask, bool IsTaskDone) MergeTaskState(IEnumerable<CanvasItem> cards)
    {
        List<CanvasItem> tasks = cards.Where(c => c.IsTask).ToList();
        return tasks.Count == 0 ? (false, false) : (true, tasks.All(t => t.IsTaskDone));
    }

    /// <summary>First non-empty colour, survivor first (so the survivor's colours win and gaps are filled).</summary>
    public static string? FirstColor(IEnumerable<CanvasItem> cards, Func<CanvasItem, string?> pick) =>
        cards.Select(pick).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));

    /// <summary>
    /// Unions the <c>reactions</c> arrays of card metadata JSON (<c>{"reactions":[{"emoji":"👍","count":2}]}</c>),
    /// keeping each emoji once with its highest count, in first-seen order. Other properties come from the first
    /// readable object. Returns null when there is nothing to store.
    /// </summary>
    public static string? MergeReactionsJson(IEnumerable<string?> metadataJsons)
    {
        ArgumentNullException.ThrowIfNull(metadataJsons);
        JsonObject? baseObject = null;
        var order = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (string? json in metadataJsons)
        {
            JsonObject? obj = TryParseObject(json);
            if (obj is null)
            {
                continue;
            }

            baseObject ??= obj;
            if (obj["reactions"] is not JsonArray reactions)
            {
                continue;
            }

            foreach (JsonNode? node in reactions)
            {
                string? emoji = (node?["emoji"] as JsonValue)?.TryGetValue(out string? e) == true ? e?.Trim() : null;
                int count = (node?["count"] as JsonValue)?.TryGetValue(out int c) == true ? c : 1;
                if (string.IsNullOrEmpty(emoji) || count <= 0)
                {
                    continue;
                }

                if (!counts.TryGetValue(emoji, out int existing))
                {
                    order.Add(emoji);
                    counts[emoji] = count;
                }
                else if (count > existing)
                {
                    counts[emoji] = count;
                }
            }
        }

        if (baseObject is null)
        {
            return null;
        }

        var merged = new JsonArray();
        foreach (string emoji in order)
        {
            merged.Add(new JsonObject { ["emoji"] = emoji, ["count"] = counts[emoji] });
        }

        baseObject["reactions"] = merged;
        if (merged.Count == 0 && baseObject.Count == 1)
        {
            return null;
        }

        return baseObject.ToJsonString();
    }

    /// <summary>Parses task rows ("[x] text" / "[ ] text"; other lines are open rows).</summary>
    public static IReadOnlyList<(string Text, bool Done)> ParseTaskRows(string? content)
    {
        var rows = new List<(string, bool)>();
        foreach (string raw in SplitLines(content))
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            bool done = trimmed.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            bool open = trimmed.StartsWith("[ ]", StringComparison.Ordinal);
            string text = done || open ? trimmed[3..].Trim() : StripListMarker(trimmed);
            if (text.Length > 0)
            {
                rows.Add((text, done));
            }
        }

        return rows;
    }

    /// <summary>Serialises task rows in the stored "[x] text" format.</summary>
    public static string FormatTaskRows(IEnumerable<(string Text, bool Done)> rows) =>
        string.Join('\n', rows.Select(r => $"{(r.Done ? "[x]" : "[ ]")} {r.Text}"));

    /// <summary>Whitespace-collapsed, case-folded text used to compare rows and texts.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        bool space = false;
        foreach (char ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                space = true;
                continue;
            }

            if (space && sb.Length > 0)
            {
                sb.Append(' ');
            }

            space = false;
            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private static string? MergeTaskRows(CanvasItem survivor, IReadOnlyList<CanvasItem> others, Func<CanvasItem, string?> plainText)
    {
        var rows = new List<(string Text, bool Done)>(ParseTaskRows(survivor.TextContent));
        foreach (CanvasItem other in others)
        {
            IEnumerable<(string Text, bool Done)> incoming = other.ItemType == CanvasItemType.TaskList
                ? ParseTaskRows(other.TextContent)
                : RowsOf(other, plainText).Select(r => (r, false));
            foreach ((string text, bool done) in incoming)
            {
                int index = rows.FindIndex(r => Normalize(r.Text) == Normalize(text));
                if (index < 0)
                {
                    rows.Add((text, done));
                }
                else if (done && !rows[index].Done)
                {
                    rows[index] = (rows[index].Text, true);
                }
            }
        }

        return FormatTaskRows(rows);
    }

    private static string? MergeBulletRows(CanvasItem survivor, IReadOnlyList<CanvasItem> others, Func<CanvasItem, string?> plainText)
    {
        var rows = SplitLines(survivor.TextContent).Select(l => StripListMarker(l.Trim())).Where(l => l.Length > 0).ToList();
        foreach (CanvasItem other in others)
        {
            IEnumerable<string> incoming = other.ItemType == CanvasItemType.TaskList
                ? ParseTaskRows(other.TextContent).Select(r => r.Text)
                : RowsOf(other, plainText);
            foreach (string row in incoming)
            {
                if (!rows.Exists(r => Normalize(r) == Normalize(row)))
                {
                    rows.Add(row);
                }
            }
        }

        return string.Join('\n', rows);
    }

    private static string? MergeTreeLines(CanvasItem survivor, IReadOnlyList<CanvasItem> others, Func<CanvasItem, string?> plainText)
    {
        var lines = SplitLines(survivor.TextContent).Where(l => l.Trim().Length > 0).ToList();
        foreach (CanvasItem other in others)
        {
            IEnumerable<string> incoming = other.ItemType == CanvasItemType.TreeView
                ? SplitLines(other.TextContent).Where(l => l.Trim().Length > 0)
                : RowsOf(other, plainText);
            foreach (string line in incoming)
            {
                if (!lines.Exists(l => Normalize(l) == Normalize(line)))
                {
                    lines.Add(line);
                }
            }
        }

        return string.Join('\n', lines);
    }

    private static string? MergeFreeText(CanvasItem survivor, IReadOnlyList<CanvasItem> others, Func<CanvasItem, string?> plainText)
    {
        string current = survivor.TextContent ?? string.Empty;
        foreach (CanvasItem other in others)
        {
            string incoming = KindOf(other.ItemType) is MergeContentKind.FreeText or MergeContentKind.FileWithCaption
                ? other.TextContent ?? string.Empty
                : BodyOf(other, plainText);
            if (string.IsNullOrWhiteSpace(incoming) || Contains(current, incoming))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(current) || Contains(incoming, current))
            {
                current = incoming;
                continue;
            }

            current = $"{current.TrimEnd()}\n\n{Separator(other.Title)}\n\n{incoming.Trim()}";
        }

        return string.IsNullOrEmpty(current) ? survivor.TextContent : current;
    }

    private static IEnumerable<string> RowsOf(CanvasItem other, Func<CanvasItem, string?> plainText) =>
        SplitLines(BodyOf(other, plainText)).Select(l => StripListMarker(l.Trim())).Where(l => l.Length > 0);

    /// <summary>The plain text of a card without its title line (the provider renders "title\nbody").</summary>
    private static string BodyOf(CanvasItem item, Func<CanvasItem, string?> plainText)
    {
        string text = plainText(item) ?? string.Empty;
        string title = item.Title.Trim();
        if (text.StartsWith(title, StringComparison.Ordinal))
        {
            string rest = text[title.Length..].TrimStart('\r', '\n');
            return rest.Length == 0 ? title : rest;
        }

        return text;
    }

    private static string PickTitle(IReadOnlyList<CanvasItem> all)
    {
        string? named = all.Select(i => i.Title).FirstOrDefault(t => !IsPlaceholderTitle(t));
        return named ?? all[0].Title;
    }

    private static bool IsPlaceholderTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || string.Equals(title.Trim(), "Untitled", StringComparison.OrdinalIgnoreCase);

    private static bool SameFile(CanvasItem a, CanvasItem b) =>
        KindOf(a.ItemType) == MergeContentKind.FileWithCaption
        && ((!string.IsNullOrWhiteSpace(a.FilePath) && string.Equals(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(a.OriginalFileName)
                && string.Equals(a.OriginalFileName, b.OriginalFileName, StringComparison.OrdinalIgnoreCase)
                && a.FileSizeBytes == b.FileSizeBytes));

    private static bool Contains(string? haystack, string? needle)
    {
        string n = Normalize(needle);
        return n.Length == 0 || Normalize(haystack).Contains(n, StringComparison.Ordinal);
    }

    /// <summary>Splits stored content into lines (CRLF or LF).</summary>
    public static IEnumerable<string> SplitLines(string? content) =>
        (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>Removes a leading list marker ("• ", "- ", "* ", "◦ ", …) from a trimmed row.</summary>
    public static string StripListMarker(string line)
    {
        foreach (string marker in (string[])["• ", "- ", "* ", "◦ ", "▪ ", "▸ ", "— ", "✓ "])
        {
            if (line.StartsWith(marker, StringComparison.Ordinal))
            {
                return line[marker.Length..].Trim();
            }
        }

        return line;
    }

    private static JsonObject? TryParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith('{'))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>How a card stores its content, for merge compatibility.</summary>
public enum MergeContentKind
{
    /// <summary>Free text in TextContent (Text, Code and their legacy forms).</summary>
    FreeText = 0,

    /// <summary>Rows in TextContent (task, bullet and tree lists).</summary>
    List = 1,

    /// <summary>A file plus a caption in TextContent.</summary>
    FileWithCaption = 2,

    /// <summary>A URL in TextContent.</summary>
    WebLink = 3,

    /// <summary>A target (pad, folder, app) or structured element data that cannot absorb other text.</summary>
    Reference = 4,

    /// <summary>Never read or merged.</summary>
    Secret = 5
}
