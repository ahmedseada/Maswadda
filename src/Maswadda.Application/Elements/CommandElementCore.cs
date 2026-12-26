using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Command card. Its output is never stored.</summary>
public sealed class CommandElementData
{
    /// <summary>As written, with the names of variables and never their values.</summary>
    public string Command { get; set; } = string.Empty;

    /// <summary>Null for the project folder of the pad.</summary>
    public string? Folder { get; set; }
}

/// <summary>One command and where it runs.</summary>
public sealed class CommandElementCore : ElementCoreBase<CommandElementData>
{
    /// <summary>The Windows shell takes 8,191 characters with its own part.</summary>
    public const int MaxCommand = 8_000;

    public CommandElementCore(CommandElementData? data = null)
        : base(data ?? new CommandElementData())
    {
        Data.Command ??= string.Empty;
        Data.Folder = string.IsNullOrWhiteSpace(Data.Folder) ? null : Data.Folder.Trim();
    }

    public static CommandElementCore Load(string? stored) =>
        new(LoadData(stored, () => new CommandElementData(), text => new CommandElementData { Command = text }));

    public string Command => Data.Command.Trim();

    public bool IsEmpty => Command.Length == 0;

    /// <summary>
    /// Names this command in this folder. A computer remembers the marks that its user wrote or allowed; everything else, from
    /// another person, an agent or a file, has another mark and is asked about.
    /// </summary>
    public string Mark => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Command, Data.Folder })));

    /// <summary>The whole command for a question, with characters that nobody sees written out.</summary>
    public static string Visible(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var shown = new StringBuilder(command.Length);
        foreach (char c in command)
        {
            _ = char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned
                ? shown.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}")
                : shown.Append(c);
        }

        return shown.ToString();
    }

    public override string ToPlainText() => Command;

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + MarkdownBlocks.Fence(Command);
}
