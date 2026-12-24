using Idrak.Abstraction.Data;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Image OCR with the tiny CRNN line reader (Idrak's projection line segmenter + <see cref="CrnnRecognizer"/>, e.g. the
/// 3 MB Qari crnn-v3.1: Arabic and Latin), never a vision-language model.
/// </summary>
public sealed class IdrakVisionOcrService : IdrakAiServiceBase, IVisionOcrPort
{
    public IdrakVisionOcrService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public Task<AiResult<string>> ExtractTextOrDescribeAsync(string imagePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return Task.FromResult(AiResult<string>.Fail($"File not found: '{imagePath}'."));
        }

        string fileName = Path.GetFileName(imagePath);
        return RunAsync(AiFeatureId.ImageOcr, fileName, run => ReadImageAsync(imagePath, fileName, run), ct);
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
