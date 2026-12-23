using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of OS shortcut elements (folder, app): real Windows shell icon, the target path as a tooltip,
/// and a primary "open" action. Shares the body template in <c>Elements/Shortcuts/ShortcutElement.xaml</c>.
/// </summary>
public abstract class ShortcutElementViewModel : CanvasItemViewModel
{
    protected ShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The target path (file path column, else the text).</summary>
    public string TargetPath => ResolvedFilePath ?? TextContent ?? string.Empty;

    /// <summary>Label of the body's main button ("Open in Explorer", "Launch Application").</summary>
    public abstract string OpenLabel { get; }

    /// <summary>Geometry key shown when no shell icon could be read.</summary>
    public abstract string FallbackIconKey { get; }

    /// <summary>Opens an integrated-terminal tab in the target (folders); null when the shortcut has no terminal action.</summary>
    public virtual ICommand? OpenInTerminalCommand => null;

    /// <summary>Shows the body's "Terminal" button.</summary>
    public bool CanOpenInTerminal => OpenInTerminalCommand is not null;

    protected abstract bool IsFolder { get; }

    protected override bool LoadsThumbnail => true;

    protected override ImageSource? DecodeThumbnail(string path) => ShellIconExtractor.TryExtractIcon(path, IsFolder);

    public override string ToPlainText() => TargetPath;

    public override string ToMarkdown() =>
        MarkdownBlocks.Heading(Title) + (string.IsNullOrWhiteSpace(TargetPath) ? string.Empty : MarkdownBlocks.InlineCode(TargetPath));

    protected override void OnModelRefreshed() => OnPropertyChanged(nameof(TargetPath));
}

/// <summary>Shared definition defaults of shortcut elements.</summary>
public abstract class ShortcutElementDefinition : ElementDefinition
{
    public override ElementCategory Category => ElementCategory.Shortcuts;
    public override ElementCapabilities Capabilities => ElementCapabilities.FileBacked;
    public override string? ResourceDictionaryPath => "Elements/Shortcuts/ShortcutElement.xaml";
}
