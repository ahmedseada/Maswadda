using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Tools;

/// <summary>Operations of maswadda_media_process (G's S-G1 core); names serialize as G's operation strings.</summary>
public enum MediaProcessOperation
{
    AudioEnhance,
    AudioMeasure,
    AudioTrimSilence,
    AudioTranscode,
    ImageCompact,
    ImageInvert
}

/// <summary>Arguments of maswadda_media_process.</summary>
public sealed class MediaProcessArgs
{
    [Description("The Audio or Image card whose file to process (cards only, never arbitrary paths).")]
    public required Guid CardId { get; init; }

    [Description("audio_enhance, audio_measure, audio_trim_silence, audio_transcode, image_compact or image_invert.")]
    public required MediaProcessOperation Operation { get; init; }

    [Description("audio_enhance preset: clean_voice (default), podcast, lecture, phone_call, hum_removal or repair.")]
    [RegularExpression("^[A-Za-z_\\-]{2,40}$")]
    public string? Preset { get; init; }

    [Description("audio_enhance: a custom Idrak audio chain instead of a preset, e.g. 'highpass=80, dehum, loudness=-16'.")]
    [StringLength(500)]
    public string? Chain { get; init; }

    [Description("audio_transcode: mp3 or wav16k. audio_enhance / audio_trim_silence: wav (default) or mp3.")]
    [RegularExpression("^(mp3|wav|wav16k)$")]
    public string? Format { get; init; }

    [Description("image_compact: the longest side in pixels (default 1920).")]
    [Range(64, 8192)]
    public int? MaxDimension { get; init; }

    [Description("image_compact: JPEG quality 20-98 (default 82).")]
    [Range(20, 98)]
    public int? Quality { get; init; }

    [Description("Add the new file as a card next to the original, connected to it (default true).")]
    public bool AddCard { get; init; } = true;
}

/// <summary>
/// maswadda_media_process on the MCP tool base, wrapping agent G's <see cref="MediaProcessTool"/>: every result is a
/// NEW vault file (the original never changes), so all operations but audio_measure are write calls.
/// </summary>
public sealed class MediaProcessMcpTool(McpToolServices services, MediaProcessTool core, McpBoardService boards) : McpTool<MediaProcessArgs>(services)
{
    public override string Name => MediaProcessTool.ToolName;

    public override string Description => MediaProcessTool.ToolDescription;

    public override McpToolAccess Access => McpToolAccess.Write;

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(5);

    protected override McpToolAccess AccessFor(MediaProcessArgs args) =>
        args.Operation == MediaProcessOperation.AudioMeasure ? McpToolAccess.Read : McpToolAccess.Write;

    protected override string Summarize(MediaProcessArgs args) =>
        $"{OperationName(args.Operation)} on card {args.CardId}: save the result as a new vault file{(args.AddCard ? " and add it as a card" : string.Empty)}.";

    protected override async Task<object?> ExecuteAsync(MediaProcessArgs args, McpCallContext context, CancellationToken ct)
    {
        MediaProcessToolResult result = await core.RunAsync(
            new MediaProcessToolArgs(OperationName(args.Operation), args.CardId, args.Preset, args.Chain, args.Format, args.MaxDimension, args.Quality), ct)
            .ConfigureAwait(false);
        if (!result.Ok)
        {
            string error = result.Error ?? "The operation failed.";
            throw error.StartsWith("No card", StringComparison.Ordinal) ? McpToolException.NotFound(error)
                : error.Contains("is not an", StringComparison.Ordinal) ? McpToolException.Invalid(error)
                : McpToolException.Failed(error);
        }

        Guid? newCard = null;
        if (result.VaultPath is { } relative && args.AddCard)
        {
            CanvasItem original = await boards.GetCardAsync(args.CardId, ct).ConfigureAwait(false);
            (CanvasItem created, _) = await boards.UpsertCardAsync(original.BoardId, new CardUpsertRequest
            {
                Type = original.ItemType,
                Title = $"{original.Title} ({Label(args.Operation)})",
                FilePath = relative,
                FileIsInVault = true,
                X = original.Bounds.Right + 40,
                Y = original.Bounds.Y
            }, ct).ConfigureAwait(false);
            await boards.ConnectAsync(original.BoardId, original.Id, created.Id, Label(args.Operation), ConnectionStyle.Curved, ct).ConfigureAwait(false);
            boards.NotifyChanged(original.BoardId, Name, [created.Id]);
            newCard = created.Id;
        }

        return new { operation = result.Operation, vault_path = result.VaultPath, summary = result.Summary, new_card_id = newCard };
    }

    private static string OperationName(MediaProcessOperation operation) => JsonNamingPolicy.SnakeCaseLower.ConvertName(operation.ToString());

    private static string Label(MediaProcessOperation operation) => operation switch
    {
        MediaProcessOperation.AudioEnhance => "enhanced",
        MediaProcessOperation.AudioTrimSilence => "trimmed",
        MediaProcessOperation.AudioTranscode => "transcoded",
        MediaProcessOperation.ImageCompact => "compact",
        MediaProcessOperation.ImageInvert => "inverted",
        _ => "measured"
    };
}

/// <summary>Operations of maswadda_text_utils (G's S-G3 core).</summary>
public enum TextUtilsOperation
{
    JsonRepair,
    FuzzyLocate,
    Romanize,
    Normalize
}

/// <summary>Arguments of maswadda_text_utils.</summary>
public sealed class TextUtilsArgs
{
    [Description("json_repair, fuzzy_locate, romanize or normalize.")]
    public required TextUtilsOperation Operation { get; init; }

    [Description("The text to work on (up to 1 MiB), or give card_id to use a card's text.")]
    [StringLength(TextUtilsTool.MaxTextLength)]
    public string? Text { get; init; }

    [Description("A card whose text to use instead of 'text'.")]
    public Guid? CardId { get; init; }

    [Description("fuzzy_locate: the phrase or quote to find (romanized Arabic accepted).")]
    [StringLength(2000)]
    public string? Query { get; init; }

    [Description("fuzzy_locate: the share of letters that may differ, 0-0.5 (default 0.25).")]
    [Range(0.0, 0.5)]
    public double? MaxErrorRate { get; init; }

    [Description("json_repair: indent the result (default true).")]
    public bool Indent { get; init; } = true;

    [Description("normalize: also remove tatweel and bidi marks and fix line ends.")]
    public bool Aggressive { get; init; }
}

/// <summary>maswadda_text_utils on the MCP tool base, wrapping agent G's <see cref="TextUtilsTool"/> (read-only: it never writes).</summary>
public sealed class TextUtilsMcpTool(McpToolServices services, TextUtilsTool core, McpBoardService boards) : McpTool<TextUtilsArgs>(services)
{
    public override string Name => TextUtilsTool.ToolName;

    public override string Description => TextUtilsTool.ToolDescription;

    protected override string? Validate(TextUtilsArgs args)
    {
        if (args.Text is null && args.CardId is null)
        {
            return "Give 'text' or 'card_id'.";
        }

        return args.Operation == TextUtilsOperation.FuzzyLocate && string.IsNullOrWhiteSpace(args.Query) ? "fuzzy_locate needs 'query'." : null;
    }

    protected override async Task<object?> ExecuteAsync(TextUtilsArgs args, McpCallContext context, CancellationToken ct)
    {
        string text = args.Text ?? await CardTextAsync(args.CardId!.Value, ct).ConfigureAwait(false);
        TextUtilsToolResult result = core.Run(new TextUtilsToolArgs(
            JsonNamingPolicy.SnakeCaseLower.ConvertName(args.Operation.ToString()), text, args.Query, args.MaxErrorRate, args.Indent, args.Aggressive));
        if (!result.Ok)
        {
            throw McpToolException.Failed(result.Error ?? "The operation failed.");
        }

        return result with { Error = null };
    }

    private async Task<string> CardTextAsync(Guid cardId, CancellationToken ct)
    {
        CanvasItem card = await boards.GetCardAsync(cardId, ct).ConfigureAwait(false);
        if (card.ItemType == CanvasItemType.Secret)
        {
            throw new McpToolException(McpToolErrorCode.PermissionDenied, "Secret cards are never shared over MCP.");
        }

        return card.ItemType is CanvasItemType.Mail or CanvasItemType.Database or CanvasItemType.Environment or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command or CanvasItemType.McpTool or CanvasItemType.Event or CanvasItemType.Hook or CanvasItemType.AgenticCode or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.ExplainError or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.TodoFinder or CanvasItemType.LoadTest or CanvasItemType.Deploy ? string.Empty : CardGraph.DefaultCardPlainTextProvider.Readable(card) ?? string.Empty;
    }
}
