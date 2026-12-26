using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of file-backed elements (image, audio, video, PDF, generic file): file metadata, an editable
/// caption (stored in <see cref="CanvasItemViewModel.TextContent"/>) and the generic file body template
/// (<c>Elements/Files/FileElement.xaml</c>, used by any subclass without its own template).
/// </summary>
public abstract class FileElementViewModel : CanvasItemViewModel, IPasteTarget
{
    private bool _isFilling;

    protected FileElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>File name shown on the card (original name, else the stored path's file name).</summary>
    public string DisplayFileName =>
        !string.IsNullOrWhiteSpace(OriginalFileName)
            ? OriginalFileName
            : Path.GetFileName(Model.FilePath ?? string.Empty);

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

    protected override bool NeedsTarget => string.IsNullOrWhiteSpace(Model.FilePath);

    public override bool CanPreviewInApp => !AsksForTarget;

    private string InText => ((FileElementDefinition)Definition).InText;

    public override string ChooseLabel => $"Choose {InText}…";

    public override string ChooseHint => "or drop one here, or paste it";

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        AsksForTarget ? new ActionDescriptor("card.choose", ChooseLabel, ChooseCommand) : base.GetPrimaryAction(context);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
    }

    protected override Task ChooseAsync()
    {
        string types = string.Join(';', FileTypeClassifier.ExtensionsOf(ItemType).Select(e => "*" + e));
        return Host?.CreateActionContext().Board.CreationServices?.PickFile($"Choose {InText}", types.Length == 0 ? "All files (*.*)|*.*" : $"{Definition.DisplayName}|{types}|All files (*.*)|*.*") is { } file
            ? UseFileAsync(file)
            : Task.CompletedTask;
    }

    protected override Task UseFileAsync(string path) => FillAsync(path, null);

    /// <summary>Ctrl+V on the empty card: one file, or a picture for an Image or File card. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        if (!AsksForTarget || GetAppService<IClipboardPort>() is not { } clipboard || await clipboard.GetCardsAsync() is not null)
        {
            return false;
        }

        ClipboardPayload clip = await clipboard.InspectClipboardAsync();
        string? file = clip is { Kind: ClipboardPayloadKind.Files, FilePaths: [var only] } ? only : null;
        byte[]? png = clip.Kind == ClipboardPayloadKind.ImagePng && ItemType is CanvasItemType.Image or CanvasItemType.File ? clip.ImagePngBytes : null;
        if (file is null && png is null)
        {
            return false;
        }

        await FillAsync(file, png);
        return true;
    }

    private async Task FillAsync(string? path, byte[]? png)
    {
        if (Host is not BoardViewModel board || _isFilling)
        {
            return;
        }

        _isFilling = true;
        EmptyNotice = null;
        try
        {
            Task filling = board.FillWithFileAsync(this, path, png);
            if (await Task.WhenAny(filling, Task.Delay(300)) != filling)
            {
                EmptyNotice = "Adding it…"; // a large file is copied into Maswadda first
            }

            await filling;
            EmptyNotice = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EmptyNotice = ex.Message;
        }
        finally
        {
            _isFilling = false;
        }
    }

    protected override string? ClearNote => "The file isn't touched.";

    public bool IsFileMissing => !NeedsTarget && !HasFileOnDisk && FileElsewhereText is null;

    internal void NotifyFilePlace()
    {
        OnPropertyChanged(nameof(FileElsewhereText));
        OnPropertyChanged(nameof(IsFileMissing));
        NotifyTarget();
    }

    protected override void NotifyFileOnDisk()
    {
        base.NotifyFileOnDisk();
        NotifyFilePlace();
    }

    protected override void OnModelRefreshed()
    {
        OnPropertyChanged(nameof(DisplayFileName));
        NotifyFilePlace();
    }
}

/// <summary>Shared definition defaults of file-backed elements: no slider button (most arrive by drop, paste or recording).</summary>
public abstract class FileElementDefinition : ElementDefinition
{
    public override ElementCategory Category => ElementCategory.Media;

    public override string? SettingsKey => nameof(AppSettings.DefaultDroppedFileStorage);

    /// <summary>Files arrive by drag-and-drop, paste or recording; there is deliberately no "Add file" button.</summary>
    public override bool ShowInSlider => false;

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.Caption | ElementCapabilities.FileBacked | ElementCapabilities.TextFormatting | ElementCapabilities.Direction;

    public override string Description => $"Choose {InText} on this computer, or drop or paste it";

    /// <summary>The element's name inside a sentence.</summary>
    internal string InText => DisplayName == "PDF" ? DisplayName : DisplayName.ToLowerInvariant();

    public override string? ResourceDictionaryPath => "Elements/Files/FileElement.xaml";

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(Type, origin.X, origin.Y, title: NewTitle, enterEditMode: false, size: DefaultSize);
    }
}
