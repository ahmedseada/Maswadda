using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;

namespace Maswadda.App.CodeHelp;

/// <summary>"Write Docs…" (C21): a README or a page about the classes and methods of a Code or Folder card, as a linked Markdown card. No file is changed.</summary>
public sealed class WriteDocs(ICodeHelpPort port, FolderText folders, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "code.writeDocs";
    public const string FolderActionId = "ai.writeDocs";

    public CodeHelpRequest For(CodeElementViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string title = card.Title;
        string code = card.TextContent ?? string.Empty;
        string language = card.EffectiveCodeLanguage;
        return Request(card, (kind, arabic, preview, ct) => port.WriteDocsAsync(DocsRequest.OfCard(title, code, language, kind, arabic), preview, ct));
    }

    public CodeHelpRequest For(FolderShortcutElementViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string title = folder.Title;
        string path = folder.TargetPath ?? string.Empty;
        return Request(folder, async (kind, arabic, preview, ct) =>
        {
            AiResult<SourceFiles> read = await folders.ReadSourcesAsync(path, preview, ct);
            return read.IsSuccess
                ? await port.WriteDocsAsync(DocsRequest.OfFolder(title, read.Value!, kind, arabic), preview, ct)
                : AiResult<CodeHelpAnswer>.Fail(read.Message!);
        });
    }

    private CodeHelpRequest Request(CanvasItemViewModel card, Func<DocsKind, bool, IProgress<string>, CancellationToken, Task<AiResult<CodeHelpAnswer>>> write)
    {
        Guid id = card.Id;
        string title = card.Title;
        ChoiceOption[] kinds = [new(DocsKind.Readme, "README"), new(DocsKind.Reference, "Classes and methods")];
        var kind = new CodeHelpChoice("Page", kinds, kinds[0]);
        var arabic = new ProposalOption("Write in Arabic", ScriptDriftGuard.IsPrimarilyArabic($"{title}\n{card.TextContent}"), "Names from the code stay as they are");
        return new CodeHelpRequest
        {
            Title = "Write docs",
            About = title,
            Warning = "Names, signatures and files come from the code; what they are for can be wrong. No file was changed. You can edit the text.",
            AcceptLabel = "Add as card",
            Choice = kind,
            Options = [arabic],
            IsPage = true,
            AskAsync = (preview, ct) => write((DocsKind)kind.Selected.Value, arabic.IsOn, preview, ct),
            AcceptAsync = async text => await NewCards.AddLinkedAsync(
                board, cards, id, $"Docs of “{title}”",
                [new NewCard(CanvasItemType.Code, (DocsKind)kind.Selected.Value == DocsKind.Readme ? $"README: {title}" : $"Classes and methods: {title}", text, CodeLanguage: CodeLanguages.Markdown)],
                clock.UtcNow) ? null : NewCards.SourceGone
        };
    }
}
