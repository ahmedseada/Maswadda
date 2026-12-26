namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Terminal card. What was typed or shown in it is never stored.</summary>
public sealed class TerminalElementData
{
    /// <summary>One of <see cref="TerminalElementCore.Shells"/>; null for the app's default shell.</summary>
    public string? Shell { get; set; }

    /// <summary>Null for the project folder of the pad.</summary>
    public string? Folder { get; set; }
}

/// <summary>
/// Which shell and folder. The text can come from another person, an agent or a file, so a shell is a known name and never a path
/// or a command, and a folder is only a full path on a drive of this computer.
/// </summary>
public sealed class TerminalElementCore : ElementCoreBase<TerminalElementData>
{
    public static readonly IReadOnlyList<string> Shells = ["WindowsPowerShell", "PowerShellCore", "Cmd", "GitBash", "Wsl"];

    private const int MaxFolder = 1_000;

    public TerminalElementCore(TerminalElementData? data = null)
        : base(data ?? new TerminalElementData())
    {
        Data.Shell = Shells.FirstOrDefault(s => s == Data.Shell);
        Data.Folder = IsFolder(Data.Folder) ? Data.Folder : null;
    }

    public static TerminalElementCore Load(string? stored) => new(LoadData(stored, () => new TerminalElementData()));

    /// <summary>Another computer (<c>\\server\share</c>) is refused: only looking at it would sign the user in there.</summary>
    public static bool IsFolder(string? folder) =>
        folder is { Length: >= 3 and <= MaxFolder } && char.IsAsciiLetter(folder[0]) && folder[1] == ':' && folder[2] is '\\' or '/'
        && folder.AsSpan(3).IndexOfAny(['"', '<', '>', '|', '*', '?', ':']) < 0 && !folder.Any(char.IsControl);

    /// <summary>Nothing: the folder is not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;
}
