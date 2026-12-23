using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Tools;

/// <summary>
/// Media processing on the existing L1 ports until G's media core is bound (transcode and denoise through
/// <see cref="IAudioProcessingPort"/>, enhance through <see cref="IImageEnhancementPort"/>, compact through
/// <see cref="IVaultImageCompactorPort"/>). Loudness normalization needs G's core.
/// WAVE2-MERGE: bind <see cref="IMediaProcessingPort"/> to G's media core and delete this adapter if G covers all operations.
/// </summary>
public sealed class PortBackedMediaProcessing(
    IAudioProcessingPort? audio = null,
    IImageEnhancementPort? enhancement = null,
    IVaultImageCompactorPort? compactor = null) : IMediaProcessingPort
{
    public async Task<AiResult<MediaProcessResult>> ProcessAsync(MediaProcessRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        switch (request.Operation)
        {
            case MediaProcessOperation.TranscodeMp3 or MediaProcessOperation.TranscodeWav16k when audio is not null:
            {
                AiResult<string> done = await audio.TranscodeAsync(request.InputPath, request.OutputPath,
                    request.Operation == MediaProcessOperation.TranscodeMp3 ? AudioExportFormat.Mp3 : AudioExportFormat.Wav16kMono, ct).ConfigureAwait(false);
                return Written(done, request.OutputPath);
            }

            case MediaProcessOperation.Denoise when audio is not null:
                return Written(await audio.CleanVoiceAsync(request.InputPath, request.OutputPath, useRnNoiseIfAvailable: true, ct).ConfigureAwait(false), request.OutputPath);

            case MediaProcessOperation.EnhanceImage when enhancement is not null:
            {
                AiResult<byte[]> bytes = await enhancement.ApplyEnhancementAsync(request.InputPath, request.Preset ?? ImageEnhancementPreset.AutoContrast, ct).ConfigureAwait(false);
                return await WriteAsync(bytes, request.OutputPath, ct).ConfigureAwait(false);
            }

            case MediaProcessOperation.CompactImage when compactor is not null:
            {
                byte[] input = await File.ReadAllBytesAsync(request.InputPath, ct).ConfigureAwait(false);
                AiResult<byte[]> bytes = await compactor.CompactImageBytesAsync(input, ct: ct).ConfigureAwait(false);
                return await WriteAsync(bytes, request.OutputPath, ct).ConfigureAwait(false);
            }

            default:
                return AiResult<MediaProcessResult>.NotConfigured($"{request.Operation} processing");
        }
    }

    private static AiResult<MediaProcessResult> Written(AiResult<string> result, string output) =>
        result.IsSuccess && File.Exists(output)
            ? AiResult<MediaProcessResult>.Ok(new MediaProcessResult(output, new FileInfo(output).Length))
            : result.Status == AiCapabilityStatus.NotConfigured
                ? new AiResult<MediaProcessResult>(AiCapabilityStatus.NotConfigured, null, result.Message)
                : AiResult<MediaProcessResult>.Fail(result.Message ?? "Processing produced no file.");

    private static async Task<AiResult<MediaProcessResult>> WriteAsync(AiResult<byte[]> bytes, string output, CancellationToken ct)
    {
        if (!bytes.IsSuccess)
        {
            return new AiResult<MediaProcessResult>(bytes.Status, null, bytes.Message);
        }

        await File.WriteAllBytesAsync(output, bytes.Value!, ct).ConfigureAwait(false);
        return AiResult<MediaProcessResult>.Ok(new MediaProcessResult(output, bytes.Value!.Length));
    }
}

/// <summary>Arguments of maswadda_media_process.</summary>
public sealed class MediaProcessArgs
{
    [Description("The Audio, Video or Image card whose file to process.")]
    public required Guid CardId { get; init; }

    [Description("transcode_mp3, transcode_wav16k, denoise, normalize_loudness (audio); enhance_image, compact_image (images).")]
    public required MediaProcessOperation Operation { get; init; }

    [Description("Image enhancement preset (enhance_image): auto_contrast (default), boost_whiteboard_ink, sharpen, grayscale.")]
    public ImageEnhancementPreset? Preset { get; init; }

    [Description("Loudness target in LUFS (normalize_loudness, default -16).")]
    [Range(-40, -5)]
    public double? TargetLufs { get; init; }

    [Description("Place the result on the board as a new card next to the original (default true).")]
    public bool AddCard { get; init; } = true;
}

/// <summary>
/// maswadda_media_process: audio/image utilities on a card's file. Results are written only into Maswadda's vault
/// (never next to the original), so the tool is a write tool and passes the confirmation.
/// </summary>
public sealed class MediaProcessTool(
    McpToolServices services,
    McpBoardService boards,
    McpMediaTextService media,
    IVaultStorageService vault,
    IMediaProcessingPort? processing = null) : McpTool<MediaProcessArgs>(services)
{
    public override string Name => "maswadda_media_process";

    public override string Description =>
        "Process a card's audio or image file: transcode to MP3 or 16 kHz WAV, denoise a voice note, normalize loudness, " +
        "enhance an image (contrast, whiteboard ink, sharpen, grayscale) or compact it. The result is saved in " +
        "Maswadda's vault and, by default, added as a new card next to the original.";

    public override McpToolAccess Access => McpToolAccess.Write;

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(5);

    protected override string Summarize(MediaProcessArgs args) =>
        $"{args.Operation} on card {args.CardId}; save the result in the vault{(args.AddCard ? " and add it as a card" : string.Empty)}.";

    protected override async Task<object?> ExecuteAsync(MediaProcessArgs args, McpCallContext context, CancellationToken ct)
    {
        IMediaProcessingPort port = processing ?? throw McpToolException.Unavailable("Media processing is not available in this build.");
        CanvasItem card = await boards.GetCardAsync(args.CardId, ct).ConfigureAwait(false);
        bool isImageOp = args.Operation is MediaProcessOperation.EnhanceImage or MediaProcessOperation.CompactImage;
        if (isImageOp ? card.ItemType != CanvasItemType.Image : card.ItemType is not (CanvasItemType.Audio or CanvasItemType.Video))
        {
            throw McpToolException.Invalid($"{args.Operation} does not apply to a {card.ItemType} card.");
        }

        string input = media.ResolvePath(card);
        string extension = args.Operation switch
        {
            MediaProcessOperation.TranscodeMp3 => ".mp3",
            MediaProcessOperation.TranscodeWav16k or MediaProcessOperation.Denoise => ".wav",
            MediaProcessOperation.CompactImage => ".jpg",
            MediaProcessOperation.EnhanceImage => ".png",
            _ => Path.GetExtension(input)
        };
        string output = vault.AllocateVaultFilePath(card.BoardId, extension, out string relative);
        MediaProcessResult result = (await port.ProcessAsync(new MediaProcessRequest(input, output, args.Operation, args.Preset, args.TargetLufs ?? -16), ct)
            .ConfigureAwait(false)).ValueOrThrow(args.Operation.ToString());

        Guid? newCard = null;
        if (args.AddCard)
        {
            (CanvasItem created, _) = await boards.UpsertCardAsync(card.BoardId, new CardUpsertRequest
            {
                Type = card.ItemType,
                Title = $"{card.Title} ({Label(args.Operation)})",
                FilePath = relative,
                FileIsInVault = true,
                X = card.Bounds.Right + 40,
                Y = card.Bounds.Y
            }, ct).ConfigureAwait(false);
            await boards.ConnectAsync(card.BoardId, card.Id, created.Id, Label(args.Operation), ConnectionStyle.Curved, ct).ConfigureAwait(false);
            boards.NotifyChanged(card.BoardId, Name, [created.Id]);
            newCard = created.Id;
        }

        return new { vault_path = relative, bytes = result.Bytes, detail = result.Detail, new_card_id = newCard };
    }

    private static string Label(MediaProcessOperation operation) => operation switch
    {
        MediaProcessOperation.TranscodeMp3 => "mp3",
        MediaProcessOperation.TranscodeWav16k => "16 kHz wav",
        MediaProcessOperation.Denoise => "denoised",
        MediaProcessOperation.NormalizeLoudness => "loudness",
        MediaProcessOperation.EnhanceImage => "enhanced",
        _ => "compact"
    };
}

/// <summary>What maswadda_text_utils does.</summary>
public enum TextUtilityOperation
{
    FuzzyFind,
    RomanizedFind,
    JsonRepair,
    BidiSafe
}

/// <summary>Arguments of maswadda_text_utils.</summary>
public sealed class TextUtilsArgs
{
    [Description("fuzzy_find (locate a word or quote approximately), romanized_find (find Arabic from Latin letters, e.g. 'marhaba'), json_repair or bidi_safe.")]
    public required TextUtilityOperation Operation { get; init; }

    [Description("The text to work on (or give card_id to use a card's text).")]
    [StringLength(500_000)]
    public string? Text { get; init; }

    [Description("A card whose text to use instead of 'text'.")]
    public Guid? CardId { get; init; }

    [Description("What to look for (fuzzy_find, romanized_find).")]
    [StringLength(2000)]
    public string? Query { get; init; }

    [Description("Most matches returned (default 5).")]
    [Range(1, 50)]
    public int MaxResults { get; init; } = 5;
}

/// <summary>maswadda_text_utils: pure text utilities on given text or a card's text (read-only: it never writes).</summary>
public sealed class TextUtilsTool(McpToolServices services, McpBoardService boards, ITextUtilitiesPort? text = null) : McpTool<TextUtilsArgs>(services)
{
    public override string Name => "maswadda_text_utils";

    public override string Description =>
        "Text utilities on a text or a card's text: fuzzy_find locates a word or a quote approximately (start, length, " +
        "score), romanized_find finds Arabic words typed in Latin letters, json_repair turns broken JSON into valid JSON, " +
        "bidi_safe isolates mixed Arabic/English runs so they display in order.";

    protected override string? Validate(TextUtilsArgs args)
    {
        if (args.Text is null && args.CardId is null)
        {
            return "Give 'text' or 'card_id'.";
        }

        return args.Operation is TextUtilityOperation.FuzzyFind or TextUtilityOperation.RomanizedFind && string.IsNullOrWhiteSpace(args.Query)
            ? $"{args.Operation} needs 'query'."
            : null;
    }

    protected override async Task<object?> ExecuteAsync(TextUtilsArgs args, McpCallContext context, CancellationToken ct)
    {
        ITextUtilitiesPort port = text ?? throw McpToolException.Unavailable("Text utilities are not available in this build.");
        string source = args.Text ?? await CardTextAsync(args.CardId!.Value, ct).ConfigureAwait(false);
        switch (args.Operation)
        {
            case TextUtilityOperation.FuzzyFind:
                return new { matches = port.FuzzyFind(source, args.Query!, args.MaxResults).Select(View).ToList() };
            case TextUtilityOperation.RomanizedFind:
                return new { matches = port.RomanizedArabicFind(source, args.Query!, args.MaxResults).Select(View).ToList() };
            case TextUtilityOperation.JsonRepair:
                string repaired = port.RepairJson(source) ?? throw McpToolException.Failed("The text could not be repaired into JSON.");
                return new { json = repaired };
            default:
                return new { text = port.MakeBidiSafe(source) };
        }
    }

    private async Task<string> CardTextAsync(Guid cardId, CancellationToken ct)
    {
        CanvasItem card = await boards.GetCardAsync(cardId, ct).ConfigureAwait(false);
        if (card.ItemType == CanvasItemType.Secret)
        {
            throw new McpToolException(McpToolErrorCode.PermissionDenied, "Secret cards are never shared over MCP.");
        }

        return card.TextContent ?? string.Empty;
    }

    private static object View(TextMatch match) => new { start = match.Start, length = match.Length, text = match.Matched, score = Math.Round(match.Score, 3) };
}
