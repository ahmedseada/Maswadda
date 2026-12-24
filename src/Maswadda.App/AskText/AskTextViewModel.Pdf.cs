using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;

namespace Maswadda.App.AskText;

/// <content>PDF cards: "Read Text" (kept with the card for search, once accepted) and "Ask This PDF…".</content>
public sealed partial class AskTextViewModel
{
    public const string ReadPdfAction = "pdf.readText";
    public const string AskPdfAction = "pdf.ask";

    private void AddPdfActions(PdfElementViewModel pdf, ActionList actions)
    {
        Add(actions, ReadPdfAction, pdf.Pages.Count == 0 ? "Read Text" : "Read Text Again", 10, new AsyncRelayCommand(() => ReadPdfAsync(pdf)),
            "Read the text of every page and keep it with the card, so that search finds it");
        Add(actions, AskPdfAction, "Ask This PDF…", 11, new RelayCommand(() => OpenFor(pdf)), "Ask a question; the answer names its pages");
    }

    private async Task ReadPdfAsync(PdfElementViewModel card)
    {
        BoardViewModel board = _board!;
        AiResult<PdfText> result = await board.AnswerPreviews.RunAsync("Read text", (progress, ct) => _pdfText.ReadAsync(card.ResolvedFilePath ?? string.Empty, progress, ct));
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

    private async Task<AiResult<AskedText>> LoadPdfAsync(PdfElementViewModel card, IProgress<string> progress, CancellationToken ct)
    {
        IReadOnlyList<PdfPageText> pages = card.Pages;
        string? notice = null;
        if (pages.Count == 0)
        {
            AiResult<PdfText> read = await _pdfText.ReadAsync(card.ResolvedFilePath ?? string.Empty, progress, ct);
            if (read.Value is null)
            {
                return AiResult<AskedText>.Fail(read.Message ?? "The PDF could not be read.");
            }

            (pages, notice) = (read.Value.Pages, read.Value.Notice);
        }

        return AiResult<AskedText>.Ok(new AskedText(
            [.. pages.Select(p => new LongTextPart(PdfCardText.Label(p.Page), p.Text))],
            notice,
            source => _preview!.OpenPdfPage(card, pages[source.Part].Page)));
    }
}
