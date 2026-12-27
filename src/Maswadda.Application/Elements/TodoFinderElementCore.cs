using Maswadda.Application.Todos;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a TODO Finder card. What it found is never stored.</summary>
public sealed class TodoFinderElementData
{
    public string? Folder { get; set; }

    /// <summary>Null for <see cref="TodoWords.Default"/>.</summary>
    public IReadOnlyList<string>? Words { get; set; }
}

/// <summary>Which folder and which words. The text can come from another person or an agent, so a folder is only a full path on a drive of this computer.</summary>
public sealed class TodoFinderElementCore : ElementCoreBase<TodoFinderElementData>
{
    public TodoFinderElementCore(TodoFinderElementData? data = null)
        : base(data ?? new TodoFinderElementData())
    {
        Set(Data.Folder, Data.Words);
    }

    public static TodoFinderElementCore Load(string? stored) => new(LoadData(stored, () => new TodoFinderElementData()));

    public IReadOnlyList<string> Words => Data.Words ?? TodoWords.Default;

    public void Set(string? folder, IReadOnlyList<string>? words)
    {
        IReadOnlyList<string> clean = TodoWords.Clean(words);
        Data = new TodoFinderElementData
        {
            Folder = TerminalElementCore.IsFolder(folder) ? folder : null,
            Words = clean.Count == 0 || clean.SequenceEqual(TodoWords.Default) ? null : clean
        };
    }

    /// <summary>Nothing: the folder is not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;
}
