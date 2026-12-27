using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Opens a text file of this PC as a Code card beside the card that names it.</summary>
internal static class CodeFileCards
{
    /// <summary>Goes to the card on this pad that shows the file; false when there is none.</summary>
    public static bool Show(BoardViewModel board, string path)
    {
        if (board.Items.FirstOrDefault(i => string.Equals(CodeFileLink.Of(i.Model)?.Path, path, StringComparison.OrdinalIgnoreCase)) is not { } open)
        {
            return false;
        }

        board.SelectByIds([open.Id]);
        board.CenterOnItem(open.Id);
        return true;
    }

    public static async Task AddAsync(BoardViewModel board, CanvasItem beside, string name, string path, string text, TextFileFormat format)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CanvasItem card = NewCards.Create(board, beside, [new NewCard(CanvasItemType.Code, name, text, CodeLanguage: CodeFileLink.LanguageOf(name))], now)[0];
        card.SetMetadata(CodeFileLink.For(card.Id, path, text, format).In(CardMetadata.Parse(card.Metadata)).ToJson(), now);
        if (await board.CommitGraphEditAsync(new CardGraphEdit($"Open “{name}”", [card], [], [], []), syncView: true) is not null)
        {
            board.SelectByIds([card.Id]);
        }
    }
}
