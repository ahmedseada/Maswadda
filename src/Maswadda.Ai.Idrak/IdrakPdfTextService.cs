using Idrak.Abstraction.Data;
using Idrak.Data;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="IPdfTextPort"/> on Idrak's document reader (<see cref="DocumentFiles"/>): a page's own text needs no model. A
/// page without text is drawn by Idrak and its lines are read like a picture's (<see cref="CrnnLineOcr"/>), when Image OCR
/// can run; otherwise the pages with text are kept and the notice says what is missing.
/// </summary>
public sealed class IdrakPdfTextService(IdrakAiContext ai) : IdrakAiServiceBase(ai), IPdfTextPort
{
    /// <inheritdoc />
    public Task<AiResult<PdfText>> ReadAsync(string path, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string name = Path.GetFileName(path);
        return File.Exists(path)
            ? RunAsync(AiFeatureId.PdfText, name, run => Task.Run(() => ReadAsync(path, name, progress, run), run.Token), ct)
            : Task.FromResult(AiResult<PdfText>.Fail($"The file was not found: {path}"));
    }

    private async Task<AiResult<PdfText>> ReadAsync(string path, string name, IProgress<string>? progress, AiRun run)
    {
        IDocument document;
        try
        {
            document = DocumentFiles.Open(path);
        }
        catch (InvalidDataException ex)
        {
            Logger.LogInformation(ex, "A PDF could not be opened.");
            return AiResult<PdfText>.Fail(ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
                ? $"'{name}' is protected with a password. Save a copy without the password, then read that one."
                : $"'{name}' is damaged or is not a PDF, so its text cannot be read.");
        }

        using (document)
        {
            var pages = new List<PdfPageText>();
            var pictures = new List<int>();
            int damaged = 0;
            for (int i = 0; i < document.PageCount; i++)
            {
                run.Token.ThrowIfCancellationRequested();
                Report(run, progress, 60.0 * i / document.PageCount, $"Reading page {i + 1} of {document.PageCount}");
                try
                {
                    string text = document.ReadPage(i, DocumentParts.Text).Text.Trim();
                    if (text.Length > 0)
                    {
                        pages.Add(new PdfPageText(i + 1, text));
                    }
                    else if (document.ReadPage(i, DocumentParts.Images | DocumentParts.Paths) is { } page && page.Images.Count + page.Paths.Count > 0)
                    {
                        pictures.Add(i);
                    }
                }
                catch (InvalidDataException ex)
                {
                    Logger.LogInformation(ex, "Page {Page} of a PDF could not be read.", i + 1);
                    damaged++;
                }
            }

            var notices = new List<string>();
            AiFeatureReadiness ocr = Ai.Readiness.Check(AiFeatureId.ImageOcr);
            if (pictures.Count > 0 && !ocr.CanRun)
            {
                if (pages.Count == 0)
                {
                    return NotReady<PdfText>(ocr with { Message = $"The pages of '{name}' are pictures without text. {ocr.Message}" });
                }

                notices.Add($"{Pages(pictures.Count)} without text {(pictures.Count == 1 ? "was" : "were")} not read. {ocr.Message}");
            }
            else if (pictures.Count > 0)
            {
                int unread = await ReadPicturesAsync(document, pictures, pages, progress, run).ConfigureAwait(false);
                if (unread > 0)
                {
                    notices.Add($"No text was found on {Pages(unread)} that {(unread == 1 ? "is a picture" : "are pictures")}.");
                }
            }

            if (damaged > 0)
            {
                notices.Add($"{Pages(damaged)} {(damaged == 1 ? "is" : "are")} damaged and {(damaged == 1 ? "was" : "were")} left out.");
            }

            string? notice = notices.Count == 0 ? null : string.Join(' ', notices);
            return pages.Count == 0
                ? AiResult<PdfText>.Fail($"No text was found in '{name}'. {notice}".TrimEnd())
                : AiResult<PdfText>.Ok(new PdfText([.. pages.OrderBy(p => p.Page)], document.PageCount, notice));
        }
    }

    /// <summary>Draws and reads the pages that are pictures; gives how many had no readable text.</summary>
    private async Task<int> ReadPicturesAsync(IDocument document, List<int> pictures, List<PdfPageText> pages, IProgress<string>? progress, AiRun run)
    {
        DiscoveredIdrakModel model = Ai.Readiness.ResolveModel(AiFeatureId.ImageOcr) ?? throw new InvalidOperationException("Image OCR has no model although it is ready.");
        using ModelLease<CrnnRecognizer> lease = await Ai.Host.LeaseCrnnAsync(model.Path, run.Token).ConfigureAwait(false);
        int unread = 0;
        for (int n = 0; n < pictures.Count; n++)
        {
            run.Token.ThrowIfCancellationRequested();
            int page = pictures[n] + 1;
            Report(run, progress, 60 + 40.0 * n / pictures.Count, $"Reading the picture on page {page} ({n + 1} of {pictures.Count})");
            string text = string.Empty;
            try
            {
                PageLines lines = CrnnLineOcr.Segment(document.DrawPage(pictures[n], new DocumentDrawOptions()).Image);
                text = OcrLineAssembler.FullText(CrnnLineOcr.Read(lease.Model, lines));
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                Logger.LogInformation(ex, "Page {Page} of a PDF could not be drawn.", page);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                unread++;
            }
            else
            {
                pages.Add(new PdfPageText(page, text, ByOcr: true));
            }
        }

        return unread;
    }

    private static string Pages(int count) => count == 1 ? "1 page" : $"{count} pages";

    private static void Report(AiRun run, IProgress<string>? progress, double percent, string detail)
    {
        run.Report(percent, detail);
        progress?.Report(detail);
    }
}
