namespace Maswadda.App.ViewModels.Ai;

/// <summary>One row of the list of a model choice.</summary>
public abstract class ChatModelRow : ObservableObject
{
    /// <summary>The row does something instead of being chosen.</summary>
    public virtual bool IsAction => true;
}

/// <summary>Opens and closes the part with the models that are not here yet.</summary>
public sealed class ChatModelMoreRow : ChatModelRow
{
    private bool _isOpen;
    private bool _isLoading;
    private string? _note;

    public bool IsOpen
    {
        get => _isOpen;
        internal set => SetProperty(ref _isOpen, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        internal set => SetProperty(ref _isLoading, value);
    }

    /// <summary>This computer, and when Idrak can say how a model fits it.</summary>
    public string? Note
    {
        get => _note;
        internal set => SetProperty(ref _note, value);
    }

    public override string ToString() => IsOpen ? "Get more models, open" : "Get more models, closed";
}

/// <summary>A model that can be downloaded, with its own words in this list.</summary>
public sealed class ChatModelGetRow(ChatModelDownload download, string? remark) : ChatModelRow
{
    public ChatModelDownload Download { get; } = download;

    public string Note { get; } = remark is null ? download.Note : $"{download.Note} · {remark}";

    public override string ToString() => $"{Download.ActionLabel} {Download.Title}. {Note}";
}

/// <summary>Links a folder with models that are on this computer already.</summary>
public sealed class ChatModelLinkRow : ChatModelRow
{
    public override string ToString() => "Link a folder";
}

/// <summary>Takes the name of any other model.</summary>
public sealed class ChatModelOtherRow : ChatModelRow
{
    private string _name = string.Empty;

    /// <summary>"owner/name" or "owner/name/file.gguf".</summary>
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value ?? string.Empty);
    }

    public override string ToString() => "Another model from Hugging Face";
}
