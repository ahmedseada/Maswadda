using Maswadda.Application.Variables;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>
/// What every card does with {{names}}: the stored text keeps them, and whatever is shown, drawn, copied or sent asks here
/// for the text with the values in it. Secrets are never part of that text.
/// </summary>
public abstract partial class CanvasItemViewModel
{
    private PadVariables? _variables;

    internal PadVariables? AllVariables => Variables;

    private PadVariables? Variables => _variables ??= GetAppService<PadVariables>();

    /// <summary>Goes up when a variable changed; only cards with "{{" in them are told.</summary>
    public int VariablesVersion { get; private set; }

    /// <summary>True when the card has "{{" somewhere, so a changed variable can matter to it.</summary>
    public bool MayUseVariables => PadVariables.MayUse(Title) || PadVariables.MayUse(TextContent);

    /// <summary>
    /// False for cards whose body is copied and sent exactly as written: source code and queries, where {{ }} has its own meaning, and
    /// paths, programs and secrets.
    /// </summary>
    public bool FillsBody => ItemType is not (CanvasItemType.Code or CanvasItemType.TextDiff or CanvasItemType.DataViewer
        or CanvasItemType.Database or CanvasItemType.ApiRequest or CanvasItemType.Command or CanvasItemType.McpTool or CanvasItemType.Ssh or CanvasItemType.LoadTest or CanvasItemType.RequestChain) && RenamesInBody;

    /// <summary>False when the body is a path, a program, an encrypted value, a drawing, a conversation or something copied from elsewhere: renaming a variable leaves it alone.</summary>
    public bool RenamesInBody => ItemType is not (CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut or CanvasItemType.BoardPortal
        or CanvasItemType.Secret or CanvasItemType.Ink or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Terminal or CanvasItemType.ExplainError or CanvasItemType.TestServer
        or CanvasItemType.TodoFinder or CanvasItemType.Deploy);

    /// <summary>True when the element stores JSON of its own, so a name must be written the way JSON writes it.</summary>
    internal bool KeepsJson => PersistedCore is not null && TextContent?.TrimStart() is ['{', '"' or '}' or '\r' or '\n' or ' ', ..] or ['[', ..];

    /// <summary>What a link card opens; null when it can't be opened.</summary>
    public virtual string? LinkTarget => TextContent;

    /// <summary><paramref name="text"/> with the values filled in, those of <paramref name="pad"/> when it comes from another pad.</summary>
    public string Filled(string? text, Guid? pad = null) => PadVariables.MayUse(text) ? Variables?.Fill(text, pad ?? BoardId) ?? text! : text ?? string.Empty;

    /// <summary>The pieces of a shown text, or null when it uses no variable.</summary>
    public IReadOnlyList<VariablePiece>? PiecesOf(string? text) => PadVariables.MayUse(text) ? Variables?.Split(text, BoardId) : null;

    /// <summary><see cref="ToPlainText"/> for a copy or a prompt, with the values filled in.</summary>
    public virtual string ToFilledPlainText() => FillsBody ? Filled(ToPlainText()) : ToPlainText();

    /// <summary><see cref="ToMarkdown"/> for a copy, with the values filled in.</summary>
    public virtual string ToFilledMarkdown() => FillsBody ? FilledMarkdown(ToMarkdown()) : ToMarkdown();

    protected string FilledMarkdown(string markdown) =>
        PadVariables.MayUse(markdown) ? Variables?.FillMarkdown(markdown, BoardId) ?? markdown : markdown;

    /// <summary>Called for cards with "{{" when any variable changed.</summary>
    internal void NotifyVariablesChanged()
    {
        VariablesVersion++;
        OnPropertyChanged(nameof(VariablesVersion));
        OnVariablesChanged();
    }

    /// <summary>For elements that draw or open their text themselves (formula, diagram, QR code, link).</summary>
    protected virtual void OnVariablesChanged()
    {
    }
}
