using Maswadda.App.Elements;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Enums;

namespace Maswadda.App.CodeHelp;

/// <summary>What the code helpers need of a Code card.</summary>
internal static class CodeCard
{
    /// <summary>The card as a Code card with code in it, or null. Markdown, Jinja and plain text cards hold no program.</summary>
    public static CodeElementViewModel? Of(CanvasItemViewModel card) =>
        card is CodeElementViewModel { ItemType: CanvasItemType.Code, IsMarkdown: false, IsJinja: false } code && !string.IsNullOrWhiteSpace(code.TextContent) ? code : null;

    /// <summary>The card's language as a reader writes it ("C#").</summary>
    public static string LanguageOf(CodeElementViewModel card) =>
        TranslateCode.Languages.Concat(SettingsCatalog.CodeLanguages)
            .FirstOrDefault(l => string.Equals((string)l.Value, card.EffectiveCodeLanguage, StringComparison.OrdinalIgnoreCase))?.Label
        ?? card.EffectiveCodeLanguage;
}
