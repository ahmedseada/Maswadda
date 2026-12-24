using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;

namespace Maswadda.App.AskText;

/// <summary>"Read text" on a PDF card: the text of its pages, kept with the card for search once the user accepts it.</summary>
public sealed class AskTextViewModel(IPdfTextPort pdfText) : ObservableObject, ICardActionProvider
{
    public const string ReadPdfAction = "pdf.readText";

    private BoardViewModel? _board;

    /// <summary>Adds the actions to the board's cards.</summary>
    public void Attach(BoardViewModel board)
    {
        _board = board;
        board.CardActionProviders.Add(this);
    }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (element is PdfElementViewModel pdf)
        {
            Add(actions, ReadPdfAction, pdf.Pages.Count == 0 ? "Read Text" : "Read Text Again", 10, () => ReadPdfAsync(pdf),
                "Read the text of every page and keep it with the card, so that search finds it");
        }
    }

    private static void Add(ActionList actions, string id, string label, int order, Func<Task> run, string toolTip) =>
        actions.Add(new ActionDescriptor(id, label, new AsyncRelayCommand(run))
        {
            Group = ActionGroups.Ai,
            Order = order,
            RequiresAi = true,
            Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
            ToolTip = toolTip
        });

    private async Task ReadPdfAsync(PdfElementViewModel card)
    {
        BoardViewModel board = _board!;
        AiResult<PdfText> result = await board.AnswerPreviews.RunAsync("Read text", (progress, ct) => pdfText.ReadAsync(card.ResolvedFilePath ?? string.Empty, progress, ct));
        if (result.Value is not { } read)
        {
            board.ReportAiFailure("Read text", result);
            return;
        }

        string summary = $"{read.Pages.Count} of {read.PageCount} pages have text. {read.Notice}".TrimEnd();
        if (await board.ReviewAiResultAsync("Read text", card.Title, $"{summary}\n\n{PdfCardText.SearchText(read.Pages)}"))
        {
            await card.KeepPagesAsync(read.Pages);
        }
    }
}
