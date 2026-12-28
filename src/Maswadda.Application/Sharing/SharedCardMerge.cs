using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Sharing;

/// <summary>
/// Puts a guest's edit into the owner's card. The guest saw only a part of the card, so only what differs from what was
/// shown is taken over; everything that <see cref="SharedCards"/> held back stays as it is. What is taken over is made
/// so that the owner's computer does nothing by itself because of it.
/// </summary>
internal static partial class SharedCardMerge
{
    /// <summary>The owner's card after the edit, or null when the edit does not make a card of the same kind.</summary>
    /// <param name="shown">What the guest was sent of <paramref name="original"/>.</param>
    /// <param name="edit">The guest's version, already cleaned.</param>
    public static CanvasItem? Merge(CanvasItem original, SharedCard shown, SharedCard edit, IReadOnlySet<Guid> onPad, DateTimeOffset now)
    {
        if (SharedCards.TypeOf(shown) is not { } type || SharedCards.TypeOf(edit) != type)
        {
            return null;
        }

        CardMetadata metadata = CardMetadata.Parse(original.Metadata);
        string? text = original.TextContent;
        if (edit.Text != shown.Text)
        {
            if (!TryMergeText(type, original.TextContent, shown.Text, edit.Text, out text))
            {
                return null;
            }

            // The page of a new address would be loaded without a click.
            metadata = type == CanvasItemType.Link ? LinkViews.With(metadata, LinkView.Summary) : metadata;
        }

        if (edit.Due != shown.Due)
        {
            metadata = metadata.WithText(TaskDue.MetadataName, edit.Due);
        }

        if (edit.Fit != shown.Fit)
        {
            metadata = metadata.WithText(MediaFits.MetadataName, edit.Fit);
        }

        if (edit.In != shown.In)
        {
            metadata = CardGraph.PanelRules.With(metadata, edit.In);
        }

        CardMetadata before = CardMetadata.Parse(original.Metadata);
        metadata = metadata with
        {
            Frame = edit.Frame == shown.Frame ? metadata.Frame : edit.Frame,
            Direction = edit.Direction == shown.Direction ? metadata.Direction : edit.Direction,
            Reactions = metadata.ReactionsHidden || (edit.Reactions ?? []).SequenceEqual(shown.Reactions ?? []) ? metadata.Reactions : ReactionsOf(edit)
        };
        CanvasRect place = original.Bounds;
        CanvasItem merged = CanvasItem.Rehydrate(
            original.Id,
            original.BoardId,
            original.ItemType,
            edit.Title == shown.Title ? original.Title : GuardAddresses(edit.Title ?? string.Empty, shown.Title),
            text,
            original.StorageMode,
            original.FilePath,
            original.OriginalFileName,
            original.MimeType,
            original.FileSizeBytes,
            original.DurationMs,
            CanvasRect.Create(Pick(edit.X, shown.X, place.X), Pick(edit.Y, shown.Y, place.Y), Pick(edit.W, shown.W, place.Width), Pick(edit.H, shown.H, place.Height)),
            Pick(edit.Z, shown.Z, original.ZIndex),
            Pick(edit.Accent, shown.Accent, original.AccentColor),
            original.CreatedAt,
            now,
            Pick(edit.Minimal, shown.Minimal, original.IsMinimal),
            Pick((ItemTextAlignment)edit.Align, (ItemTextAlignment)shown.Align, original.TextAlignment),
            Pick(edit.Font, shown.Font, original.FontFamily),
            Pick(edit.FontSize, shown.FontSize, original.FontSize),
            Pick(edit.Bold, shown.Bold, original.IsBold),
            Pick(edit.Italic, shown.Italic, original.IsItalic),
            Pick(edit.Color, shown.Color, original.TextColor),
            Pick(edit.Back, shown.Back, original.BackgroundColor),
            Pick(edit.Folded, shown.Folded, original.IsCollapsed),
            Pick(edit.Task, shown.Task, original.IsTask),
            Pick(edit.Done, shown.Done, original.IsTaskDone),
            Pick(edit.Border, shown.Border, original.BorderColor),
            Pick(edit.Language, shown.Language, original.CodeLanguage),
            Pick(edit.LineNumbers, shown.LineNumbers, original.ShowCodeLineNumbers),
            Pick(edit.Marker, shown.Marker, original.BulletMarkerStyle),
            metadata.ToJson() is var stored && stored == before.ToJson() ? original.Metadata : stored);

        // What cannot be shown to guests any more would lock everybody but the owner out of the card.
        return SharedCards.TypeOf(SharedCards.From(merged, onPad, null)) == type ? merged : null;

        static T Pick<T>(T edit, T shown, T original) => EqualityComparer<T>.Default.Equals(edit, shown) ? original : edit;
    }

    /// <summary>A card a guest made. Cleaning has already left out what an ordinary card may not have.</summary>
    public static CanvasItem? New(SharedCard card, Guid boardId, DateTimeOffset now)
    {
        if (SharedCards.TypeOf(card) is not { } type || SharedCards.HasFile(type) || !TryMergeText(type, null, null, card.Text, out string? text))
        {
            return null;
        }

        return SharedCards.ToItem(card with { Text = text, Title = GuardAddresses(card.Title ?? string.Empty, null), Milliseconds = null }, card.Id, boardId, now, null);
    }

    private static List<CardReaction> ReactionsOf(SharedCard card) => [.. (card.Reactions ?? []).Select(r => new CardReaction(r.Emoji, r.Count))];

    private static bool TryMergeText(CanvasItemType type, string? original, string? shown, string? edit, out string? merged)
    {
        if (SharedCards.DataNames(type) is not { } names)
        {
            merged = edit is null ? null : MergeString(original, shown, edit, isAddress: type == CanvasItemType.Link);
            return true;
        }

        merged = null;
        if (edit is null)
        {
            // Only text can be emptied; a table without data is no edit.
            return shown is null && original is null;
        }

        try
        {
            if (JsonNode.Parse(edit) is not JsonObject after)
            {
                return false;
            }

            JsonObject? before = Read(shown);
            JsonObject result = MergeObject(Read(original), before, after, names);
            if (type == CanvasItemType.Mermaid)
            {
                // Drawing can load pictures from the web: the owner decides that with a click on Preview.
                result["viewMode"] = nameof(MermaidViewMode.Source);
            }

            if (original is null)
            {
                foreach (string added in new[] { "playSound", "source" }.Where(n => !result.ContainsKey(n) && after.ContainsKey(n)))
                {
                    result[added] = after[added]!.DeepClone();
                }
            }

            merged = result.ToJsonString(ElementJson.Options);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static JsonObject? Read(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;

    /// <summary>Properties that were not sent keep their value; one that was sent and is missing in the edit was taken out.</summary>
    private static JsonObject MergeObject(JsonObject? original, JsonObject? shown, JsonObject edit, IReadOnlySet<string> names)
    {
        var result = new JsonObject();
        foreach ((string name, JsonNode? value) in original ?? [])
        {
            string? edited = Find(edit, name);
            if (!names.Contains(name) || (edited is null && Find(shown, name) is null))
            {
                result[name] = value?.DeepClone();
            }
            else if (edited is not null)
            {
                result[name] = name.Equals("scores", StringComparison.OrdinalIgnoreCase)
                    ? MergeScores(value as JsonObject, Get(shown, name) as JsonObject, edit[edited] as JsonObject)
                    : MergeNode(value, Get(shown, name), edit[edited], names, name);
            }
        }

        foreach ((string name, JsonNode? value) in edit)
        {
            if (names.Contains(name) && Find(result, name) is null)
            {
                result[name] = name.Equals("scores", StringComparison.OrdinalIgnoreCase) ? value?.DeepClone() : MergeNode(null, null, value, names, name);
            }
        }

        return result;
    }

    /// <summary>Its names are ids of criteria, not names of the allow list.</summary>
    private static JsonObject MergeScores(JsonObject? original, JsonObject? shown, JsonObject? edit)
    {
        var result = edit?.DeepClone() as JsonObject ?? [];
        foreach ((string name, JsonNode? value) in original ?? [])
        {
            if (shown?.ContainsKey(name) != true && !result.ContainsKey(name))
            {
                result[name] = value?.DeepClone();
            }
        }

        return result;
    }

    private static JsonNode? MergeNode(JsonNode? original, JsonNode? shown, JsonNode? edit, IReadOnlySet<string> names, string name)
    {
        if (original is not null && JsonNode.DeepEquals(shown, edit))
        {
            return original.DeepClone();
        }

        return edit switch
        {
            JsonObject after => MergeObject(original as JsonObject, shown as JsonObject, after, names),
            JsonArray after => MergeArray(original as JsonArray, shown as JsonArray, after, names, name),
            JsonValue after when after.GetValueKind() == JsonValueKind.String =>
                MergeString(TextOf(original), TextOf(shown), after.GetValue<string>(), isAddress: name.Equals("website", StringComparison.OrdinalIgnoreCase)),
            _ => edit?.DeepClone()
        };
    }

    private static JsonArray MergeArray(JsonArray? original, JsonArray? shown, JsonArray edit, IReadOnlySet<string> names, string name)
    {
        // What was sent has the same length as what is stored, except lists of ids, from which unknown ones are left out.
        if (original is null || shown is null || original.Count != shown.Count)
        {
            return new JsonArray([.. edit.Select(e => MergeNode(null, null, e, names, name))]);
        }

        int[] from = Match(shown, edit);
        return new JsonArray([.. edit.Select((e, i) => from[i] < 0 ? MergeNode(null, null, e, names, name) : MergeNode(original[from[i]], shown[from[i]], e, names, name))]);
    }

    /// <summary>For each part of the edit, the part it was: by its id, else unchanged parts in their order, else the place when nothing was added or removed.</summary>
    private static int[] Match(JsonArray shown, JsonArray edit)
    {
        List<string> before = [.. shown.Select(Key)], after = [.. edit.Select(Key)];
        int[] from = Aligned(before, after);
        for (int i = 0; i < from.Length; i++)
        {
            if (from[i] < 0 && IdOf(edit[i]) is { } id && shown.Select(IdOf).ToList() is var ids && ids.Count(s => s == id) == 1)
            {
                from[i] = ids.IndexOf(id);
            }
            else if (from[i] < 0 && shown.Count == edit.Count && IdOf(edit[i]) is null && !from.Contains(i))
            {
                from[i] = i;
            }
        }

        return from;

        static string Key(JsonNode? node) => node?.ToJsonString() ?? "null";
        static string? IdOf(JsonNode? node) => TextOf(Get(node as JsonObject, "id"));
    }

    private static string? Find(JsonObject? data, string name)
    {
        if (data is null || data.ContainsKey(name))
        {
            return data is null ? null : name;
        }

        return data.Select(p => p.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static JsonNode? Get(JsonObject? data, string name) => Find(data, name) is { } key ? data![key] : null;

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string MergeString(string? original, string? shown, string edit, bool isAddress)
    {
        if (original is not null && edit == shown)
        {
            return original;
        }

        string guarded = isAddress ? Guard(edit) : GuardAddresses(edit, shown);
        if (original is null || shown is null || SharedCards.CleanString(original) != shown)
        {
            return guarded;
        }

        string restored = Restore(original, shown, guarded);

        // Whatever happened above: guests see exactly what they wrote, and nothing that was held back.
        return SharedCards.CleanString(restored) == SharedCards.CleanString(guarded) ? restored : guarded;
    }

    /// <summary>
    /// Words that held something back (the password in an address, the target of a card link) get it back, but only when
    /// the whole word is unchanged: an address that leads somewhere else must not get the password of the old one.
    /// </summary>
    private static string Restore(string original, string shown, string edit)
    {
        List<string> stored = [.. Words(original).Select(w => w.Value).Where(w => SharedCards.CleanString(w).Length > 0)];
        List<string> before = [.. Words(shown).Select(w => w.Value)];
        if (stored.Count != before.Count || stored.SequenceEqual(before))
        {
            return edit;
        }

        List<Match> after = [.. Words(edit)];
        int[] from = Aligned(before, [.. after.Select(w => w.Value)]);
        var result = new StringBuilder(edit.Length + 100);
        int at = 0;
        for (int i = 0; i < after.Count; i++)
        {
            result.Append(edit, at, after[i].Index - at).Append(from[i] < 0 ? after[i].Value : stored[from[i]]);
            at = after[i].Index + after[i].Length;
        }

        return result.Append(edit, at, edit.Length - at).ToString();

        static IEnumerable<Match> Words(string text) => Word().Matches(text);
    }

    /// <summary>For each new part the old part it is, or -1: the common start and end, and the longest common row in between.</summary>
    private static int[] Aligned(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        const long MaxTable = 4_000_000;
        int[] from = new int[after.Count];
        Array.Fill(from, -1);
        int start = 0;
        while (start < before.Count && start < after.Count && before[start] == after[start])
        {
            from[start] = start++;
        }

        int end = 0;
        while (end < before.Count - start && end < after.Count - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
            from[^end] = before.Count - end;
        }

        int rows = before.Count - start - end, columns = after.Count - start - end;
        if (rows == 0 || columns == 0 || (long)rows * columns > MaxTable)
        {
            return from;
        }

        int[,] longest = new int[rows + 1, columns + 1];
        for (int r = rows - 1; r >= 0; r--)
        {
            for (int c = columns - 1; c >= 0; c--)
            {
                longest[r, c] = before[start + r] == after[start + c] ? longest[r + 1, c + 1] + 1 : Math.Max(longest[r + 1, c], longest[r, c + 1]);
            }
        }

        for (int r = 0, c = 0; r < rows && c < columns;)
        {
            if (before[start + r] == after[start + c])
            {
                from[start + c++] = start + r++;
            }
            else if (longest[r + 1, c] >= longest[r, c + 1])
            {
                r++;
            }
            else
            {
                c++;
            }
        }

        return from;
    }

    /// <summary>
    /// Maswadda fills <c>{{name}}</c> in when the owner clicks an address, so a guest could have the value sent to
    /// themselves. In addresses that a guest wrote, the braces are only characters.
    /// </summary>
    private static string GuardAddresses(string edit, string? shown)
    {
        if (!edit.Contains("{{", StringComparison.Ordinal))
        {
            return edit;
        }

        HashSet<string> known = [.. Address().Matches(shown ?? string.Empty).Select(m => m.Value)];
        return Address().Replace(edit, m => known.Contains(m.Value) ? m.Value : Guard(m.Value));
    }

    private static string Guard(string address) => address.Replace("{{", "%7B%7B", StringComparison.Ordinal).Replace("}}", "%7D%7D", StringComparison.Ordinal);

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    [GeneratedRegex(@"[^\s()\[\]<>""']*(?:://|mailto:)(?:\{\{[^{}\r\n]*\}\}|\S)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
