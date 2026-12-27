using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.CodeHelp;

/// <summary>"Diagram from Code…" (C11): a Mermaid diagram, shown and editable before it becomes a linked Mermaid card.</summary>
public sealed class DiagramFromCode(ICodeHelpPort port, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock, MermaidRenderService mermaid)
{
    public const string ActionId = "code.diagram";

    public CodeHelpRequest For(CodeElementViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        Guid id = card.Id;
        string title = card.Title;
        string code = card.TextContent ?? string.Empty;
        string language = CodeCard.LanguageOf(card);
        return new CodeHelpRequest
        {
            Title = "Diagram from code",
            About = title,
            Warning = "The model can be wrong: compare the diagram with the code. You can edit its text.",
            AcceptLabel = "Add as card",
            AskAsync = (preview, ct) => port.DrawDiagramAsync(code, language, preview, ct),
            DrawAsync = (text, ct) => mermaid.RenderAsync(text, IsDarkTheme(), ct: ct),
            AcceptAsync = async text => await NewCards.AddLinkedAsync(
                board, cards, id, $"Diagram of “{title}”", [new NewCard(CanvasItemType.Mermaid, $"Diagram: {title}", text)], clock.UtcNow) ? null : NewCards.SourceGone
        };
    }

    internal static bool IsDarkTheme() =>
        System.Windows.Application.Current?.TryFindResource("SurfaceBrush") is SolidColorBrush surface
        && new ColorValue(surface.Color.R, surface.Color.G, surface.Color.B).RelativeLuminance() < 0.4;
}
