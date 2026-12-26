using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of file-backed elements (image, audio, video, PDF, generic file): file metadata, an editable
/// caption (stored in <see cref="CanvasItemViewModel.TextContent"/>) and the generic file body template
/// (<c>Elements/Files/FileElement.xaml</c>, used by any subclass without its own template).
/// </summary>
public abstract class FileElementViewModel : CanvasItemViewModel
{
    protected FileElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>File name shown on the card (original name, else the stored path's file name).</summary>
    public string DisplayFileName =>
        !string.IsNullOrWhiteSpace(OriginalFileName)
            ? OriginalFileName
            : System.IO.Path.GetFileName(Model.FilePath ?? string.Empty);

    public override string SearchText =>
        string.Join('\n', new[] { Title, TextContent, DisplayFileName }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public override string ToMarkdown()
    {
        string caption = string.IsNullOrWhiteSpace(TextContent) ? string.Empty : TextContent.Trim() + "\n\n";
        string file = string.IsNullOrWhiteSpace(DisplayFileName) ? string.Empty : "File: " + MarkdownBlocks.InlineCode(DisplayFileName);
        return MarkdownBlocks.Heading(Title) + caption + file;
    }

    /// <summary>On another person's shared pad: where the file is. Null on the user's own pads.</summary>
    public string? FileElsewhereText => HasFileOnDisk ? null : (Host as BoardViewModel)?.FilesElsewhereText;

    protected override string ContentName => "its caption";

    protected override string? ClearNote => "The file isn't touched.";

    public bool IsFileMissing => !HasFileOnDisk && FileElsewhereText is null;

    internal void NotifyFilePlace()
    {
        OnPropertyChanged(nameof(FileElsewhereText));
        OnPropertyChanged(nameof(IsFileMissing));
    }

    protected override void OnModelRefreshed()
    {
        OnPropertyChanged(nameof(DisplayFileName));
        NotifyFilePlace();
    }
}

/// <summary>Shared definition defaults of file-backed elements: no slider button (they arrive by drop, paste or recording).</summary>
public abstract class FileElementDefinition : ElementDefinition
{
    public override ElementCategory Category => ElementCategory.Media;

    /// <summary>Files arrive by drag-and-drop, paste or recording; there is deliberately no "Add file" button.</summary>
    public override bool ShowInSlider => false;

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.Caption | ElementCapabilities.FileBacked | ElementCapabilities.TextFormatting | ElementCapabilities.Direction;

    public override string? ResourceDictionaryPath => "Elements/Files/FileElement.xaml";
}
