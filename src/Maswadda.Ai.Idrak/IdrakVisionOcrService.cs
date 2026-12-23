using Idrak.Abstraction.Data;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Image OCR with the tiny CRNN line reader (Idrak's projection line segmenter + <see cref="CrnnRecognizer"/>, e.g. the
/// 3 MB Qari crnn-v3.1: Arabic and Latin), never a vision-language model; and PDF text from the PDF's own text layer,
/// including hex/CID strings through ToUnicode CMaps (<see cref="PdfTextExtractor"/>).
/// </summary>
public sealed class IdrakVisionOcrService : IdrakAiServiceBase, IVisionOcrPort
{
    public IdrakVisionOcrService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public Task<AiResult<string>> ExtractTextOrDescribeAsync(string imageOrPdfPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageOrPdfPath) || !File.Exists(imageOrPdfPath))
        {
            return Task.FromResult(AiResult<string>.Fail($"File not found: '{imageOrPdfPath}'."));
        }

        string fileName = Path.GetFileName(imageOrPdfPath);
        return Path.GetExtension(imageOrPdfPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? RunAsync(AiFeatureId.PdfText, fileName, run => ExtractPdfAsync(imageOrPdfPath, fileName, run), ct)
            : RunAsync(AiFeatureId.ImageOcr, fileName, run => ReadImageAsync(imageOrPdfPath, fileName, run), ct);
    }

    private static async Task<AiResult<string>> ExtractPdfAsync(string path, string fileName, AiRun run)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, run.Token).ConfigureAwait(false);
        run.Report(40, "Reading the PDF's text layer");
        string text = await Task.Run(() => PdfTextExtractor.Extract(bytes, run.Token), run.Token).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(text)
            ? AiResult<string>.Fail(
                $"'{fileName}' has no text layer: its pages are images (a scan). Maswadda can't turn PDF pages into images yet; "
                + "save the page as a PNG and use OCR on the image card.")
            : AiResult<string>.Ok(text);
    }

    private async Task<AiResult<string>> ReadImageAsync(string path, string fileName, AiRun run)
    {
        IdrakPluginBootstrapper.EnsureRegistered(Logger);
        if (!ImageCodecs.CanDecode(path))
        {
            return AiResult<string>.Fail($"'{fileName}' is not an image format Maswadda can read ({string.Join(", ", ImageCodecs.Extensions)}).");
        }

        ImageData page = await Task.Run(() => ImageCodecs.Decode(path), run.Token).ConfigureAwait(false);
        run.Report(30, "Finding text lines");
        PageLines lines = await Task.Run(() => CrnnLineOcr.Segment(page), run.Token).ConfigureAwait(false);
        if (lines.Lines.Count == 0)
        {
            return AiResult<string>.Fail($"No text lines were found in '{fileName}'.");
        }

        using ModelLease<CrnnRecognizer> lease = await run.LeaseCrnnAsync().ConfigureAwait(false);
        run.Report(60, $"Reading {lines.Lines.Count} line(s)");
        IReadOnlyList<DetectedOcrLine> read = await Task.Run(() => CrnnLineOcr.Read(lease.Model, lines), run.Token).ConfigureAwait(false);
        string text = OcrLineAssembler.FullText(read);
        return string.IsNullOrWhiteSpace(text)
            ? AiResult<string>.Fail($"{lease.Name} could not read the text lines in '{fileName}'.")
            : AiResult<string>.Ok(text);
    }
}
