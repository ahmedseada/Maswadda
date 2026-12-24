using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.CodeHelp;

/// <summary>"Translate Code…" (C10): the code in another language, as a new linked Code card. The original stays.</summary>
public sealed class TranslateCode(ICodeHelpPort port, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "code.translate";

    /// <summary>The languages to translate to; the values are what a Code card's language box takes.</summary>
    public static IReadOnlyList<ChoiceOption> Languages { get; } =
    [
        new("csharp", "C#"),
        new("java", "Java"),
        new("python", "Python"),
        new("javascript", "JavaScript"),
        new("typescript", "TypeScript"),
        new("go", "Go"),
        new("rust", "Rust"),
        new("cpp", "C++"),
        new("c", "C"),
        new("kotlin", "Kotlin"),
        new("swift", "Swift"),
        new("php", "PHP"),
        new("ruby", "Ruby"),
        new("vb", "Visual Basic"),
        new("fsharp", "F#"),
        new("sql", "SQL"),
        new("powershell", "PowerShell"),
        new("bash", "Bash")
    ];

    public CodeHelpRequest For(CodeElementViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        Guid id = card.Id;
        string title = card.Title;
        string code = card.TextContent ?? string.Empty;
        string from = CodeCard.LanguageOf(card);
        IReadOnlyList<ChoiceOption> targets = [.. Languages.Where(l => l.Label != from)];
        var to = new CodeHelpChoice($"From {from} to", targets, targets[0]);
        ChoiceOption asked = to.Selected; // the answer's language, also when the list is changed afterwards
        return new CodeHelpRequest
        {
            Title = "Translate code",
            About = title,
            Warning = "The model can be wrong and nothing was run or tested. The new card is linked to this one, which stays as it is.",
            AcceptLabel = "Add as card",
            Choice = to,
            AskAsync = (preview, ct) =>
            {
                asked = to.Selected;
                return port.TranslateAsync(code, from, asked.Label, preview, ct);
            },
            AcceptAsync = async text => await NewCards.AddLinkedAsync(
                board, cards, id, $"Translate “{title}” to {asked.Label}",
                [new NewCard(CanvasItemType.Code, $"{title} ({asked.Label})", text, CodeLanguage: (string)asked.Value)], clock.UtcNow) ? null : NewCards.SourceGone
        };
    }
}
