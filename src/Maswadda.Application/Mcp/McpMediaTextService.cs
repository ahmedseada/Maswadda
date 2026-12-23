using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp;

/// <summary>Turns an AI port result into a value, or the tool error that matches it.</summary>
public static class AiResultToolExtensions
{
    public static T ValueOrThrow<T>(this AiResult<T> result, string feature)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsSuccess)
        {
            return result.Value!;
        }

        string message = string.IsNullOrWhiteSpace(result.Message) ? $"{feature} failed." : result.Message!;
        throw result.Status == AiCapabilityStatus.NotConfigured
            ? McpToolException.Unavailable($"{feature} is not available: {message} Turn on AI features and set up a local model in Maswadda.")
            : McpToolException.Failed($"{feature} failed: {message}");
    }
}

/// <summary>
/// OCR and transcription of a card's media through the existing ports (shared by the OCR, transcribe and export tools).
/// </summary>
public sealed class McpMediaTextService
{
    private readonly IVaultStorageService _vault;
    private readonly IVisionOcrPort? _ocr;
    private readonly IAudioTranscriptionPort? _transcription;
    private readonly ISpatialAudioWorkflowPort? _audioWorkflow;

    public McpMediaTextService(
        IVaultStorageService vault,
        IVisionOcrPort? ocr = null,
        IAudioTranscriptionPort? transcription = null,
        ISpatialAudioWorkflowPort? audioWorkflow = null)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _ocr = ocr;
        _transcription = transcription;
        _audioWorkflow = audioWorkflow;
    }

    public static bool HasOcr(CanvasItem card) => card.ItemType is CanvasItemType.Image or CanvasItemType.Pdf;

    public static bool HasSpeech(CanvasItem card) => card.ItemType is CanvasItemType.Audio or CanvasItemType.Video;

    public string ResolvePath(CanvasItem card)
    {
        if (string.IsNullOrWhiteSpace(card.FilePath))
        {
            throw McpToolException.NotFound($"Card '{card.Title}' has no file.");
        }

        string path = _vault.ResolveAbsolutePath(card.FilePath);
        return File.Exists(path) ? path : throw McpToolException.NotFound($"The file of card '{card.Title}' is missing: {path}");
    }

    public async Task<string> OcrAsync(CanvasItem card, CancellationToken ct = default)
    {
        if (!HasOcr(card))
        {
            throw McpToolException.Invalid($"Card '{card.Title}' is a {card.ItemType} card; OCR works on Image and Pdf cards.");
        }

        IVisionOcrPort ocr = _ocr ?? throw McpToolException.Unavailable("OCR is not available in this build.");
        return (await ocr.ExtractTextOrDescribeAsync(ResolvePath(card), ct).ConfigureAwait(false)).ValueOrThrow("OCR");
    }

    public async Task<string> TranscribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        EnsureSpeech(card);
        IAudioTranscriptionPort asr = _transcription ?? throw McpToolException.Unavailable("Transcription is not available in this build.");
        return (await asr.TranscribeAsync(ResolvePath(card), ct).ConfigureAwait(false)).ValueOrThrow("Transcription");
    }

    public async Task<IReadOnlyList<TimestampedTranscriptSegment>> TranscribeWithTimestampsAsync(CanvasItem card, CancellationToken ct = default)
    {
        EnsureSpeech(card);
        ISpatialAudioWorkflowPort audio = _audioWorkflow ?? throw McpToolException.Unavailable("Timestamped transcription is not available in this build.");
        return (await audio.TranscribeWithTimestampsAsync(ResolvePath(card), ct).ConfigureAwait(false)).ValueOrThrow("Timestamped transcription");
    }

    /// <summary>OCR/transcript text of up to <paramref name="max"/> media cards; a card that fails is skipped with its reason.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> GatherAsync(IEnumerable<CanvasItem> cards, int max, CancellationToken ct = default)
    {
        var texts = new Dictionary<Guid, string>();
        foreach (CanvasItem card in cards.Where(c => HasOcr(c) || HasSpeech(c)).Take(max))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string text = HasOcr(card) ? await OcrAsync(card, ct).ConfigureAwait(false) : await TranscribeAsync(card, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    texts[card.Id] = text;
                }
            }
            catch (McpToolException ex)
            {
                texts[card.Id] = $"(not extracted: {ex.Message})";
            }
        }

        return texts;
    }

    private static void EnsureSpeech(CanvasItem card)
    {
        if (!HasSpeech(card))
        {
            throw McpToolException.Invalid($"Card '{card.Title}' is a {card.ItemType} card; transcription works on Audio and Video cards.");
        }
    }
}
