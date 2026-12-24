using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.CodeHelp;

/// <summary>"Improve This Code…" (C14): a cleaner version, shown as a difference; accepting it is one undo step.</summary>
public sealed class ImproveCode(ICodeHelpPort port, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "code.improve";

    public CodeHelpRequest For(CodeElementViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string title = card.Title;
        string code = card.TextContent ?? string.Empty;
        string language = CodeCard.LanguageOf(card);
        var docComments = new ProposalOption("Add doc comments", toolTip: "A short comment above every type and function that says what it is for");
        return new CodeHelpRequest
        {
            Title = "Improve this code",
            About = title,
            Warning = "The result was not run or tested, and it may do something else than your code. Red is your code, green is the new one.",
            AcceptLabel = "Use this version",
            Options = [docComments],
            Original = code,
            AskAsync = async (preview, ct) => (await port.ImproveAsync(code, language, docComments.IsOn, preview, ct)).To(a => a with { Text = WithLineEndsOf(code, a.Text) }),
            AcceptAsync = async text =>
            {
                await board.CommitAllEditsAsync();
                if (!board.Items.Contains(card) || card.TextContent != code)
                {
                    return "The card changed or its pad was closed meanwhile, so nothing was changed.";
                }

                card.Model.UpdateText(text, clock.UtcNow);
                card.RefreshFromModel();
                await board.SaveCardsAsync($"Improve “{title}”", [card.Model]);
                return null;
            }
        };
    }

    /// <summary>The model's text with the line ends and the last empty lines of the code: they are no improvement.</summary>
    private static string WithLineEndsOf(string code, string text) =>
        text.ReplaceLineEndings(code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + code[code.TrimEnd().Length..];
}
