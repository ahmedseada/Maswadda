using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

[JsonConverter(typeof(JsonStringEnumConverter<ShelfEntryKind>))]
public enum ShelfEntryKind
{
    Text,
    Link,
    Picture
}

/// <summary>One thing on the shelf.</summary>
public sealed class ShelfEntry
{
    public string Id { get; set; } = string.Empty;

    public ShelfEntryKind Kind { get; set; }

    /// <summary>The text or the address exactly as it was copied; for a picture its name.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>A picture's file in the vault of the card's pad.</summary>
    public string? File { get; set; }
}

/// <summary>Stored data of a Clipboard Shelf card, the newest entry first.</summary>
public sealed class ClipboardShelfElementData
{
    public List<ShelfEntry> Entries { get; set; } = [];
}

/// <summary>What was put on the shelf by hand: texts, links and pictures, to be copied back with one click.</summary>
public sealed class ClipboardShelfElementCore : ElementCoreBase<ClipboardShelfElementData>
{
    public const int MaxEntries = 500;
    public const int MaxText = 100_000;

    public ClipboardShelfElementCore(ClipboardShelfElementData? data = null)
        : base(data ?? new ClipboardShelfElementData())
    {
        Data.Entries = [.. (Data.Entries ?? []).Where(e => e is { Text: not null } && (e.Kind == ShelfEntryKind.Picture ? !string.IsNullOrWhiteSpace(e.File) : e.Text.Length > 0))];
        ElementIds.EnsureUnique(Data.Entries, e => e.Id, (e, id) => e.Id = id);
    }

    public static ClipboardShelfElementCore Load(string? stored) =>
        new(LoadData(stored, () => new ClipboardShelfElementData(), text => new ClipboardShelfElementData { Entries = [EntryOf(text)] }));

    public IReadOnlyList<ShelfEntry> Entries => Data.Entries;

    /// <summary>Puts a text or link on top; one that is there already comes up. Returns why not, or null.</summary>
    public string? AddText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "There is nothing to keep.";
        }

        if (text.Length > MaxText)
        {
            return $"That text is too long for the shelf: it takes up to {MaxText:N0} characters.";
        }

        ShelfEntry entry = EntryOf(text);
        ShelfEntry? there = Data.Entries.Find(e => e.Kind == entry.Kind && e.Text == entry.Text);
        if (there is not null)
        {
            Data.Entries.Remove(there);
            Data.Entries.Insert(0, there);
            return null;
        }

        return Add(entry);
    }

    /// <param name="file">Its place in the vault.</param>
    public string? AddPicture(string file, string name) => Add(new ShelfEntry { Kind = ShelfEntryKind.Picture, File = file, Text = name });

    public bool IsFull => Data.Entries.Count >= MaxEntries;

    public const string FullNotice = "The shelf is full. Remove something first.";

    public void Remove(string id) => Data.Entries.RemoveAll(e => e.Id == id);

    /// <summary>Moves an entry to the place that <paramref name="index"/> had before.</summary>
    public void Move(string id, int index)
    {
        int from = Data.Entries.FindIndex(e => e.Id == id);
        if (from < 0)
        {
            return;
        }

        ShelfEntry entry = Data.Entries[from];
        Data.Entries.RemoveAt(from);
        Data.Entries.Insert(Math.Clamp(index > from ? index - 1 : index, 0, Data.Entries.Count), entry);
    }

    public override string ToPlainText() => string.Join('\n', Data.Entries.Select(e => e.Text));

    public override string ToMarkdown(string title) =>
        MarkdownBlocks.Heading(title) + string.Join('\n', Data.Entries.Select(e => "- " + e.Text.ReplaceLineEndings(" ")));

    private string? Add(ShelfEntry entry)
    {
        if (IsFull)
        {
            return FullNotice;
        }

        entry.Id = ElementIds.New();
        Data.Entries.Insert(0, entry);
        return null;
    }

    private static ShelfEntry EntryOf(string text) => !text.Trim().Any(char.IsWhiteSpace) && HttpUrl.TryParse(text, assumeHttps: false, out _)
        ? new ShelfEntry { Kind = ShelfEntryKind.Link, Text = text.Trim() }
        : new ShelfEntry { Kind = ShelfEntryKind.Text, Text = text };
}
