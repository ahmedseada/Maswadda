using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Services.Extras;

/// <summary>Arguments of the <c>maswadda_media_process</c> MCP tool (S-G1).</summary>
/// <param name="Operation">audio_enhance, audio_measure, audio_trim_silence, audio_transcode, image_compact or image_invert.</param>
/// <param name="CardId">The Audio or Image card whose file is processed (tools act on cards, never on arbitrary paths).</param>
/// <param name="Preset">audio_enhance: a preset name (clean_voice, podcast, lecture, phone_call, hum_removal, repair).</param>
/// <param name="Chain">audio_enhance: a custom Idrak audio chain instead of a preset.</param>
/// <param name="Format">audio_transcode: mp3 or wav16k. audio_enhance / audio_trim_silence: wav (default) or mp3.</param>
/// <param name="MaxDimension">image_compact: the longest side in pixels (default 1920).</param>
/// <param name="Quality">image_compact: JPEG quality 20–98 (default 82).</param>
public sealed record MediaProcessToolArgs(
    string Operation,
    Guid CardId,
    string? Preset = null,
    string? Chain = null,
    string? Format = null,
    int? MaxDimension = null,
    int? Quality = null);

/// <summary>The <c>maswadda_media_process</c> result: the new vault file (relative path) and a readable summary.</summary>
public sealed record MediaProcessToolResult(bool Ok, string Operation, string? VaultPath = null, string? Summary = null, string? Error = null);

/// <summary>
/// The operations of the <c>maswadda_media_process</c> MCP tool (S-G1): clean, loudness-normalize, trim, transcode,
/// compact or smart-invert a card's media with no FFmpeg or ImageMagick. Every result is a NEW vault file in the card's
/// board; the original is never changed. The MCP tool base (agent E) wraps <see cref="RunAsync"/>.
/// </summary>
public sealed class MediaProcessTool
{
    public const string ToolName = "maswadda_media_process";

    public const string ToolDescription =
        "Processes the media file of an Audio or Image card locally and saves the result as a new file in the vault: "
        + "audio_enhance (presets clean_voice, podcast, lecture, phone_call, hum_removal, repair, or a custom chain), "
        + "audio_measure (loudness in LUFS and peak), audio_trim_silence, audio_transcode (mp3 or wav16k), "
        + "image_compact (JPEG, longest side and quality) and image_invert (dark-theme smart invert).";

    public static IReadOnlyList<string> Operations { get; } =
        ["audio_enhance", "audio_measure", "audio_trim_silence", "audio_transcode", "image_compact", "image_invert"];

    private readonly ICanvasItemRepository _items;
    private readonly IVaultStorageService _vault;
    private readonly IAudioEnhancePort _enhance;
    private readonly IAudioClipEditorPort _clips;
    private readonly IAudioProcessingPort _audio;
    private readonly IVaultImageCompactorPort _compactor;
    private readonly IImageSmartInvertPort _invert;

    public MediaProcessTool(
        ICanvasItemRepository items,
        IVaultStorageService vault,
        IAudioEnhancePort enhance,
        IAudioClipEditorPort clips,
        IAudioProcessingPort audio,
        IVaultImageCompactorPort compactor,
        IImageSmartInvertPort invert)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _enhance = enhance ?? throw new ArgumentNullException(nameof(enhance));
        _clips = clips ?? throw new ArgumentNullException(nameof(clips));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _compactor = compactor ?? throw new ArgumentNullException(nameof(compactor));
        _invert = invert ?? throw new ArgumentNullException(nameof(invert));
    }

    /// <summary>Parses a preset name such as "phone_call" or "PhoneCall".</summary>
    public static AudioEnhancePreset? ParsePreset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string compact = name.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse(compact, ignoreCase: true, out AudioEnhancePreset preset) && Enum.IsDefined(preset) ? preset : null;
    }

    public async Task<MediaProcessToolResult> RunAsync(MediaProcessToolArgs args, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        string operation = (args.Operation ?? string.Empty).Trim().ToLowerInvariant();
        if (!Operations.Contains(operation))
        {
            return Fail(operation, $"Unknown operation '{args.Operation}'. Use one of: {string.Join(", ", Operations)}.");
        }

        CanvasItem? card = await _items.GetByIdAsync(args.CardId, ct).ConfigureAwait(false);
        if (card is null)
        {
            return Fail(operation, $"No card with id {args.CardId}.");
        }

        bool wantsAudio = operation.StartsWith("audio_", StringComparison.Ordinal);
        CanvasItemType expected = wantsAudio ? CanvasItemType.Audio : CanvasItemType.Image;
        if (card.ItemType != expected || string.IsNullOrWhiteSpace(card.FilePath) || !_vault.FileExists(card.FilePath))
        {
            return Fail(operation, $"Card '{card.Title}' is not an {expected} card with a file.");
        }

        string input = _vault.ResolveAbsolutePath(card.FilePath);
        string audioExtension = string.Equals(args.Format, "mp3", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".wav";

        switch (operation)
        {
            case "audio_measure":
            {
                AiResult<AudioLoudnessReading> reading = await _enhance.MeasureAsync(input, ct).ConfigureAwait(false);
                return reading.IsSuccess
                    ? new MediaProcessToolResult(true, operation, Summary: reading.Value!.Describe())
                    : Fail(operation, reading.Message);
            }

            case "audio_enhance":
            {
                AudioEnhancePreset preset = args.Chain is { Length: > 0 }
                    ? AudioEnhancePreset.Custom
                    : ParsePreset(args.Preset) ?? AudioEnhancePreset.CleanVoice;
                string output = _vault.AllocateVaultFilePath(card.BoardId, audioExtension, out string relative);
                AiResult<AudioEnhanceResult> result = await _enhance.EnhanceAsync(input, output, preset, args.Chain, ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new MediaProcessToolResult(true, operation, relative,
                        $"{result.Value!.Before.Describe()} → {result.Value.After.Describe()} ({result.Value.Chain})")
                    : Fail(operation, result.Message);
            }

            case "audio_trim_silence":
            {
                string output = _vault.AllocateVaultFilePath(card.BoardId, audioExtension, out string relative);
                AiResult<AudioClipResult> result = await _clips.TrimSilenceAsync(input, output, ct: ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new MediaProcessToolResult(true, operation, relative,
                        $"{result.Value!.OriginalDuration.TotalSeconds:0.0} s → {result.Value.ResultDuration.TotalSeconds:0.0} s")
                    : Fail(operation, result.Message);
            }

            case "audio_transcode":
            {
                bool mp3 = string.Equals(args.Format, "mp3", StringComparison.OrdinalIgnoreCase);
                string output = _vault.AllocateVaultFilePath(card.BoardId, mp3 ? ".mp3" : ".wav", out string relative);
                AiResult<string> result = await _audio.TranscodeAsync(input, output, mp3 ? AudioExportFormat.Mp3 : AudioExportFormat.Wav16kMono, ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new MediaProcessToolResult(true, operation, relative, mp3 ? "Saved as MP3" : "Saved as 16 kHz mono WAV")
                    : Fail(operation, result.Message);
            }

            case "image_compact":
            {
                AiResult<ImageCompactionResult> result = await _compactor.CompactImageAsync(
                    card.BoardId, input, args.MaxDimension ?? 1920, args.Quality ?? 82, ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new MediaProcessToolResult(true, operation, result.Value!.NewVaultRelativePath,
                        $"{result.Value.OriginalBytes / 1024} KB → {result.Value.CompactedBytes / 1024} KB, {result.Value.Width}×{result.Value.Height}")
                    : Fail(operation, result.Message);
            }

            default: // image_invert
            {
                AiResult<byte[]> result = await _invert.RenderInvertedAsync(input, ct: ct).ConfigureAwait(false);
                if (!result.IsSuccess)
                {
                    return Fail(operation, result.Message);
                }

                string relative = await _vault.SaveBytesAsync(card.BoardId, ".png", result.Value!, ct).ConfigureAwait(false);
                return new MediaProcessToolResult(true, operation, relative, "Saved a light-on-dark copy");
            }
        }
    }

    private static MediaProcessToolResult Fail(string operation, string? error) =>
        new(false, operation, Error: string.IsNullOrWhiteSpace(error) ? "The operation failed." : error);
}
