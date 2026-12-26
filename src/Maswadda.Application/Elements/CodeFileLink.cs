using System.Text.Json;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.Elements;

/// <summary>
/// The file on this computer that a Code card shows. It is in the card's metadata and not in its file path, because a file
/// path is given to MCP clients, offers to run the file, and follows a copy; this does none of that.
/// </summary>
/// <param name="Card">The id of the card it was made for: a copy keeps the text, but not the file.</param>
/// <param name="Path">The full path.</param>
/// <param name="Format">How the file is written, and what it held when it was last read or saved.</param>
/// <param name="TextHash">Of the text with "\n" line ends then.</param>
public sealed record CodeFileLink(string Card, string Path, TextFileFormat Format, string TextHash)
{
    public const string MetadataName = "sourceFile";

    public static CodeFileLink For(Guid card, string path, string text, TextFileFormat format) => new(Name(card), path, format, HashOf(text));

    /// <summary>The language of a file by its name; for one that is not known its type (".proto"), as when it is typed in the list.</summary>
    public static string LanguageOf(string fileName)
    {
        string id = CodeLanguages.IdOf(fileName);
        return CodeLanguages.All.Any(l => l.Id == id) ? id
            : System.IO.Path.GetExtension(fileName) is { Length: > 1 and <= 16 } type ? type.ToLowerInvariant() : CodeLanguages.PlainText;
    }

    /// <summary>The card's own file, or null.</summary>
    public static CodeFileLink? Of(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Metadata is not { } stored || !stored.Contains(MetadataName, StringComparison.Ordinal) || CardMetadata.Parse(stored).GetText(MetadataName) is not { } text)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CodeFileLink>(text) is { Path.Length: > 0, Format: not null } link && link.Card == Name(card.Id) ? link : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public CardMetadata In(CardMetadata metadata) => metadata.WithText(MetadataName, JsonSerializer.Serialize(this));

    public bool IsSameText(string? text) => HashOf(text ?? string.Empty) == TextHash;

    private static string HashOf(string text) => TextFile.HashOf(System.Text.Encoding.Unicode.GetBytes(TextFile.OneLineEnd(text)));

    // Without dashes: copying cards together replaces the usual form of their ids in the metadata by those of the copies.
    private static string Name(Guid card) => card.ToString("N");
}
